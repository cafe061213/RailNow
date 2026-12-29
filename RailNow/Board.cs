using System.IO;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace RailNow;

public sealed class Row(Train train, DateTime now)
{
    public Train Train { get; } = train;
    public bool Checked { get; set; }
    public string Time => Train.Scheduled.ToString("HH:mm");
    public string Trip => Train.Origin + " → " + Train.Destination;
    public string Details => $"{Train.Kind} {Train.Number} 次   {Trip}\n本站表訂 {Train.Scheduled:MM/dd HH:mm}   {Train.Status}";
    public string Tint => Train.Delay switch { 0 => "#DDF5EE", > 0 => "#FFF0DD", _ => "#EAF0F7" };
    public string Color => Train.Delay switch { 0 => "#00735D", > 0 => "#AF4912", _ => "#516782" };
    private int Minutes => (int)Math.Ceiling((Train.Scheduled - now).TotalMinutes);
    public string Relative => Minutes == 0 ? "本分鐘" : Minutes > 0 ? $"{Minutes} 分後" : $"{-Minutes} 分前";
}

public static class Board
{
    // 只在表訂時間上計算前後順序。官方未回報的班次保留空值。
    public static List<Train> Filter(IEnumerable<Train> all, DateTime now, bool wholeDay, int mode, string term)
    {
        var key = term.Trim().Replace('台', '臺');
        var found = all.Where(t => mode switch
            { 1 => t.Delay > 0, 2 => t.Delay == 0, 3 => t.Delay == null, _ => true })
            .Where(t => $"{t.Number} {t.Kind} {t.Origin} {t.Destination}".Replace('台', '臺')
                .Contains(key, StringComparison.OrdinalIgnoreCase));
        if (wholeDay) return found.OrderBy(t => t.Scheduled).ToList();
        var minute = now.Date.AddHours(now.Hour).AddMinutes(now.Minute);
        return found.Where(t => Math.Abs((t.Scheduled - minute).TotalMinutes) <= 60)
            .OrderBy(t => (t.Scheduled - minute).Duration()).ThenByDescending(t => t.Scheduled).ToList();
    }

    public static void Save(string path, Station station, DateTime fetched, IEnumerable<Train> selected)
    {
        var rows = selected.Select(t => new Dictionary<string, object?>
        {
            ["車站代碼"] = station.Code, ["車站"] = station.Name, ["車次"] = t.Number,
            ["車種"] = t.Kind, ["始發站"] = t.Origin, ["終點站"] = t.Destination,
            ["始發日"] = t.Day.ToString("yyyy-MM-dd"), ["本站表訂開車"] = t.Scheduled.ToString("yyyy-MM-dd HH:mm"),
            ["本站狀態"] = t.Status, ["誤點分鐘"] = t.Delay, ["擷取時間_臺灣"] = fetched.ToString("yyyy-MM-dd HH:mm:ss")
        }).ToList();
        if (rows.Count == 0) throw new InvalidOperationException("未勾選車次。");
        switch (Path.GetExtension(path).ToLowerInvariant())
        {
            case ".csv":
                var lines = rows.Select(row => string.Join(",", row.Values.Select(Csv)));
                File.WriteAllLines(path, lines.Prepend(string.Join(",", rows[0].Keys)), new UTF8Encoding(true));
                break;
            case ".json":
                File.WriteAllText(path, JsonSerializer.Serialize(rows, new JsonSerializerOptions
                {
                    WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
                }));
                break;
            default: throw new ArgumentException("僅支援 CSV 或 JSON。");
        }
    }

    private static string Csv(object? value)
    {
        string text = value?.ToString() ?? "";
        if ("=+-@".Contains(text.TrimStart().FirstOrDefault())) text = "'" + text;
        return "\"" + text.Replace("\"", "\"\"") + "\"";
    }
}
