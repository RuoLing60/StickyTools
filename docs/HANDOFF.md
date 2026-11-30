# 交接文件：上班用小工具（StickyTools）

- 文件日期：2026-11-30（最後更新）
- 對應程式版本：**1.4.4**（`src/StickyTools.App/StickyTools.App.csproj` 的 `<Version>`）
- 專案根目錄：`D:\Users\Downloads\VS-Code\WorkApp\上班用小工具`
- 本文件目的：讓完全沒有前情記憶的人（或模型）讀完就能接手修改、建置、驗證。

---

## 最近變更（1.3.4 → 1.4.4）

| 版本 | 變更 | 檔案 |
|---|---|---|
| 1.4.4 | 更新換檔改成「舊 exe 改名 → 新 exe 搬入」，失敗會還原並把程式開回來；過程記在 `%TEMP%\StickyTools-update.log` | `App.xaml.cs`（`ApplyUpdate`） |
| 1.4.4 | 「關於」頁的更新說明會去掉 Markdown 記號（`#`、`**`、清單改「•」） | `UpdateService.ShortNotes` |
| 1.4.3 | 更新後自動清理 `%TEMP%\StickyTools-update` 的暫存 exe；下次啟動刪掉 `.old` | `UpdateService.CleanupStaged`、`App.TryDeleteOldExe` |
| 1.4.2 | **最後修改時間只在真的編輯內文時更新**：關閉便利貼／結束程式不再蓋時間；換紙色也不算編輯 | `NoteDatabase.UpdateContent(touchUpdatedAt)`、`NoteWindow.Persist` |
| 1.4.0 | 「關於」頁新增手動更新（檢查 → 下載 → 換檔 → 重開）；一天一次背景檢查並用系統匣氣球提示 | `Services/UpdateService.cs`、`AboutWindow` |
| 1.4.0 | 發版自動化：推 `v*` 標籤由 GitHub Actions 建置並附上 exe | `.github/workflows/build-release.yml` |
| 1.3.4 | 輸入法定位改掛視窗訊息（`WM_IME_STARTCOMPOSITION` 等），組字框不再跑到螢幕左上角 | `Helpers/ImeHelper.cs` |
| 1.3.4 | 便利貼主題色改成**視窗內面板**，不再用 `Popup` | `NoteWindow.OpenThemeSheet` |
| 1.3.3 | 新增健康記錄（每分鐘：控制代碼／GDI／USER／記憶體／CPU／便利貼數／畫布卡片數），系統匣可匯出 | `Services/HealthMonitor.cs` |

> **健康記錄不可移除**，理由與用法見下方「關鍵注意事項」。

---

## 專案目標

「上班用小工具」是一個可攜式的 Windows 桌面便利貼程式：一個單檔 exe 加一個 SQLite 資料庫，放在 USB 或資料夾就能在另一台 Windows 10/11 x64 直接執行、不需要安裝。它給需要把零散工作事項一直擺在桌面上的人使用（目前由作者本人與一位固定使用者日常使用），核心是「控制台（自由畫布放便利貼與圖片）」加「多張可自由縮放、各自上色的便利貼視窗」，資料全部留在本機、不連網、不寫登錄檔。

---

## 目前架構

入口點：`src/StickyTools.App/App.xaml.cs` 的 `App.OnStartup`。它依序建立 `NoteDatabase`、`AppSettingsService`、`NoteWindowManager`、`TrayService`、`ConsoleWindow`，然後把 `IsOpen` 的便利貼重新開起來。`Cleanup()` 負責收尾（存檔、關 DB、釋放單一實例 mutex）。

### 視窗

| 檔案 | 職責 |
|---|---|
| `Views/ConsoleWindow.xaml` / `.xaml.cs` | 控制台：畫布、分頁（畫布 1、2…）、選取／框選、畫筆、貼圖、主題色面板、最大化／縮放、系統匣隱藏。核心方法：`ApplyConsoleTheme()`、`AccentButton_Click()`、`BuildThemeSheet()`、`ApplyTheme()`、`UpdateCanvasExtent()`、`RebuildTabs()`、`DeleteTab()` |
| `Views/NoteWindow.xaml` / `.xaml.cs` | 便利貼視窗。版面五列：標題列 40 / 置頂＋透明度 32 / 內文 `*` / 工具列 40 / 狀態列 28。內文是 `RichTextBox`（`Editor`）＋浮動物件層 `ObjectLayer`（`Canvas`）。核心方法：`LoadObjects()`、`AddObjectView()`、`AddImageObject()`、`AddTableObject()`、`InsertImageAsObject()`、`MigrateInlineImages()`、`OnObjectChanged()`、`RemoveObject()`、`ApplyPalette()`、`SyncToolbar()`、`ApplyLineSpacing()`、`ToggleMaximize()` |
| `Views/AboutWindow.xaml` / `.xaml.cs` | 「關於」卡片，版本號從 `Assembly.GetName().Version` 讀 |

