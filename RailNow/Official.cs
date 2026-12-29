using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using HtmlAgilityPack;

namespace RailNow;

public sealed record Station(string Code, string Name)
{
    public override string ToString() => Name;
}

public sealed record Train(string Number, string Kind, string Origin, string Destination,
    DateTime Day, DateTime Scheduled, string Status, int? Delay);

public sealed record Call(string Station, string Arrival, string Departure, string Status, int? Delay);

public static class Official
{
    // 政府資料開放平臺 33425 車站名錄，另由臺鐵官網公開查詢頁取得逐站動態。
    private const string Catalog = "https://ods.railway.gov.tw/tra-ods-web/ods/download/dataResource/"
        + "0518b833e8964d53bfea3f7691aea0ee";
    private const string Tip = "https://www.railway.gov.tw/tra-tip-web/tip/tip001/tip112/";
    private static readonly HttpClient Http = new(new HttpClientHandler
        { AutomaticDecompression = DecompressionMethods.All }) { Timeout = TimeSpan.FromSeconds(25) };

    public static async Task<List<Station>> StationsAsync(CancellationToken ct) =>
        ParseStations(await Download(Catalog, ct).ConfigureAwait(false));

    public static async Task<List<Train>> BoardAsync(Station station, DateTime date, CancellationToken ct)
    {
        var key = Uri.EscapeDataString(station.Code + "-" + station.Name);
        var url = Tip + "querybystationblank?rideDate=" + DateKey(date) + "&station=" + key;
        return ParseBoard(await Download(url, ct).ConfigureAwait(false), date);
    }

    public static async Task<List<Call>> RouteAsync(string number, DateTime day, CancellationToken ct)
    {
        var url = Tip + "querybytrainno?rideDate=" + DateKey(day) + "&trainNo=" + Uri.EscapeDataString(number);
        return ParseRoute(await Download(url, ct).ConfigureAwait(false));
    }

    private static string DateKey(DateTime date) => date.ToString("yyyy/MM/dd", CultureInfo.InvariantCulture);

    private static async Task<string> Download(string url, CancellationToken ct)
    {
        try { return await Http.GetStringAsync(url, ct).ConfigureAwait(false); }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        { throw new TimeoutException("臺鐵回應逾時，請稍後更新。"); }
        catch (HttpRequestException ex)
        { throw new IOException("臺鐵資料暫時無法下載，請檢查網路後再試。", ex); }
    }

    internal static List<Station> ParseStations(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind == JsonValueKind.Array)
            {
                var stations = new List<Station>();
                foreach (var row in doc.RootElement.EnumerateArray())
                {
                    if (row.ValueKind != JsonValueKind.Object || !row.TryGetProperty("stationCode", out var code)
                        || !row.TryGetProperty("stationName", out var name)) continue;
                    string id = code.ToString().Trim(), label = name.ToString().Trim();
                    // 1001 為臺北環島訂票代碼，沒有獨立的車站看板。
                    if (id != "1001" && id.Length > 0 && label.Length > 0) stations.Add(new(id, label));
                }
                if (stations.Count > 0) return stations.DistinctBy(s => s.Code).ToList();
            }
        }
        catch (JsonException ex) { throw new InvalidDataException("車站名錄格式異常。", ex); }
        throw new InvalidDataException("查無可用的臺鐵車站名錄。");
    }

    private static IEnumerable<HtmlNode[]> Rows(string html, int count)
    {
        var doc = new HtmlDocument();
        doc.LoadHtml(html);
        return doc.DocumentNode.Descendants("table").Where(t => t.HasClass("itinerary-controls"))
            .SelectMany(t => t.Descendants("tr")).Select(r => r.Elements("td").ToArray())
            .Where(cells => cells.Length == count);
    }

    private static string Text(HtmlNode cell) => WebUtility.HtmlDecode(cell.InnerText).Trim();
    private static string Status(HtmlNode cell)
    {
        string value = Regex.Replace(Text(cell), @"\s+", "");
        return value is "" or "-" or "—" ? "未回報" : value;
    }

    internal static int? ReadDelay(string status)
    {
        string value = Regex.Replace(status, @"\s+", "");
        if (value == "準點") return 0;
        var match = Regex.Match(value, @"^誤點([0-9]+)分(?:鐘)?$");
        return int.TryParse(match.Groups[1].Value, out int minutes) ? minutes : null;
    }

    internal static List<Train> ParseBoard(string html, DateTime date)
    {
        var trains = new List<Train>();
        foreach (var cells in Rows(html, 6))
        {
            var link = cells[1].SelectSingleNode(".//a[contains(@href,'trainNo=')]");
            if (link == null || !TimeSpan.TryParseExact(Text(cells[2]), @"hh\:mm",
                    CultureInfo.InvariantCulture, out var time)) continue;
            string href = WebUtility.HtmlDecode(link.GetAttributeValue("href", ""));
            string number = Regex.Match(href, @"[?&]trainNo=([a-zA-Z0-9]+)").Groups[1].Value;
            // 始發日取自車次連結；跨日列車在本站的表訂時間仍屬於查詢日。
            string ride = Regex.Match(Uri.UnescapeDataString(href), @"[?&]rideDate=([0-9/]+)").Groups[1].Value;
            if (number == "" || !DateTime.TryParseExact(ride, "yyyy/MM/dd", CultureInfo.InvariantCulture,
                    DateTimeStyles.None, out var day)) continue;
            string kind = Text(link);
            if (kind.EndsWith(number, StringComparison.Ordinal)) kind = kind[..^number.Length].Trim();
            string route = Regex.Replace(Text(cells[1]), @"\s+", "");
            string origin = Regex.Match(route, @"[（(]([^()（）→]+)→").Groups[1].Value;
            string status = Status(cells[5]);
            trains.Add(new(number, kind, origin, Text(cells[3]), day, date.Date.Add(time), status, ReadDelay(status)));
        }
        if (trains.Count == 0) throw new InvalidDataException("官網未提供此站當日班次，請更換車站或稍後更新。");
        return trains.OrderBy(t => t.Scheduled).ToList();
    }

    internal static List<Call> ParseRoute(string html)
    {
        var calls = new List<Call>();
        foreach (var cells in Rows(html, 4))
        {
            string status = Status(cells[3]);
            calls.Add(new(Text(cells[0]), Text(cells[1]), Text(cells[2]), status, ReadDelay(status)));
        }
        if (calls.Count == 0) throw new InvalidDataException("官網暫無此車次的停靠資料。");
        return calls;
    }
}
