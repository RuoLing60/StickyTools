[CmdletBinding()]
param(
    [string]$Configuration = "Release",
    [string]$Runtime = "win-x64"
)

$ErrorActionPreference = "Stop"

$root = $PSScriptRoot
$project = Join-Path $root "src\StickyTools.App\StickyTools.App.csproj"
$output = Join-Path $root "dist\publish"

if (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) {
    throw "找不到 dotnet。請先安裝 .NET 9 SDK：https://dotnet.microsoft.com/download/dotnet/9.0"
}

if (-not (Test-Path -LiteralPath $project)) {
    throw "找不到專案檔：$project"
}

# 使用者的真實資料庫就住在輸出資料夾裡（上班用小工具.db）。
# 下面會整個刪掉 $output，所以一定要先備份；備份失敗就中止，不要冒險。
$dbPath = Join-Path $output "上班用小工具.db"
if (Test-Path -LiteralPath $dbPath) {
    $backupDir = Join-Path $root "dist\backup"
    New-Item -ItemType Directory -Path $backupDir -Force | Out-Null
    $stamp = Get-Date -Format "yyyyMMdd-HHmmss"
    $backupPath = Join-Path $backupDir "上班用小工具-$stamp.db"
    Copy-Item -LiteralPath $dbPath -Destination $backupPath -Force
    if (-not (Test-Path -LiteralPath $backupPath)) {
        throw "資料庫備份失敗，已中止建置（原檔：$dbPath）"
    }
    $srcSize = (Get-Item -LiteralPath $dbPath).Length
    $bakSize = (Get-Item -LiteralPath $backupPath).Length
    if ($srcSize -ne $bakSize) {
        throw "資料庫備份大小不符（$srcSize -> $bakSize），已中止建置"
    }
    Write-Host "已備份資料庫：$backupPath ($([math]::Round($bakSize / 1MB, 1)) MB)" -ForegroundColor Yellow
}

if (Test-Path -LiteralPath $output) {
    Remove-Item -LiteralPath $output -Recurse -Force
}
New-Item -ItemType Directory -Path $output -Force | Out-Null

Write-Host "正在建置可攜式單一檔案..." -ForegroundColor Cyan
dotnet publish $project `
    -c $Configuration `
    -r $Runtime `
    --self-contained true `
    -p:PublishSingleFile=true `
    -p:IncludeNativeLibrariesForSelfExtract=true `
    -p:EnableCompressionInSingleFile=true `
    -p:PublishTrimmed=false `
    -p:DebugType=None `
    -p:DebugSymbols=false `
    -o $output `
    --nologo

if ($LASTEXITCODE -ne 0) {
    throw "建置失敗，退出碼：$LASTEXITCODE"
}

$exe = Join-Path $output "上班用小工具.exe"
if (-not (Test-Path -LiteralPath $exe)) {
    throw "建置完成但找不到輸出：$exe"
}

$sizeMb = [math]::Round((Get-Item -LiteralPath $exe).Length / 1MB, 1)
Write-Host ""
Write-Host "完成：$exe ($sizeMb MB)" -ForegroundColor Green
Write-Host "把這個 exe 複製到任何 Windows 10/11 x64 電腦即可使用。"
