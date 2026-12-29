using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace RailNow;

// 使用者按下查詢才呼叫。金鑰只送往 TDX 的權杖端點，從不交給中介服務。
public static class Position
{
    private const string Auth = "https://tdx.transportdata.tw/auth/realms/TDXConnect/protocol/openid-connect/token";
    private const string Board = "https://tdx.transportdata.tw/api/basic/v3/Rail/TRA/TrainLiveBoard/TrainNo/";
    private const string PublicApi = "https://formosa-mcp.ycsmiley.workers.dev/mcp";
    private const string Source = "資料介接「交通部TDX平臺」";
    private static readonly HttpClient Http = new(new HttpClientHandler
    {
        AllowAutoRedirect = false, AutomaticDecompression = DecompressionMethods.All
    }) { Timeout = TimeSpan.FromSeconds(15) };
    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static readonly Dictionary<string, (DateTime Until, string Text)> Cache = new();
    private static string bearer = "";
    private static DateTime expires;
    private static string? Id => Environment.GetEnvironmentVariable("TDX_CLIENT_ID");
    private static string? Secret => Environment.GetEnvironmentVariable("TDX_CLIENT_SECRET");
    public static bool HasKeys => !string.IsNullOrWhiteSpace(Id) && !string.IsNullOrWhiteSpace(Secret);

    public static async Task<string> LocateAsync(string number, CancellationToken ct)
    {
        number = number.Trim();
        if (number.Length is < 1 or > 10 || !number.All(char.IsAsciiDigit)) return "請輸入數字車次。";
        bool direct = HasKeys;
        string key = (direct ? "tdx/" : "public/") + number;
        await Gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var now = DateTime.UtcNow;
            foreach (var k in Cache.Where(p => p.Value.Until <= now).Select(p => p.Key).ToArray())
                Cache.Remove(k);
            if (Cache.TryGetValue(key, out var hit)) return hit.Text + "\n本機快取，請留意回報時間";
            string text = direct ? await DirectAsync(number, ct).ConfigureAwait(false)
                                 : await PublicAsync(number, ct).ConfigureAwait(false);
            Cache[key] = (DateTime.UtcNow.AddSeconds(direct ? 30 : 90), text);
            return text;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (HttpRequestException e) when (e.StatusCode == HttpStatusCode.TooManyRequests)
        { return "查詢已達服務上限，請稍後再試。"; }
        catch (HttpRequestException e) when (direct && e.StatusCode is HttpStatusCode.Unauthorized
            or HttpStatusCode.Forbidden or HttpStatusCode.BadRequest)
        { expires = default; return "TDX 授權失敗，請檢查金鑰與權限。"; }
        catch (Exception e) when (e is HttpRequestException or OperationCanceledException
            or JsonException or InvalidOperationException or KeyNotFoundException or FormatException)
        { return $"{number} 次｜暫時無法讀取列車動態\n請稍後再試，並以車站公告為準。"; }
        finally { Gate.Release(); }
    }

    private static async Task<string> DirectAsync(string number, CancellationToken ct)
    {
        if (DateTime.UtcNow >= expires)
        {
            using var form = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["grant_type"] = "client_credentials", ["client_id"] = Id!, ["client_secret"] = Secret!
            });
            using var auth = await Http.PostAsync(Auth, form, ct).ConfigureAwait(false);
            auth.EnsureSuccessStatusCode();
            using var doc = JsonDocument.Parse(await auth.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
            bearer = doc.RootElement.GetProperty("access_token").GetString() ?? throw new JsonException();
            int.TryParse(Field(doc.RootElement, "expires_in"), out int seconds);
            expires = DateTime.UtcNow.AddSeconds(Math.Clamp(seconds, 60, 86400) - 60);
        }
        using var req = new HttpRequestMessage(HttpMethod.Get, Board + number + "?$format=JSON");
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
        using var res = await Http.SendAsync(req, ct).ConfigureAwait(false);
        res.EnsureSuccessStatusCode();
        return ParseTdx(number, await res.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
    }

