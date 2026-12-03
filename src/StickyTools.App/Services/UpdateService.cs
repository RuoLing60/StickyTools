using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace StickyTools.App.Services;

/// <summary>GitHub Releases 上的某個版本。</summary>
public sealed record UpdateInfo(Version Version, string Tag, string DownloadUrl, long Size, string Notes)
{
    public string VersionText => "v" + Version.ToString(3);

    /// <summary>
    /// 更新說明在「關於」頁只是一段純文字方塊，不會解析 Markdown。
    /// 所以先把 #、**、` 這些記號拿掉，清單改成「• 」，看起來才不會一團亂。
    /// </summary>
    public string ShortNotes
    {
        get
        {
            if (string.IsNullOrWhiteSpace(Notes)) return string.Empty;

            var builder = new StringBuilder();

            foreach (var rawLine in Notes.Replace("\r", string.Empty).Split('\n'))
            {
                var line = rawLine.Trim();

                if (line.Length == 0)
                {
                    // 最多留一個空行，不要一整串空白。
                    if (builder.Length > 0 && !builder.ToString().EndsWith("\n\n", StringComparison.Ordinal))
                        builder.Append('\n');
                    continue;
                }

                while (line.StartsWith("#", StringComparison.Ordinal))
                    line = line[1..].TrimStart();

                if (line.StartsWith("- ", StringComparison.Ordinal) || line.StartsWith("* ", StringComparison.Ordinal))
                    line = "• " + line[2..];

                line = line.Replace("**", string.Empty)
                           .Replace("__", string.Empty)
                           .Replace("`", string.Empty);

                builder.AppendLine(line);
            }

            var text = builder.ToString().Trim();
            return text.Length <= 600 ? text : text[..600] + "…";
        }
    }
}

/// <summary>
/// 版本檢查與下載。刻意做成「手動」：程式一天只安靜檢查一次，
/// 有新版本時只提示，一定要使用者在「關於」頁按下按鈕才會下載、才會替換。
/// 更新只換 exe，資料庫（上班用小工具.db）完全不動。
/// </summary>
public static class UpdateService
{
    private const string Owner = "RuoLing60";
    private const string Repository = "StickyTools";
    private const string ExeFileName = "上班用小工具.exe";

    private static readonly HttpClient Http = new()
    {
        Timeout = TimeSpan.FromSeconds(25)
    };

    /// <summary>啟動時背景檢查找到的版本，讓「關於」頁一打開就能顯示。</summary>
    public static UpdateInfo? LastKnownAvailable { get; set; }

    public static Version CurrentVersion =>
        typeof(UpdateService).Assembly.GetName().Version ?? new Version(1, 0, 0);

    public static string CurrentVersionText => "v" + CurrentVersion.ToString(3);

    private static string DownloadFolder => Path.Combine(Path.GetTempPath(), "StickyTools-update");

    private static string StampPath => Path.Combine(Path.GetTempPath(), "StickyTools-update.stamp");

    /// <summary>一天只自動檢查一次；用 %TEMP% 的時間戳，重開機後會再檢查。</summary>
    public static bool ShouldAutoCheck()
    {
        try
        {
            if (!File.Exists(StampPath)) return true;
            var text = File.ReadAllText(StampPath);
            return !DateTime.TryParse(text, out var at) || DateTime.Now - at > TimeSpan.FromHours(24);
        }
        catch
        {
            return true;
        }
    }

    public static void MarkAutoCheckDone()
    {
        try
        {
            File.WriteAllText(StampPath, DateTime.Now.ToString("O"));
        }
        catch
        {
            // 時間戳寫不進去只代表下次會再檢查一次，無害。
        }
    }