### 自訂控制項

| 檔案 | 職責 |
|---|---|
| `Controls/NoteImageObject.xaml` / `.xaml.cs` | 便利貼上的浮動圖片：拖曳移動、八向縮放（`Body_MouseMove`、`Handle_DragDelta`） |
| `Controls/NoteTableObject.cs` | 便利貼上的浮動表格（純 C#，無 XAML）：`Grid` ＋每格一個 `TextBox`。`TryBeginResize()` 拖欄寬列高、`MergeCells()`／`SplitCell()`、`DistributeColumns()`／`DistributeRows()`、`InsertRow/Column()`、`DeleteRows/Columns()`、`OnRightDown()` 建右鍵選單、左上角 `_grip` 拖曳整張表 |
| `Controls/CanvasNoteItem.xaml` / `.xaml.cs` | 控制台上的便利貼卡片（唯讀 `RichTextBox` 預覽 ＋ 八個縮放控制點） |
| `Controls/CanvasImageItem.xaml` / `.xaml.cs` | 控制台上的圖片物件（八向縮放、拖曳） |
| `Controls/DrawingSurface.cs` | 畫筆圖層，每次落筆是一個 JSON 快照，支援 undo/redo 並存 DB |
| `Controls/OpacityBar.cs` | 自訂透明度拉柄（`Value` / `Minimum` / `Accent` / `TrackBrush`） |
| `Controls/ImageResizeAdorner.cs` | 舊的「內文內嵌圖片」縮放裝飾器，仍被 `NoteWindow` 引用（見已知問題） |

### Helper

| 檔案 | 職責 |
|---|---|
| `Helpers/AppTheme.cs` | 主題色計算：`ConsoleTheme(Color)` 產生控制台整套色票（chrome／accent／canvas／scrollbar…）、`NoteTheme(NotePaletteInfo)` 產生便利貼整套色票、`SnapTextColor()` 把舊文字顏色對應到 10 色 |
| `Helpers/NotePalette.cs` | 便利貼 10 種紙色（Yellow、Red、Pink、Purple、Blue、Teal、Green、Orange、Gray、Black）與 `IsDark()` |
| `Helpers/PalettePopup.cs` | 色票彈出視窗；`ContentColors` 是畫筆與文字顏色共用的 10 色；`ConsoleThemes` 是控制台 8 個主題色 |
| `Helpers/RichTextHelper.cs` | XamlPackage 存取、圖片列舉／插入／移除、段落列舉、`ApplyLineSpacing()`、`NormalizeLineSpacing()`、`NormalizeTextColors()` |
| `Helpers/ImageLoader.cs` | 剪貼簿／檔案／PNG 位元組讀寫、`DownscaleForDisplay()`、`EncodePng()`、`FromBytes()`、`EncodeThumbnail()` |
| `Helpers/TablePickerPopup.cs` | 「插入表格」彈出：10×8 拉格 ＋ 欄／列數字輸入 ＋ 插入 |
| `Helpers/WindowResizeBehavior.cs` | 無邊框視窗八向縮放；`Inset` 讓感應區貼齊可見邊框、`Suspended` 在最大化時停用 |
| `Helpers/YearConverter.cs` | 民國／西元轉換（`114`↔`2025`） |
| `Helpers/PortableStorage.cs` | 決定 DB 路徑：exe 旁優先，不可寫則 `%LOCALAPPDATA%\StickyTools\上班用小工具.db` |
| `Helpers/ScreenHelper.cs` | 工作區範圍與視窗位置夾限 |
| `Helpers/SliderDragBehavior.cs` | 滑桿拖曳輔助 |

### 資料與服務

