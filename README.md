# RailNow 臺鐵即時動態

以 C#、.NET 8 和 WPF 製作的臺鐵車站看板。輸入車次可同時查看沿途停靠站與最近一次回報位置，也可用準誤點圖表分析本站班次，勾選部分資料輸出 CSV 或 JSON。

![臺北站即時看板與 1288 次列車回報](docs/RailNow-Preview.png)

[期末專題報告與程式碼](docs/RailNow-Report.pdf) · [影片旁白](docs/Narration.txt) · [示範匯出的兩筆 CSV](examples/TrainStatus.csv)

## 執行

- 免安裝版適用於 Windows x64。先完整解壓縮，再開啟 `RailNow.exe`。免安裝版已含 .NET 執行階段。查詢時需要網路。
- 開發版需要 Windows、.NET 8 SDK。Visual Studio 可選「.NET 桌面開發」，開啟 `RailNow.sln` 後以 `RailNow` 為啟動專案。第一次建置會從 NuGet 還原套件。
- 在方案根目錄也能用以下指令建置與啟動。

```powershell
dotnet build RailNow.sln -c Release
dotnet run --project RailNow -c Release
```

## 操作

1. 啟動預設顯示臺北站。從下拉清單選站、輸入站名後按 Enter 或選常用站。車站看板每輪更新完成後倒數 60 秒，可按「更新」或 F5 手動重讀。右上角標示最近的擷取時間，更新失敗時會顯示舊資料提示。
2. 預設顯示本站當天前後各 60 分鐘的班次，依表訂時間距現在的遠近排列。「相對表訂」表示與表訂開車時間相差幾分鐘。點「前後 60 分」可切換本站全日，凌晨沒有近期列車時也可以查全日。切換搜尋與時段會清除選取。
3. 左側輸入車次、車種或起訖站。可點「誤點」「準點」「其他 / 未報」篩選，或在準誤點分布與誤點前五名圖表間切換。站別狀態依臺鐵原始資料，空白顯示未回報。
4. 按「查看」追蹤該班車。右側逐站清單可滾動，底色標示所查車站。也可在右側輸入數字車次，再按「查停靠站」。列車未經本站時，以當日始發的班次查詢。
5. 點「查即時位置」才會向位置服務發出車次查詢。請留意 TDX 回報時間。列車位置依最後回報站呈現，可能有延遲。站別狀態與位置分開更新，不能用前一站的延誤直接預測下一站。
6. 勾選一班以上，按「匯出選取資料」，確認預覽並選擇格式。「快速儲存」放在 Windows「文件」下的 `RailNow` 資料夾，也可以「另存新檔」。輸出含本站、車次、起訖、始發日、本站表訂開車、本站狀態、誤點分鐘與擷取時間。CSV 以 UTF-8 BOM 編碼，未知分鐘為空白。JSON 保留 null。輸出的是勾選列的本站資料，右側的列車即時位置需另行查詢。

## 資料與使用限制

- [臺鐵車站基本資料集 33425](https://data.gov.tw/dataset/33425) 由臺鐵公司發布。啟動時讀取 JSON 名錄，移除重複站碼與環島訂票代碼。名錄讀取失敗時，仍可用臺北、臺中、高雄及花蓮四個常用站。
- [臺鐵公司查詢頁](https://www.railway.gov.tw/tra-tip-web/tip/tip001/tip112/gobytime) 提供本站和各停靠站的班次及準誤點。公開頁面結構若改變，需要調整 Official.cs。請以車站現場及官方公告為準。
- [臺鐵列車即時位置動態資料 161161](https://data.gov.tw/dataset/161161) 由交通部提供，資料介接「交通部TDX平臺」。以上兩項開放資料集依[政府資料開放授權條款第 1 版](https://data.gov.tw/license)使用。
- 免個人金鑰模式透過 [Formosa MCP](https://github.com/ycsmiley/formosa-mcp) 的公開 tra_live 服務按需查詢，僅傳送數字車次。共用服務有快取、每小時及每月額度，本程式另快取相同車次 90 秒。額度用完、無即時回報或服務失效時，仍可使用臺鐵看板和逐站資訊。
- 選用直連模式請在本機設定環境變數 `TDX_CLIENT_ID`、`TDX_CLIENT_SECRET`，再重新開啟應用程式。兩者均有值時會直連 TDX，對相同車次快取 30 秒。請勿將實際金鑰寫入原始碼、提交 GitHub 或放入影片。此模式以離線回應測試解析，未使用私人金鑰實測。

## 測試與發布

```powershell
dotnet run --project Checks -c Release
dotnet run --project Checks -c Release -- --live
dotnet publish RailNow -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -o publish
```

第一組含 18 項離線檢查。第二組增加 3 項連線檢查，驗證站名錄、臺北當日班次、最近一班逐站資料，不呼叫共用位置服務。錄影另實測 1288 次的 TDX 位置。示範日期為 2026 年 12 月 28 日，實際查詢結果隨時間改變。examples/TrainStatus.csv 是影片的實際輸出，examples/TrainStatus.json 是另一輪匯出測試。

## 專案檔案

| 路徑 | 內容 |
| --- | --- |
| RailNow/MainWindow.xaml 與 .xaml.cs | 主視窗、更新計時、查詢與勾選 |
| RailNow/Official.cs | 車站名錄、車站看板及停靠站 |
| RailNow/Position.cs | TDX 授權、公開服務、狀態解析與快取 |
| RailNow/Board.cs | 篩選、排序與部分存檔 |
| RailNow/Charts.cs、Theme.xaml | OxyPlot 統計圖及 WPF 樣式 |
| Checks | 可執行的離線與連線測試 |

參考 [WPF 範例 6](https://github.com/chendh/2026_WpfApp6)。使用 [OxyPlot.Wpf 2.2.0](https://www.nuget.org/packages/OxyPlot.Wpf/2.2.0) 與 [Html Agility Pack 1.11.72](https://www.nuget.org/packages/HtmlAgilityPack/1.11.72)，套件授權附於根目錄。列車插畫與圖示為本專題自製。開發、文件與示範影片製作使用 AI 協助。
