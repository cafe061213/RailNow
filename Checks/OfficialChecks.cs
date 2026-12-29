using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using RailNow;

public static class OfficialChecks
{
    private static void Check(bool ok, string test)
    {
        if (!ok) throw new Exception("未通過 " + test);
        Console.WriteLine("PASS " + test);
    }

    public static async Task Run(bool live)
    {
        // 以下為自編資料，只測試解析規則，不對固定日期發出請求。
        var stations = Official.ParseStations("""
            [{"stationCode":"0980","stationName":"南港"},{"stationCode":"1001","stationName":"臺北-環島"},
             {"stationCode":"0980","stationName":"南港"},{"stationName":"缺少站碼"}]
            """);
        Check(stations.Single() == new Station("0980", "南港"), "站碼前導零、去重及排除環島訂票碼");

        var date = new DateTime(2026, 3, 1);
        var rows = Official.ParseBoard("""
            <table class="itinerary-controls"><tr><td>1</td><td>
            <a href="?rideDate=2026/03/01&amp;trainNo=88">自強(3000)88</a>(樹林→花蓮)</td>
            <td>08:10</td><td>花蓮</td><td>備註</td><td>準點</td></tr></table>
            <table class="itinerary-controls tdbg"><tr><td>1</td><td>
            <a href="?rideDate=2026/02/28&amp;trainNo=77">區間77</a>(基隆→樹林)</td>
            <td>00:05</td><td>樹林</td><td>誤點 9 分</td><td></td></tr></table>
            """, date);
        Check(rows.Count == 2 && rows[0].Number == "77", "順逆行合併、按出發時間排序");
        Check(rows[0].Day == date.AddDays(-1) && rows[0].Scheduled == date.AddMinutes(5), "跨月始發日");
        Check(rows[0].Status == "未回報" && rows[0].Delay == null, "空白狀態不採用備註或推定準點");
        Check(rows[1].Kind == "自強(3000)" && rows[1].Origin == "樹林" && rows[1].Destination == "花蓮"
            && rows[1].Delay == 0, "特殊車種、起訖站與準點");

        var route = Official.ParseRoute("""
            <table class="itinerary-controls tdbg">
            <tr><td>松山</td><td>23:56</td><td>23:57</td><td>誤點 12 分</td></tr>
            <tr><td>臺北</td><td>00:03</td><td>00:05</td><td>停駛</td></tr></table>
            """);
        Check(route.Count == 2 && route[0].Station == "松山" && route[0].Delay == 12
            && route[1].Arrival == "00:03" && route[1].Departure == "00:05", "逐站時刻與多位數誤點");
        Check(route[1].Status == "停駛" && route[1].Delay == null, "保留特殊狀態");
        bool rejected = false;
        try { Official.ParseBoard("<p>系統維護中</p>", date); }
        catch (InvalidDataException) { rejected = true; }
        Check(rejected, "辨識非班表頁面");
        if (!live) return;

        var ct = CancellationToken.None;
        var catalog = await Official.StationsAsync(ct);
        var taipei = catalog.Single(s => s.Code == "1000");
        Check(taipei.Name == "臺北", $"車站名錄共 {catalog.Count} 站");
        var now = DateTimeOffset.UtcNow.ToOffset(TimeSpan.FromHours(8)).DateTime;
        var board = await Official.BoardAsync(taipei, now.Date, ct);
        Check(board.Count > 0 && board.All(t => t.Scheduled.Date == now.Date), $"臺北當日 {board.Count} 班");
        var near = board.MinBy(t => (t.Scheduled - now).Duration())!;
        var calls = await Official.RouteAsync(near.Number, near.Day, ct);
        Check(calls.Any(c => c.Station == taipei.Name), $"{near.Number} 次共 {calls.Count} 站，含臺北");
    }
}