| 檔案 | 職責 |
|---|---|
| `Data/NoteDatabase.cs` | SQLite。`EnsureSchema()` 建表與向前相容的 `ALTER TABLE`；資料表：`Notes`、`Settings`、`Tabs`、`CanvasImages`、`InkSteps`、`NoteObjects`。浮動物件 CRUD：`LoadNoteObjects/InsertNoteObject/UpdateNoteObject/DeleteNoteObject/DeleteNoteObjects` |
| `Data/AppSettingsService.cs` | 設定快取。DB 鍵：`console.x`、`console.y`、`console.width`、`console.height`、`console.opacity`、`console.topmost`、`console.theme`、`tray.hint`、`markdown.shortcuts`（已無作用） |
| `Services/NoteWindowManager.cs` | 便利貼視窗生命週期、`Notes` 集合、`CreateNote()`、`Delete()`、`DeleteTabNotes()` |
| `Services/TrayService.cs` | 系統匣圖示與選單（顯示控制台／新增便利貼／關於／結束） |
| `Services/SingleInstance.cs` | 單一實例 mutex，第二次啟動會叫出既有控制台 |
| `Services/CanvasClipboard.cs` | 控制台便利貼／圖片的複製貼上 |

### 模型

`Models/Note.cs`（便利貼資料，含 `CanvasX/Y/Width/Height` 給控制台卡片用）、`Models/NoteObject.cs`（浮動物件：`Kind` = `image` / `table`，`Data` 存 PNG 位元組、`Payload` 存 `TableModel` 的 JSON）、`Models/CanvasTab.cs`、`Models/CanvasImage.cs`、`Models/DrawingDocument.cs`、`Models/AppSettings.cs`。

### 樣式

`Themes/Theme.xaml`：全域樣式與筆刷。**所有筆刷都用 `{DynamicResource ...}`**，讓每個視窗可以在自己的 `Resources` 覆寫成一整套主題色（見「關鍵注意事項」）。

---

## 已完成的決定

1. **技術棧：C# / .NET 9 / WPF（`net9.0-windows`）**。選 WPF 是因為需要透明無邊框視窗、豐富文字與列印級排版；不選 WinUI 是因為單檔可攜與 `RichTextBox`／`FlowDocument` 生態成熟。
2. **發佈方式：`dotnet publish` 單檔、self-contained、win-x64、壓縮**，輸出約 68 MB。理由：使用者要「複製一個 exe 就能用」，不能要求對方裝 .NET。
3. **資料：SQLite（`Microsoft.Data.Sqlite` 9.0.11），DB 放在 exe 旁邊**。理由：可攜、單一檔案；資料夾不可寫時才退回 `%LOCALAPPDATA%\StickyTools`。
4. **不使用 `WindowChrome`**。`WindowChrome` 與 `AllowsTransparency` 衝突，所以自己用 `WindowResizeBehavior` 做八向縮放、用 `Thumb`／滑鼠事件做視窗拖曳。
5. **主題採「視窗層級資源覆寫 + DynamicResource」**。`AppTheme.Apply(window, map)` 把整組 brush 寫進該視窗的 `Resources`，所以控制台與每張便利貼可以各自一套色，且 hover／選取／捲軸一次跟著換。
6. **便利貼內文不換行**（使用者明確要求）。做法：`NoteWindow.DocumentWidth = 2600`，載入文件後設定 `Editor.Document.PageWidth = 2600`；視窗變窄時改用水平捲軸，不重新斷行。
7. **圖片與表格改成「浮動物件」**，不再塞進 `FlowDocument`。理由：`FlowDocument` 的圖片只能跟著文字流、表格不能合併儲存格也不能自由搬移；使用者要求「像控制台物件一樣自由」。
8. **表格自製**（`NoteTableObject`，`Grid` ＋ `TextBox`）。理由：`FlowDocument.Table` 沒有列高、不能合併儲存格、不能拖動整張表。代價是儲存格目前只有純文字。
9. **共同 10 色調色盤**（`PalettePopup.ContentColors`）：畫筆顏色與便利貼文字顏色同一組，使用者明確要求。
10. **行距語意：1.0 = 字型的自然行距**。使用者反映「一般文字 1.2 和表格內 1.2 看起來差很多」；改成 1.0 代表自然行距後，內文與表格儲存格完全一致。
11. **便利貼紙色移除「奶油」**（使用者要求移除指定顏色），舊資料在 `EnsureSchema()` 內以 `UPDATE Notes SET Color='Yellow' WHERE Color='Cream'` 遷移。
12. **控制台調色盤移除橘色與金色**（使用者要求），剩 8 色；第二色改成琥珀黃避免與珊瑚紅太像。
13. **Markdown 快捷語法完全移除**（使用者要求），`MarkdownService.cs` 已刪除；所有格式改用工具列／浮動格式列。
14. **舊版內嵌圖片在開啟便利貼時自動轉成浮動物件**（`NoteWindow.MigrateInlineImages()`），避免使用者舊筆記的圖片卡在左側。
15. **圖片以 PNG 位元組存進 `NoteObjects.Data`，不經過 `XamlPackage`**。理由：剪貼簿來的 `BitmapFrameDecode` 無法被 XamlPackage 序列化，會跳「無法序列化非公用型別」錯誤。