    private static async Task<string> PublicAsync(string number, CancellationToken ct)
    {
        // Formosa MCP 的公開 tra_live 工具，以無狀態 JSON-RPC 查指定車次。
        using var req = new HttpRequestMessage(HttpMethod.Post, PublicApi);
        req.Headers.Add("Accept", "application/json, text/event-stream");
        req.Headers.Add("MCP-Protocol-Version", "2025-06-18");
        req.Content = new StringContent(JsonSerializer.Serialize(new
        {
            jsonrpc = "2.0", id = 1, method = "tools/call",
            @params = new { name = "tra_live", arguments = new { train_no = number } }
        }), Encoding.UTF8, "application/json");
        using var res = await Http.SendAsync(req, ct).ConfigureAwait(false);
        res.EnsureSuccessStatusCode();
        return ParseFormosa(number, await res.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
    }

    private static string Field(JsonElement row, string key) =>
        row.TryGetProperty(key, out var value) ? value.ToString().Trim() : "";

    private static string Name(JsonElement row, string key, string fallback) =>
        row.TryGetProperty(key, out var obj) && obj.ValueKind == JsonValueKind.Object
        && Field(obj, "Zh_tw") is { Length: > 0 } name ? name : fallback;

    private static string Missing(string number) => $"{number} 次｜查無即時回報\n可能尚未發車、已抵達或資料缺漏。\n{Source}";

    internal static string ParseTdx(string number, string body)
    {
        using var doc = JsonDocument.Parse(body);
        var root = doc.RootElement;
        var row = root.GetProperty("TrainLiveBoards").EnumerateArray()
            .Where(x => Field(x, "TrainNo") == number)
            .OrderByDescending(x => Field(x, "UpdateTime"), StringComparer.Ordinal).FirstOrDefault();
        if (row.ValueKind == JsonValueKind.Undefined) return Missing(number);
        string station = Name(row, "StationName", "站名未提供");
        string state = Field(row, "TrainStationStatus") switch
        {
            "0" => "進站中", "1" => "在站上", "2" => "已離站", _ => "狀態未提供"
        };
        string delay = int.TryParse(Field(row, "DelayTime"), out int n) && n >= 0
            ? n == 0 ? "準點" : $"晚 {n} 分" : "誤點未提供";
        string stamp = Field(row, "UpdateTime");
        if (stamp == "") stamp = Field(root, "UpdateTime");
        string time = DateTimeOffset.TryParse(stamp, CultureInfo.InvariantCulture, DateTimeStyles.None, out var t)
            ? t.ToOffset(TimeSpan.FromHours(8)).ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)
            : "時間未提供";
        return $"{number} 次｜{Name(row, "TrainTypeName", "臺鐵")}｜{delay}\n"
            + $"回報位置　{station}（{state}）\n臺灣時間　{time}\n{Source}";
    }

    internal static string ParseFormosa(string number, string body)
    {
        string payload = body.Split('\n').FirstOrDefault(s => s.StartsWith("data:", StringComparison.Ordinal))?[5..] ?? body;
        using var doc = JsonDocument.Parse(payload);
        var result = doc.RootElement.GetProperty("result");
        var blocks = result.GetProperty("content").EnumerateArray();
        string text = blocks.Select(x => Field(x, "text")).FirstOrDefault(s => s.Length > 0) ?? throw new JsonException();
        string[] lines = text.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        // 共享額度用完時，服務仍可能回傳表訂停站表，不得當作動態回報。
        if (text.Contains("即時誤點暫時無法提供") || text.Contains("表訂"))
            return $"{number} 次｜暫無位置及誤點資料\n{lines[0]}\nFormosa MCP\n{Source}";
        if (text.StartsWith("查無")) return Missing(number);
        if (lines.Length < 3 || !lines[0].StartsWith(number + " 次｜")
            || !lines[1].StartsWith("目前位置：") || !lines[2].StartsWith("資料更新："))
            throw new JsonException();
        string time = lines[2][5..].Replace("（臺北時間）", "");
        return $"{lines[0]}\n回報位置　{lines[1][5..]}\n臺灣時間　{time}\nFormosa MCP\n{Source}";
    }
}
