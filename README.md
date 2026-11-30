<div align="center">

# 上班用小工具

**可攜式桌面便利貼：一個 exe、一個資料庫，放在 USB 就能在別台 Windows 直接開工。**

[![最新版本](https://img.shields.io/github/v/release/RuoLing60/StickyTools?label=version&color=e8845a)](https://github.com/RuoLing60/StickyTools/releases/latest)
[![平台](https://img.shields.io/badge/platform-Windows%2010%20%2F%2011%20x64-0078D6)](#系統需求)
[![.NET](https://img.shields.io/badge/.NET-9.0-512BD4)](#從原始碼建置)
[![授權](https://img.shields.io/badge/license-個人專案-lightgrey)](#授權)

[**下載最新版**](https://github.com/RuoLing60/StickyTools/releases/latest) · [功能](#功能) · [快速開始](#快速開始) · [常見問題](#常見問題)

</div>

![控制台畫面](docs/console.png)

---

## 這是什麼

上班時腦袋裡總有幾件事不能忘：待辦、電話、單號、開會時間。

**上班用小工具**把它們變成桌面上一張張可以隨手寫、隨手丟的便利貼，外加一個可以自由擺放的畫布，把今天要盯的事情全部攤在同一頁。

- 🗂 **自由畫布**：便利貼、圖片可以放在任何位置，拖曳、縮放、分頁管理
- 🗒 **獨立便利貼視窗**：可上色、可置頂、可調透明度，關掉不會消失
- ✍️ **畫筆與螢光筆**：直接在畫布上圈重點，支援復原／重做
- 💾 **本機儲存**：所有資料放在一個 `上班用小工具.db`，不連網、不寫登錄檔
- 🔄 **內建更新**：有新版本時在「關於」頁按一下就能更新

---

## 畫面

| 便利貼 | 控制台 |
|---|---|
| ![便利貼](docs/note.png) | ![控制台](docs/console.png) |

---

## 功能

### 控制台：自由畫布

- 便利貼與圖片可自由拖曳、八向縮放；支援框選、多選、複製貼上
- Excel 式分頁：新增／改名／拖曳排序／右鍵刪除，每個畫布各自保存內容
- 畫筆、螢光筆、線條、方框、圓框、橡皮擦，10 種顏色、3 種粗細，支援復原／重做
- 控制台主題色（8 種預設＋自訂色碼），整個介面一起換色
- 關閉只是隱藏到系統匣，便利貼仍然保留

### 便利貼

- 可編輯標題、置頂、透明度、10 種紙色（含曜石黑與漸層紙）
- 富文字：粗體、斜體、底線、刪除線、字級、文字顏色、螢光標記、行距
- 表格是獨立浮動物件：合併／分割儲存格、拖曳欄寬列高、整張表搬移
- 圖片可貼上、拖入或插入，貼上後可自由移動與縮放
- 民國／西元一鍵轉換
- 自動儲存（停止輸入約 1 秒後寫入資料庫）

### 更新

- 「關於」頁可手動檢查更新；有新版本才顯示下載按鈕
- 下載後自動替換並重新開啟，資料庫完全不受影響
- **不會自動更新**，一定是你按下按鈕才會動作

---

## 快速開始

1. 到 [Releases](https://github.com/RuoLing60/StickyTools/releases/latest) 下載 `StickyTools-x.y.z.exe`
2. 放到任何資料夾（桌面、USB 都可以），雙擊執行
3. 第一次啟動會在 exe 旁邊建立 `上班用小工具.db`
4. 在控制台空白處按右鍵 →「新增便利貼」，或按 `Ctrl+N`

> **第一次執行可能被 SmartScreen 攔下**：這是未簽章的個人專案，請點「更多資訊」→「仍要執行」。
>
> **資料夾不可寫入時**（例如防寫的 USB），資料庫會改存到 `%LOCALAPPDATA%\StickyTools\`。想要完整可攜，請把 exe 放在可寫入的資料夾。

---

## 系統需求

| 項目 | 需求 |
|---|---|
| 作業系統 | Windows 10 / 11（x64） |
| 執行環境 | 不需要安裝 .NET（單檔自帶） |
| 螢幕 | 1024×768 以上（支援多螢幕與高 DPI） |
| 網路 | 只有「檢查更新」會連網，其餘功能完全離線 |

---

## 資料與備份

| 項目 | 說明 |
|---|---|
| 資料檔 | `上班用小工具.db`（SQLite） |
| 位置 | 預設在 exe 同一個資料夾 |
| 備份 | 關閉程式後，複製這個 `.db` 就是完整備份 |
| 還原 | 把備份放回 exe 旁邊，重新啟動 |
| 隱私 | 不連網、不上傳、不寫登錄檔（開機啟動除外，需自行勾選） |

---

## 更新紀錄

每個版本的修改內容都在 [Releases](https://github.com/RuoLing60/StickyTools/releases) 頁面。

程式本身也會在「關於」頁顯示新版本的更新說明。

---

## 從原始碼建置

需求：Windows 10/11 x64、[.NET 9 SDK](https://dotnet.microsoft.com/download/dotnet/9.0)

```powershell
git clone https://github.com/RuoLing60/StickyTools.git
cd StickyTools
dotnet publish .\src\StickyTools.App\StickyTools.App.csproj `
  -c Release -r win-x64 --self-contained true `
  -p:PublishSingleFile=true `
  -p:IncludeNativeLibrariesForSelfExtract=true `
  -p:EnableCompressionInSingleFile=true `
  -o dist\publish
```

或直接執行專案根目錄的 `build.ps1`（會先自動備份 `dist\publish` 裡的資料庫再建置）。

專案結構與開發注意事項見 [docs/HANDOFF.md](docs/HANDOFF.md)。

---

## 常見問題

<details>
<summary><b>Windows 說「已保護您的電腦」，開不起來？</b></summary>

這是未簽章的執行檔。點「更多資訊」→「仍要執行」即可。若公司電腦有防毒白名單，需要請 IT 放行。
</details>

<details>
<summary><b>資料會不會不見？</b></summary>

資料都存在 exe 旁邊的 `上班用小工具.db`。只要不刪這個檔案，換電腦、換 exe 都不會影響內容。建議偶爾複製一份備份。
</details>

<details>
<summary><b>可以放在 USB 帶著走嗎？</b></summary>

可以。把 `exe` 和 `.db` 一起複製到 USB，插到別台 Windows 就能直接開。若該 USB 防寫，資料庫會改存到本機的 `%LOCALAPPDATA%\StickyTools\`。
</details>

<details>
<summary><b>更新會不會動到我的便利貼？</b></summary>

不會。更新只替換 `exe`，資料庫完全不碰。
</details>

<details>
<summary><b>一次可以開幾張便利貼？</b></summary>

沒有硬性上限。實務上開著 10～15 張仍然順暢；若覺得變慢，關掉不需要的便利貼或重新啟動程式即可。
</details>

---

## 授權

個人專案，未採用開源授權，保留所有權利。

可以自由下載、使用與備份；請勿宣稱為自己的作品或轉作商業販售。

---

<div align="center">

作者 若凌 RuoLing_

</div>