---

## 目前進度

### ✅ 已完成並實測

- 控制台主題色（8 色 ＋ 自訂 `#RRGGBB`）套用整個控制台：工作列、分頁、按鈕、hover、選取、框選填色、捲軸、畫布淡染。
- 控制台畫布白底（現在是依主題色 9% 淡染）、上下深色工作列、最大化貼齊直角無縫隙、最大化時畫布等於工作區（無捲軸）。
- 控制台調色盤改為視窗內面板（`ThemeSheet`）：點面板外、Esc、再按一次按鈕、按「套用」都會關閉。
- 控制台視窗四角四邊可縮放、感應區貼齊可見邊框；畫布上的便利貼卡片與圖片物件八向縮放。
- 分頁：新增／改名／拖曳排序／右鍵刪除；**選取分頁後按 Delete 可刪除**（會跳確認，最後一個不能刪）。
- 畫筆 10 色（與文字顏色同一組）、3 種粗細、第一筆就是工具列選取的紅色、undo/redo/清除。
- 便利貼：標題列 ＋／表格／⋯／最小化／最大化／關閉；置頂與透明度；四角四邊縮放；標題列、內文、工具列同一個紙色，用輔色細線分隔。
- 便利貼 `⋯` 選單順序：**主題色 → 畫布總覽 → 複製便利貼 → 刪除便利貼**。
- 便利貼 10 種紙色（含曜石黑）；文字顏色 10 色。
- 浮動圖片物件：任意位置拖曳、八向縮放、Delete 刪除、存 DB 後重開仍在。
- 浮動表格物件：拉格或輸入欄列數插入、儲存格輸入、Tab 換格、拖欄寬／列高、合併／分割儲存格、平均分配欄寬／列高、新增／刪除列欄、⠿ 拖曳整張表、框線固定黑色。
- 行距欄位（1.0 起，−／＋ 或輸入），套用到選取段落；工具列按鈕會反映游標位置格式（Word 行為），再按一次取消。
- 工具列／按鈕／圖示放大；下方工作列有「清除格式」。
- 控制台透明度最低 30%（`OpacitySlider.Minimum = 0.3`）；便利貼透明度也會被夾在 30% 以上。
- 舊 DB 相容：缺表／缺欄會自動補（`EnsureSchema`），`Notes` 資料保留。
- 水平捲軸：`ScrollBar` 樣式修正（原本橫向 ScrollBar 被固定 `Width=8` 導致高度 0；且 `Track` 沒綁 `Orientation`，導致方向相反）。

### 🟡 做一半／有已知落差

- **畫布卡片「預覽更清楚」只做了銳利度**（使用者選了「只提高銳利度」：ClearType、`TextFormattingMode=Display`、`UseLayoutRounding`、字級 13.5）。若仍覺得不清楚，下一步才是「整張縮圖」或「放大字級」。
- **表格儲存格是純文字**（多行 `TextBox`），沒有粗體／顏色／圖片。
- **舊筆記裡的 `FlowDocument` 表格沒有轉換**成新的浮動表格，只有「新插入」的表格是新版。舊表格仍可用右鍵新增／刪除列欄（`NoteWindow.BuildEditorMenu()` 內的表格子選單）。
- **文字不會繞圖、繞表格**：浮動物件蓋在文字上方。
- **`docs/*.png` 截圖是舊版 UI**（v1.0.x 的奶油色介面），README 仍引用它們。
- **曜石黑主題的透明度條／大頭針外觀**與**控制台水平捲軸方向**已按根因修正，但沒有留截圖證據，需要實機再確認。
- 控制台卡片縮圖（`Note.ThumbnailBytes`）只從「內文文件裡的圖片」產生；圖片改成浮動物件後，含圖片的便利貼卡片不會再有縮圖。

