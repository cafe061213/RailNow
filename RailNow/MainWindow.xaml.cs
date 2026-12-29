using Microsoft.Win32;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace RailNow;

public partial class MainWindow : Window
{
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly CancellationTokenSource life = new();
    private CancellationTokenSource? boardRequest, routeRequest;
    private List<Train> trains = [], snapshot = [];
    private List<Row> rows = [];
    private Station station = new("1000", "臺北");
    private Train? followed;
    private DateTime fetched, exportTime;
    private int remaining = 60, mode;
    private bool loading, ranking, wholeDay, settingStation, catalogReady;
    private static DateTime Now => DateTimeOffset.UtcNow.ToOffset(TimeSpan.FromHours(8)).DateTime;
    private bool Exporting => Overlay.Visibility == Visibility.Visible;
    private string Guide => Position.HasKeys ? "按「查即時位置」向交通部 TDX 取得最新回報。"
        : "按「查即時位置」經 Formosa MCP 查詢 TDX。共享服務有次數限制。";

    public MainWindow()
    {
        InitializeComponent();
        if (SystemParameters.WorkArea.Width < Width || SystemParameters.WorkArea.Height < Height)
            WindowState = WindowState.Maximized;
        SizeChanged += (_, _) =>
        {
            double scale = Math.Min(1, Math.Min((ActualWidth - 16) / 1200, (ActualHeight - 39) / 790));
            Page.LayoutTransform = new ScaleTransform(Math.Max(.45, scale), Math.Max(.45, scale));
        };
        foreach (RadioButton button in Cities.Children)
            button.Checked += async (_, _) =>
            {
                if (!settingStation) await SwitchStation(new((string)button.Tag, (string)button.Content));
            };
        foreach (RadioButton button in Modes.Children)
            button.Checked += (_, _) => { mode = Modes.Children.IndexOf(button); Filter(false); };
        Stations.DropDownClosed += async (_, _) => await SelectStation();
        Stations.PreviewKeyDown += async (_, e) =>
        {
            if (e.Key == Key.Enter && !Stations.IsDropDownOpen) { e.Handled = true; await SelectStation(); }
        };
        TrainNo.TextChanged += (_, _) => Location.Text = Guide;
        TrainNo.KeyDown += (_, e) => { if (e.Key == Key.Enter) OpenRoute(sender: this, e); };
        Query.TextChanged += (_, _) =>
        {
            Hint.Visibility = Query.Text == "" ? Visibility.Visible : Visibility.Collapsed;
            Clear.Visibility = Query.Text == "" ? Visibility.Collapsed : Visibility.Visible;
            Filter(false);
        };
        Loaded += async (_, _) =>
        {
            Stations.ItemsSource = Cities.Children.OfType<RadioButton>()
                .Select(b => new Station((string)b.Tag, (string)b.Content)).ToList();
            Stations.SelectedItem = station;
            Location.Text = Guide;
            timer.Tick += Tick;
            timer.Start();
            UpdateClock();
            await Task.WhenAll(GetStations(), RefreshBoard(true));
        };
        Closed += (_, _) => { timer.Stop(); life.Cancel(); };
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape && Exporting) CloseExport();
            if (e.Key == Key.F5 && !Exporting && !loading) Reload(this, e);
        };
    }

    private async Task GetStations()
    {
        try
        {
            var all = await Official.StationsAsync(life.Token);
            Stations.ItemsSource = all;
            Stations.SelectedItem = all.FirstOrDefault(s => s.Code == station.Code);
            Sources.Text = $"臺鐵公司  /  站別與逐站動態　·　開放資料 {all.Count} 站　·　交通部 TDX";
            catalogReady = true;
        }
        catch (Exception ex) when (IsDataError(ex))
        { Sources.Text = "車站名錄暫時無法取得，仍可使用四個常用站。按更新重試。"; }
    }

    private async Task SelectStation()
    {
        var selected = Stations.Items.OfType<Station>().FirstOrDefault(s =>
            s.Name == Stations.Text.Trim().Replace('台','臺') || s.Code == Stations.Text.Trim());
        if (selected == null)
        {
            Stations.Text = station.Name;
            Saved.Text = "找不到車站，請從清單選擇";
            return;
        }
        await SwitchStation(selected);
    }

    private async Task SwitchStation(Station target)
    {
        if (target.Code == station.Code) { Stations.Text = station.Name; return; }
        station = target;
        settingStation = true;
        foreach (RadioButton button in Cities.Children) button.IsChecked = (string)button.Tag == target.Code;
        Stations.SelectedItem = target;
        Stations.Text = target.Name;
        settingStation = false;
        trains.Clear();
        followed = null;
        routeRequest?.Cancel();
        TrainNo.Clear();
        Calls.ItemsSource = null;
        TripTitle.Text = RouteStatus.Text = "";
        Query.Clear();
        ((RadioButton)Modes.Children[0]).IsChecked = true;
        Filter(false);
        await RefreshBoard(true);
    }

    private void UpdateClock()
    {
        Clock.Text = Now.ToString("MM/dd   HH:mm:ss");
        Auto.Text = loading ? "正在讀取臺鐵官網…" : $"臺灣時間   ·   車站看板每 60 秒更新   /   {remaining} 秒後";
    }

    private async void Tick(object? sender, EventArgs e)
    {
        if (!loading) remaining--;
        if (Now.Second == 0 && !loading && !Exporting && trains.Count > 0)
        {
            if (Now.Date != fetched.Date) remaining = 0;
            else Filter(true);
        }
        UpdateClock();
        if (remaining <= 0 && !loading) await RefreshBoard(false);
    }

    private async void Reload(object sender, RoutedEventArgs e)
    {
        await Task.WhenAll(RefreshBoard(false), catalogReady ? Task.CompletedTask : GetStations());
    }

    private static bool IsDataError(Exception ex) => ex is IOException or TimeoutException
        or InvalidDataException or OperationCanceledException or System.Net.Http.HttpRequestException
        or InvalidOperationException or FormatException;

    private async Task RefreshBoard(bool switched)
    {
        boardRequest?.Cancel();
        using var request = CancellationTokenSource.CreateLinkedTokenSource(life.Token);
        boardRequest = request;
        loading = true;
        Refresh.IsEnabled = false;
        TitleStation.Text = station.Name + "站";
        Sync.Text = "讀取動態中";
        Dot.Fill = Brushes.DarkOrange;
        if (switched) EmptyTable.Text = "正在取得本站列車狀態…";
        UpdateClock();
        try
        {
            var date = Now.Date;
            var next = await Official.BoardAsync(station, date, request.Token);
            request.Token.ThrowIfCancellationRequested();
            if (date != Now.Date)
            {
                Sync.Text = "日期切換中";
                await RefreshBoard(switched);
                return;
            }
            fetched = Now;
            trains = next;
            Dot.Fill = Brushes.MediumSeaGreen;
            Sync.Text = $"擷取  {fetched:HH:mm:ss}";
            Sync.ToolTip = null;
            if (Saved.Text.StartsWith("更新失敗")) Saved.Text = "";
            Filter(!switched);
            if (followed == null)
            {
                var nearest = next.MinBy(t => (t.Scheduled - Now).Duration())!;
                await ShowRoute(nearest);
            }
            else
            {
                var match = next.FirstOrDefault(t => t.Number == followed.Number && t.Day == followed.Day);
                if (match != null) await ShowRoute(match, false);
                else if (followed.Scheduled.Date < date)
                    await ShowRoute(next.MinBy(t => (t.Scheduled - Now).Duration())!);
                else await ShowRoute(followed, false);
            }
        }
        catch (Exception ex) when (IsDataError(ex))
        {
            if (request.IsCancellationRequested) return;
            Sync.Text = trains.Count == 0 ? "取得失敗" : $"舊資料  {fetched:MM/dd HH:mm}";
            if (trains.Count == 0) EmptyTable.Text = "本站暫無資料，請更換車站或按更新重試。";
            Saved.Text = "更新失敗，請檢查網路或稍後再試";
            Sync.ToolTip = ex.Message;
        }
        finally
        {
            if (boardRequest == request)
            {
                boardRequest = null;
                loading = false;
                Refresh.IsEnabled = true;
                remaining = trains.Count > 0 && fetched.Date < Now.Date ? 10 : 60;
                UpdateClock();
            }
        }
    }

    private void Filter(bool preserve)
    {
        var keep = rows.Where(r => preserve && r.Checked).Select(r => (r.Train.Day, r.Train.Number)).ToHashSet();
        var now = Now;
        var list = Board.Filter(trains, now, wholeDay, mode, Query.Text);
        rows = list.Select(t => new Row(t, now) { Checked = keep.Contains((t.Day,t.Number)) }).ToList();
        Rows.ItemsSource = rows;
        if (!preserve) { Table.ScrollToHome(); Saved.Text = ""; }
        Count.Text = list.Count.ToString();
        OnTime.Text = list.Count(t => t.Delay == 0).ToString();
        Late.Text = list.Count(t => t.Delay > 0).ToString();
        Unknown.Text = list.Count(t => t.Delay == null).ToString();
        ChartTitle.Text = ranking ? "誤點排行" : "準誤點分布";
        ChartNote.Text = ranking ? "最多五班   /   分鐘" : "依目前篩選條件   /   班次";
        Swap.Content = ranking ? "查看準誤點分布" : "查看誤點排行";
        bool draw = list.Count > 0 && (!ranking || list.Any(t => t.Delay > 0));
        Chart.Visibility = draw ? Visibility.Visible : Visibility.Hidden;
        if (draw) Chart.Model = Charts.Create(list, ranking);
        EmptyChart.Text = draw ? "" : list.Count > 0 ? "目前篩選的班次沒有誤點回報" : "沒有可統計的班次";
        EmptyTable.Text = rows.Count > 0 ? "" : trains.Count == 0
            ? loading ? "正在讀取車站動態…" : "請按更新重試"
            : "找不到符合的車次，請切換全日或調整條件";
        SelectionInfo();
    }

    private void SwitchChart(object sender, RoutedEventArgs e) { ranking = !ranking; Filter(true); }
    private void TogglePeriod(object sender, RoutedEventArgs e)
    {
        wholeDay = !wholeDay;
        Period.Content = wholeDay ? "本站全日  ↻" : "前後 60 分  ↻";
        Filter(false);
    }
    private void ClearSearch(object sender, RoutedEventArgs e) => Query.Clear();
    private async void Follow(object sender, RoutedEventArgs e) =>
        await ShowRoute(((Row)((Button)sender).DataContext).Train);

    private async void OpenRoute(object sender, RoutedEventArgs e)
    {
        var number = TrainNo.Text.Trim();
        if (!Valid(number)) return;
        var train = trains.FirstOrDefault(t => t.Number == number)
            ?? new Train(number, "", "", "", Now.Date, Now, "", null);
        await ShowRoute(train);
    }

    private bool Valid(string number)
    {
        if (number.Length > 0 && number.All(char.IsAsciiDigit)) return true;
        Location.Text = "請先輸入數字車次。";
        return false;
    }

    private async Task ShowRoute(Train train, bool change = true)
    {
        routeRequest?.Cancel();
        using var request = CancellationTokenSource.CreateLinkedTokenSource(life.Token);
        routeRequest = request;
        followed = train;
        if (change)
        {
            TrainNo.Text = train.Number;
            Calls.ItemsSource = null;
            EmptyRoute.Text = "讀取逐站動態中…";
            TripTitle.Text = $"{train.Kind} {train.Number} 次".Trim();
            RouteStatus.Text = "";
        }
        try
        {
            var route = await Official.RouteAsync(train.Number, train.Day, request.Token);
            request.Token.ThrowIfCancellationRequested();
            TripTitle.Text = $"{train.Kind} {train.Number} 次   {route[0].Station} → {route[^1].Station}".Trim();
            int index = route.FindIndex(c => c.Station == station.Name);
            string state = index >= 0 ? $"{station.Name}站  {route[index].Status}" : "未停靠本站";
            RouteStatus.Text = $"{state}    /    共 {route.Count} 站    /    擷取 {Now:HH:mm:ss}";
            var offset = change ? Math.Max(0, index - 2) * 39 : RouteScroll.VerticalOffset;
            Calls.ItemsSource = route.Select((v,i) => new
            {
                Value = v, Fill = i == index ? "#224B60" : "Transparent",
                Color = v.Delay switch { 0 => "#7FE1C8", > 0 => "#FFC477", _ => "#C2D2DE" }
            }).ToList();
            EmptyRoute.Text = "";
            RouteScroll.ScrollToVerticalOffset(offset);
        }
        catch (Exception ex) when (IsDataError(ex))
        {
            if (request.IsCancellationRequested) return;
            Calls.ItemsSource = null;
            RouteStatus.Text = $"始發日 {train.Day:MM/dd}   /   暫無逐站資料";
            EmptyRoute.Text = "請確認車次或稍後再試";
        }
        finally { if (request == routeRequest) routeRequest = null; }
    }

    private async void LocateTrain(object sender, RoutedEventArgs e)
    {
        string number = TrainNo.Text.Trim();
        if (!Valid(number)) return;
        if (followed?.Number != number) OpenRoute(this, e);
        Locate.IsEnabled = false;
        Location.Text = $"正在讀取 {number} 次的 TDX 回報…";
        try
        {
            string response = await Position.LocateAsync(number, life.Token);
            if (TrainNo.Text.Trim() == number) Location.Text = response;
        }
        catch (OperationCanceledException) { }
        finally { Locate.IsEnabled = true; }
    }

    private void SelectionInfo()
    {
        int count = rows.Count(r => r.Checked);
        Picked.Text = $"已選取 {count} 班";
        Export.IsEnabled = count > 0;
        SelectAll.IsEnabled = rows.Count > 0;
        SelectAll.Content = count > 0 && count == rows.Count ? "取消全選" : "全選";
    }

    private void SelectRow(object sender, RoutedEventArgs e)
    {
        Saved.Text = "";
        SelectionInfo();
    }

    private void ToggleAll(object sender, RoutedEventArgs e)
    {
        bool check = rows.Any(r => !r.Checked);
        foreach (var row in rows) row.Checked = check;
        Rows.Items.Refresh();
        Saved.Text = "";
        SelectionInfo();
    }

    private void ShowExport(object sender, RoutedEventArgs e)
    {
        // 開啟對話框時凍結所選車次。背景更新不會替換待寫入的數值。
        snapshot = rows.Where(r => r.Checked).Select(r => r.Train).ToList();
        exportTime = fetched;
        if (snapshot.Count == 0) return;
        FileSummary.Text = $"{station.Name}站  /  {snapshot.Count} 班列車  /  擷取 {exportTime:MM/dd HH:mm:ss}";
        Preview.Text = string.Join("\n", snapshot.Take(4).Select(s =>
            $"{s.Scheduled:HH:mm}　{s.Number} 次　往{s.Destination}　·　{s.Status}"));
        if (snapshot.Count > 4) Preview.Text += $"\n另有 {snapshot.Count - 4} 班";
        SaveHint.Text = "快速儲存至「文件」下的 RailNow 資料夾。";
        Overlay.Visibility = Visibility.Visible;
        foreach (UIElement element in Page.Children)
            if (element != Overlay) element.IsEnabled = false;
        Quick.Focus();
    }

    private void CloseExport()
    {
        Overlay.Visibility = Visibility.Collapsed;
        foreach (UIElement element in Page.Children) element.IsEnabled = true;
        Export.Focus();
    }

    private void HideExport(object sender, RoutedEventArgs e) => CloseExport();
    private string Extension => Json.IsChecked == true ? "json" : "csv";
    private string FileName => $"RailNow_{station.Name}_{Now:yyyyMMdd_HHmmss_fff}.{Extension}";
    internal string Folder { get; set; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "RailNow");

    private void SaveQuickly(object sender, RoutedEventArgs e) => Save(Path.Combine(Folder, FileName));

    private void ChoosePath(object sender, RoutedEventArgs e)
    {
        var dialog = new SaveFileDialog
        {
            FileName = FileName, Title = "另存列車動態", DefaultExt = "." + Extension,
            Filter = $"{Extension.ToUpperInvariant()} (*.{Extension})|*.{Extension}"
        };
        if (dialog.ShowDialog(this) == true) Save(dialog.FileName);
    }

    private void Save(string path)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            Board.Save(path, station, exportTime, snapshot);
            CloseExport();
            Saved.Text = $"已儲存 {snapshot.Count} 班  ·  {Path.GetFileName(path)}";
            Saved.ToolTip = path;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            SaveHint.Text = "儲存失敗，請確認檔案格式、使用權限，或另選資料夾。";
        }
    }
}
