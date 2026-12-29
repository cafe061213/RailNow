using RailNow;
using System.Text.Json;

await OfficialChecks.Run(args.Contains("--live"));
void Check(bool ok, string label)
{
    if (!ok) throw new Exception("未通過 " + label);
    Console.WriteLine("PASS " + label);
}

var now = new DateTime(2026, 4, 10, 14, 0, 0);
var a = new Train("10", "區間", "臺北", "基隆", now.Date, now, "準點", 0);
var b = a with { Number = "12", Scheduled = now.AddMinutes(60), Status = "誤點5分", Delay = 5 };
var c = a with { Number = "13", Scheduled = now.AddMinutes(-61), Status = "未回報", Delay = null };
var data = new[] { c, a, b };
Check(Board.Filter(data, now, false, 0, "台北").SequenceEqual([a,b]), "一小時邊界與台臺搜尋");
Check(Board.Filter(data, now, true, 1, "").Single() == b, "只看誤點");
Check(Board.Filter(data, now, true, 3, "13").Single() == c, "全日與未回報");
Check(Board.Filter(data, now, true, 2, "基隆").Single() == a, "只看準點與終點搜尋");

string feed = """
    {"TrainLiveBoards":[{"TrainNo":"88","StationName":{"Zh_tw":"松山"},"TrainStationStatus":2,
    "DelayTime":3,"UpdateTime":"2026-04-10T14:01:00+08:00"}]}
    """;
string result = Position.ParseTdx("88",feed);
Check(result.Contains("已離站") && result.Contains("晚 3 分") && result.Contains("松山"), "TDX 動態");
Check(Position.ParseTdx("77",feed).Contains("查無"), "不混用車次");
string sse = """
    event: message
    data: {"result":{"content":[{"text":"88 次｜區間｜晚 3 分\n目前位置：松山（已離站）\n資料更新：2026-04-10 14:01（臺北時間）"}]}}
    """;
Check(Position.ParseFormosa("88", sse).Contains("松山（已離站）"), "公開服務位置與狀態");
Check(!Position.ParseFormosa("88", sse.Replace("目前位置", "表訂")).Contains("回報位置"), "無動態時不推算位置");

var path = Directory.CreateTempSubdirectory("RailNow");
string csv = Path.Combine(path.FullName,"test.csv"), json = Path.Combine(path.FullName,"test.json");
try
{
    var station = new Station("0980", "南港");
    Board.Save(csv, station, now, [b, c]);
    var lines = File.ReadAllLines(csv);
    Check(lines.Length == 3 && lines[1].Contains("誤點5分") && lines[2].Contains("未回報")
        && File.ReadAllBytes(csv).AsSpan().StartsWith("\uFEFF"u8), "CSV 僅有勾選兩班且含 BOM");
    Board.Save(json, station, now, [c]);
    using var doc = JsonDocument.Parse(File.ReadAllText(json));
    var row = doc.RootElement.EnumerateArray().Single();
    Check(row.GetProperty("車站代碼").GetString() == "0980"
        && row.GetProperty("誤點分鐘").ValueKind == JsonValueKind.Null, "JSON 保留前導零與未知值");
}
finally
{
    File.Delete(csv);
    File.Delete(json);
    path.Delete();
}