### ⬜ 尚未開始

- 全域快速鍵（目前刻意沒有，避免與其他程式衝突）。
- 表格框線樣式（粗細／顏色／無框線）、儲存格背景色。
- 便利貼內容匯出（PDF／圖片／Markdown 都已移除）。
- 多螢幕不同 DPI 的細節驗證。
- 自動化 UI 測試（目前只有人工 ＋ 一次性 PowerShell/UIA 腳本，且那些腳本沒有留在專案裡）。

---

## 待辦與下一步

依優先序：

1. ~~**搶救 `build.ps1` 的資料風險（最高優先）**~~ ✅ 已完成（1.3.3）
   檔案：`build.ps1`。目前 `Remove-Item dist\publish -Recurse -Force` 會**連 `dist\publish\上班用小工具.db`（使用者真實資料）一起刪掉**。已有兩次靠手動備份救回。
   要做：刪除前先把 `dist\publish\上班用小工具.db` 複製到 `dist\backup\<timestamp>.db`，或在腳本開頭偵測到 DB 就中止並提示。

2. **實機回歸測試 v1.2.0**
   檔案：不需要改程式，先確認再改。重點：
   - 曜石黑便利貼：大頭針、透明度條、工具列 hover、內文可讀性。
   - 控制台水平捲軸：內容超出時往右拖是否往右捲。
   - 舊資料：4 張便利貼、內嵌表格是否仍正常開啟。
   - 便利貼貼上圖片 → 刪除 → 重開，確認沒有「無法序列化」錯誤（`%TEMP%\StickyTools-error.log`）。

3. **舊內嵌表格轉換**
   檔案：`src/StickyTools.App/Views/NoteWindow.xaml.cs`（可仿 `MigrateInlineImages()` 寫 `MigrateInlineTables()`）＋ `Controls/NoteTableObject.cs`（需要一個「從 TableModel 建表」的入口，目前是建構子讀 `NoteObject.Payload`）。
   要做：開啟舊筆記時，把 `FlowDocument` 的 `Table` 逐格取出文字，建成 `NoteObject{Kind="table"}`，再從文件移除。

4. **表格儲存格支援富文字**
   檔案：`Controls/NoteTableObject.cs`（`Build()` 內把 `TextBox` 換成 `RichTextBox`）＋ `NoteWindow`（`SyncToolbar()`／`ApplyBold()` 等要改為作用在「目前聚焦的儲存格編輯器」，目前寫死 `Editor`）。

5. ~~**更新 `docs/` 截圖與 README**~~ ✅ 已完成（1.4.4）
   README 已改寫成正式發佈頁面，截圖改用 `docs/console.png` 與 `docs/note.png`（用 1.4.4 實機、乾淨資料庫拍攝）。
   舊的 `console-demo.png`、`note-demo.png`、`note-image-demo.png`、`about-demo.png`、`demo-image.png` 已刪除。
   之後改版如果動到介面，記得重拍這兩張並**換新檔名**（GitHub 圖片有快取）。

6. **控制台卡片預覽改進（視情況）**
   檔案：`src/StickyTools.App/Controls/CanvasNoteItem.xaml`、`CanvasNoteItem.xaml.cs`（`RefreshPreview()`）。可選方案：把整份 `FlowDocument` 用 `Viewbox` 等比縮小，或提高字級。

7. **全域快速鍵**
   新增檔案（建議 `Services/HotkeyService.cs`），在 `App.OnStartup` 註冊；注意不要與使用者其他軟體衝突，且要存設定。

### 使用者明確要求、但不在「已完成」清單裡的項目

- 使用者要求「表格要像 Word：合併／分割、拖曳欄寬列高、整張拖動」→ **新表格已支援**，但**舊表格未轉換**（見待辦 3），這是目前最大的落差。
- 使用者要求「便利貼圖片要能自由拖動、從各方向縮放」→ **已支援**，但**只限浮動物件**；舊筆記第一次開啟時會自動轉換，若轉換失敗（找不到視覺座標）該張圖片仍留在文字流裡。
- 使用者要求「便利貼不換行、要有水平捲軸」→ **已支援**。
- 使用者要求「畫布便利貼解析度更清楚」→ **只做了銳利度**（使用者自己在選項中選了這一項）。

---

## 已知問題