    /// <summary>回傳比目前版本新的版本；沒有新版或連不上時回傳 null。</summary>
    public static async Task<UpdateInfo?> CheckAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get,
                $"https://api.github.com/repos/{Owner}/{Repository}/releases/latest");
            request.Headers.UserAgent.ParseAdd("StickyTools-Updater");
            request.Headers.Accept.ParseAdd("application/vnd.github+json");

            using var response = await Http.SendAsync(request, cancellationToken);
            if (!response.IsSuccessStatusCode) return null;

            var json = await response.Content.ReadAsStringAsync(cancellationToken);
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;

            var tag = root.TryGetProperty("tag_name", out var tagElement) ? tagElement.GetString() : null;
            if (string.IsNullOrWhiteSpace(tag)) return null;
            if (!Version.TryParse(tag.TrimStart('v', 'V'), out var version)) return null;
            if (version <= CurrentVersion) return null;

            string? url = null;
            long size = 0;
            if (root.TryGetProperty("assets", out var assets))
            {
                foreach (var asset in assets.EnumerateArray())
                {
                    var name = asset.TryGetProperty("name", out var nameElement) ? nameElement.GetString() : null;
                    if (name is null || !name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) continue;

                    url = asset.TryGetProperty("browser_download_url", out var urlElement)
                        ? urlElement.GetString()
                        : null;
                    size = asset.TryGetProperty("size", out var sizeElement) ? sizeElement.GetInt64() : 0;
                    break;
                }
            }

            if (string.IsNullOrWhiteSpace(url)) return null;

            var notes = root.TryGetProperty("body", out var body) ? body.GetString() ?? string.Empty : string.Empty;
            return new UpdateInfo(version, tag!, url!, size, notes);
        }
        catch
        {
            // 沒有網路、被防火牆擋住、GitHub 掛掉都在這裡結束：當成「沒有更新」。
            return null;
        }
    }

    /// <summary>
    /// 清掉上次更新留在 %TEMP% 的暫存 exe。
    /// 換檔成功後檔案偶爾還被系統鎖著刪不掉，所以每次啟動再補清一次，避免累積 70 MB。
    /// </summary>
    public static void CleanupStaged()
    {
        try
        {
            if (!Directory.Exists(DownloadFolder)) return;

            foreach (var file in Directory.GetFiles(DownloadFolder))
            {
                try { File.Delete(file); } catch { /* 還被鎖住就下次再清 */ }
            }
        }
        catch
        {
            // 清暫存失敗不影響任何功能。
        }
    }

    /// <summary>下載新 exe 到暫存資料夾，並用檔案版本確認下載完整。</summary>
    public static async Task<string> DownloadAsync(UpdateInfo info, IProgress<double>? progress = null,
        CancellationToken cancellationToken = default)
    {
        Directory.CreateDirectory(DownloadFolder);
        var target = Path.Combine(DownloadFolder, ExeFileName + ".new");

        using var response = await Http.GetAsync(info.DownloadUrl, HttpCompletionOption.ResponseHeadersRead,
            cancellationToken);
        response.EnsureSuccessStatusCode();

        var total = response.Content.Headers.ContentLength ?? info.Size;

        await using (var input = await response.Content.ReadAsStreamAsync(cancellationToken))
        await using (var output = new FileStream(target, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            var buffer = new byte[81920];
            long read = 0;
            int count;
            while ((count = await input.ReadAsync(buffer, cancellationToken)) > 0)
            {
                await output.WriteAsync(buffer.AsMemory(0, count), cancellationToken);
                read += count;
                if (total > 0) progress?.Report(read * 100.0 / total);
            }
        }

        // 下載完先確認「這真的是那個版本」：版本不符就不要替換，免得好端端的程式被換壞。
        var fileVersion = FileVersionInfo.GetVersionInfo(target).FileVersion;
        if (!Version.TryParse(fileVersion, out var parsed) || parsed < info.Version)
            throw new InvalidOperationException($"下載到的檔案版本不符（{fileVersion ?? "未知"}），已取消更新。");

        progress?.Report(100);
        return target;
    }

    /// <summary>
    /// 用「自己」當更新小幫手：等目前這個行程結束後，把新的 exe 覆蓋上去再重新啟動。
    /// 不寫批次檔，是因為執行檔路徑含中文，批次檔的編碼問題比程式自己處理還麻煩。
    /// </summary>
    public static void LaunchUpdater(string stagedExe)
    {
        var exePath = Environment.ProcessPath
                      ?? throw new InvalidOperationException("找不到目前程式的位置。");

        // 把自己的 PID 傳給小幫手：它只等這一個行程結束，不會跟別的小幫手互等。
        var startInfo = new ProcessStartInfo(exePath,
            $"--apply-update \"{stagedExe}\" {Environment.ProcessId}")
        {
            UseShellExecute = false,
            WorkingDirectory = Path.GetDirectoryName(exePath) ?? Environment.CurrentDirectory
        };

        Process.Start(startInfo);
    }
}