1. ~~**`build.ps1` 會刪掉使用者 DB**~~ ✅ 已修：建置前會先把 `dist\publish\上班用小工具.db` 複製到 `dist\backup\上班用小工具-<時間>.db`，備份失敗或大小不符就中止建置。**不要**把這段保護拿掉。
2. **`%TEMP%\StickyTools-error.log`**：未處理例外會寫在這裡並跳 MessageBox。測試後務必檢查這個檔有沒有新記錄。
3. **`Popup` 的歷史坑**：控制台主題面板與便利貼主題色都曾經用 `Popup`（`StaysOpen`）實作，出現「關不掉／點第二次又打開／點了沒反應」的 bug，現在**兩者都已改成視窗內覆蓋層**（`ConsoleWindow.ThemeSheet`、`NoteWindow.ThemeSheet`）。**不要把主題色面板改回 `Popup`**。
   目前仍使用 `Popup` 的只有：便利貼**文字顏色**與**螢光標記**（`PalettePopup.Show`，從浮動格式列開啟）、表格插入面板、分頁拖曳的 ghost。這幾處若也出現「點了打不開」，優先懷疑資源耗盡（見健康記錄），而不是 Popup 本身。
4. **`RichTextBox` 的 text container 例外**：在 `TextChanged` 當下讀取文件（列舉圖片、算字數）會丟「當文字容器正在變更時，無法呼叫方法」。現有寫法是延後到 `Dispatcher.BeginInvoke(..., DispatcherPriority.Background)`，**新增文件操作時要沿用它**。
5. **圖片序列化**：任何要存進 `XamlPackage` 的圖片都必須是公開型別；剪貼簿來的 `BitmapFrameDecode` 會讓存檔丟例外。現在的解法是「圖片一律不進 XamlPackage，只存 `NoteObjects.Data`（PNG）」。**不要**再把剪貼簿圖片塞回 `FlowDocument`。
6. **浮動層與文字是兩套座標**：`ObjectLayer` 用 `TranslateTransform`（`ObjectOffset`）跟隨 `Editor` 的捲動；物件座標是「文件座標」。新增物件或換算滑鼠位置時務必加／減 `Editor.HorizontalOffset`、`VerticalOffset`。
7. **不換行是刻意的**：`Editor.Document.PageWidth = 2600`。載入 `XamlPackage` 會把 `PageWidth` 重置，所以 `LoadDocument()` 是在 `RichTextHelper.LoadXamlPackage` 之後才設定 `PageWidth`；若日後改動載入流程，記得保持這個順序。
8. **舊表格與新表格並存**：舊的是 `FlowDocument.Table`（在內文裡），新的是 `NoteObject`（浮動）。`NoteWindow.BuildEditorMenu()` 裡的表格子選單只作用在舊表格上；新表格的右鍵選單在 `NoteTableObject.OnRightDown()`。
9. **卡片縮圖消失**：圖片變成浮動物件後，`Note.ThumbnailBytes` 幾乎永遠是 null（`Persist()` 只從文件內的圖片產生縮圖）。若要做「卡片顯示圖片縮圖」，要改成從 `NoteObjects` 取第一張圖片。
10. **`markdown.shortcuts` 設定還在 DB**，但程式已不使用。無害，可忽略或之後清掉。
11. **`ImageResizeAdorner` 是殘留程式**：`NoteWindow` 仍保留 `_imageAdorner`、`TryBeginImageResize()`、`Window_PreviewMouseMove` 等「內嵌圖片縮放」程式碼，用於舊筆記中尚未轉換的圖片。若確定所有舊圖片都轉換完，可整段刪除。
12. **`EnsureCanvasExtent` 與 `UpdateCanvasExtent` 都有 12px 死區**，是為了避免「捲軸出現 → viewport 變小 → 畫布變小 → 捲軸消失」的無限迴圈。改動時不要移除死區。
13. **便利貼透明度滑桿沒有設 `Minimum`**：拖到最左時 `Opacity` 會被夾回 0.3，但滑桿本身的顯示位置會在 0。功能正確、外觀不一致；要修的話在 `Views/NoteWindow.xaml` 的 `OpacityBar` 加 `Minimum="0.3"`（控制台已經有設）。
14. **單一實例**：`Services/SingleInstance.cs` 用具名 mutex。測試時不要同時開 debug 與 release 兩份，會互相搶前景／DB 目錄不同但視窗標題相同，容易誤判。

---

## 關鍵注意事項

- **不要直接跑 `build.ps1` 蓋掉 `dist\publish`**：那裡放著使用者的真實 DB。先備份 `dist\publish\上班用小工具.db`。備份命名慣例：`dist\上班用小工具.backup-YYYYMMDD.db`（先前的備份檔可能已被使用者清掉，請自行確認存在）。
- **所有筆刷都要用 `{DynamicResource ...}`**：`Themes/Theme.xaml` 內若改回 `{StaticResource ...}`，該控制項就不會跟著主題切換（這是先前「某些地方顏色沒搭配」的根因）。
- **主題是 per-window 覆寫**：`AppTheme.Apply(this, AppTheme.ConsoleTheme(color))` / `AppTheme.NoteTheme(palette)`。若新增視窗（例如對話框），記得它也吃 App 層的預設色，需要時自己覆寫。
- **便利貼的紙色、控制台的 8 個主題色、共用 10 色**是三份不同的清單，分别在 `Helpers/NotePalette.cs`、`Helpers/PalettePopup.cs`（`ConsoleThemes`）、`Helpers/PalettePopup.cs`（`ContentColors`）。使用者已明確移除過某些顏色（便利貼「奶油」、控制台橘與金），**不要自行加回來**。
- **拖曳／縮放期間要呼叫 `BeginInteraction()` / `EndInteraction()`**（`NoteWindow`、`ConsoleWindow` 都有）：暫停陰影重繪與自動存檔，否則大文件會卡。
- **便利貼存檔是 850ms debounce**（`NoteWindow._saveTimer`），關閉視窗只是隱藏並存檔，不會刪除。
- **DB 遷移是向前相容、不可逆**：`EnsureSchema()` 只會加表／加欄／改顏色值。要改資料格式前先備份 DB。
- **建置需求**：Windows + .NET 9 SDK（`dotnet` 在 PATH）。`build.ps1` 會 `dotnet publish` 成單檔，輸出 `dist\publish\上班用小工具.exe`。
- **版本號**在 `src/StickyTools.App/StickyTools.App.csproj`（`Version` / `FileVersion` / `AssemblyVersion`），「關於」視窗會顯示 `v1.2.0`。
- **UI 語言是繁體中文**，用語固定：便利貼、畫布、控制台、主題色、輔色。改字串時保持一致。
- **使用者的工作要求**：遇到棘手、無法實作、或不確定需求時，**先停下來問**，不要自行猜測後硬做（例如表格合併、圖片浮動這兩項都是先問過才動工）。
- **測試桌面程式的方式**：這個專案沒有自動化測試。先前是用 PowerShell ＋ `UIAutomationClient`（找 AutomationId、Invoke/Toggle）＋ `SendKeys` ＋ `CopyFromScreen` 截圖來驗證；那些腳本已刪除，需要時要重寫（放在 `tools/` 下，命名 `_*.ps1` 避免進版控）。
- **截圖驗證小技巧**：`ConsoleWindow` 與 `NoteWindow` 的 `x:Name` 會變成 UIA 的 AutomationId（例如 `AccentButton`、`MaximizeButton`、`Editor`、`TableButton`、`BottomBoldButton`、`OpacitySlider`）。

- **健康記錄（`Services/HealthMonitor.cs`）不可以拿掉**：每分鐘把控制代碼／GDI／USER 物件／記憶體／CPU／開著的便利貼數／畫布卡片數寫到
  `%LOCALAPPDATA%\StickyTools\logs\StickyTools-health.log`（**不放 exe 旁邊**，避免使用者覺得礙眼或誤刪）。
  使用者要回報問題時，從系統匣右鍵→「匯出健康記錄」，會複製一份到桌面（檔名帶時間）再寄出。
  這是排查「開久之後 CPU 變高／輸入法壞掉／調色面板打不開／畫布便利貼消失」的唯一證據來源，新版本請保留。

- **發版流程（GitHub Actions 自動化）**：改好程式 → 改 `StickyTools.App.csproj` 的 `Version/FileVersion/AssemblyVersion` →
  在 `docs/releases/v<版本>.md` 寫更新說明（可省略，省略時用 GitHub 自動產生的）→
  `git tag v<版本> && git push origin v<版本>`。
  推送標籤後 `.github/workflows/build-release.yml` 會在 windows-latest 建置單檔 exe 並自動附到 release。
  **推 main 只驗證建置、不會發版**；只有推 `v*` 標籤才會建立 release。
  發布後務必確認 release 上真的有 `StickyTools-<版本>.exe`（沒有 exe 的話，使用者端的更新檢查會查不到）。

### 影片素材（不在專案資料夾內）

- `D:\Users\Downloads\VS-Code\WorkApp\便利貼表格.mp4`（18.6 秒、1280×720，手機翻拍螢幕）
  內容：另一套文字編輯器的表格操作示範，重點是 **11–16 秒的「插入表格」對話框：欄數／列數輸入框 ＋ 插入／取消**。
  **關聯功能**：`Helpers/TablePickerPopup.cs` 的數字插入就是照這個做的（已實作）；影片中表格的合併／欄寬拖曳對應 `Controls/NoteTableObject.cs`（已實作，但沒有逐一比對影片細節）。
- `D:\Users\Downloads\VS-Code\WorkApp\便利貼更多選項.mp4`（11.4 秒）
  內容：舊版便利貼視窗（黃色便利貼、`＋ ⋯ ×` 標題列、`寫個便簽…` 佔位文字）的 `⋯` 更多選項操作。
  **關聯功能**：`NoteWindow.MoreButton_Click()` 的選單順序與項目（主題色／畫布總覽／複製便利貼／刪除便利貼）就是照它調整的（已實作）。影片是舊版介面，**不要拿它當新版 UI 的視覺基準**。

---

## 檔案速查表

| 用途 | 位置 |
|---|---|
| 專案根目錄 | `D:\Users\Downloads\VS-Code\WorkApp\上班用小工具` |
| 建置（會清空 `dist\publish`，先備份 DB） | `powershell -ExecutionPolicy Bypass -File .\build.ps1`（在專案根目錄） |
| 產出 exe | `dist\publish\上班用小工具.exe`（約 68 MB，單檔） |
| 使用者資料庫 | `dist\publish\上班用小工具.db`（exe 旁；不可寫時在 `%LOCALAPPDATA%\StickyTools\上班用小工具.db`） |
| 錯誤紀錄 | `%TEMP%\StickyTools-error.log` |
| 版本號 | `src\StickyTools.App\StickyTools.App.csproj` |
| 入口 | `src\StickyTools.App\App.xaml.cs`（`OnStartup`） |
| 控制台 | `src\StickyTools.App\Views\ConsoleWindow.xaml.cs` |
| 便利貼 | `src\StickyTools.App\Views\NoteWindow.xaml.cs` |
| 浮動表格 | `src\StickyTools.App\Controls\NoteTableObject.cs` |
| 浮動圖片 | `src\StickyTools.App\Controls\NoteImageObject.xaml.cs` |
| 主題色計算 | `src\StickyTools.App\Helpers\AppTheme.cs` |
| 全域樣式 | `src\StickyTools.App\Themes\Theme.xaml` |
| DB schema／CRUD | `src\StickyTools.App\Data\NoteDatabase.cs` |
| 設定鍵 | `src\StickyTools.App\Data\AppSettingsService.cs` |
| 版本檢查／下載／換檔 | `src\StickyTools.App\Services\UpdateService.cs`、`App.xaml.cs`（`ApplyUpdate`） |
| 健康記錄 | `src\StickyTools.App\Services\HealthMonitor.cs`（log 在 `%LOCALAPPDATA%\StickyTools\logs`） |
| 發版自動化 | `.github/workflows/build-release.yml`（推 `v*` 標籤就建置＋發佈） |
| 說明文件 | `README.md`（對外說明）、`docs\console.png`、`docs\note.png`（目前版本截圖） |
| 參考影片 | `D:\Users\Downloads\VS-Code\WorkApp\便利貼表格.mp4`、`便利貼更多選項.mp4` |

### 常用指令

| 動作 | 指令 |
|---|---|
| 建置單檔 exe | `.\build.ps1` |
| 只編譯（快速檢查錯誤） | `dotnet build src\StickyTools.App\StickyTools.App.csproj -c Debug` |
| 跑 debug 版 | `src\StickyTools.App\bin\Debug\net9.0-windows\上班用小工具.exe` |
| 跑發佈版 | `dist\publish\上班用小工具.exe` |
| 看 DB 內容 | 用任何 SQLite 工具開 `上班用小工具.db`（表：`Notes`、`Tabs`、`NoteObjects`、`CanvasImages`、`InkSteps`、`Settings`） |
