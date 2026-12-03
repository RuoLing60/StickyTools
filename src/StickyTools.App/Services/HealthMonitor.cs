using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Threading;

namespace StickyTools.App.Services;

/// <summary>
/// 只寫一個文字檔的輕量健康記錄。
///
/// 為什麼要有這個東西：使用者回報「開一整天之後，CPU 會漲到 20% 幾、輸入法壞掉、
/// 調色面板點不開、畫布上的便利貼會消失，重開就全部正常」。四個症狀同時出現，
/// 最可能的共同原因是 Windows 給這個行程的資源被用光（控制代碼／GDI／USER 物件），
/// 而不是四個獨立的 bug。沒有數字就只能猜，所以這裡每分鐘記一行，
/// 出事之後回頭看哪個數字開始往上爬，就知道要修哪裡。
///
/// 這個服務不改變任何操作行為，也不連網；只做兩件事：
/// 1. 每 60 秒寫一行統計到 exe 旁邊的「上班用小工具-健康記錄.log」。
/// 2. 讓重要事件（啟動、開關便利貼、未處理例外）也插一行，方便對時間。
/// </summary>
public static class HealthMonitor
{
    private const string FileName = "StickyTools-health.log";
    private const long MaxBytes = 2 * 1024 * 1024;

    private static readonly object Gate = new();
    private static DispatcherTimer? _timer;
    private static Process? _process;
    private static DateTime _lastCpuAt = DateTime.UtcNow;
    private static TimeSpan _lastCpu;
    private static string? _path;
    private static int _lastPreviewBuilds;

    // 0 = GDI 物件，1 = USER 物件。兩者都有上限（每個行程約 10,000 個 USER 物件），
    // 用完之後就開不了新視窗——正好對應「調色面板點不開、輸入法組字框跑到左上角、
    // 便利貼畫不出來」。
    [DllImport("user32.dll")]
    private static extern uint GetGuiResources(IntPtr hProcess, uint flags);

    public static string LogPath
    {
        get
        {
            _path ??= DecidePath();
            return _path;
        }
    }

    public static void Start()
    {
        if (_timer is not null) return;

        try
        {
            _process = Process.GetCurrentProcess();
            _lastCpuAt = DateTime.UtcNow;
            _lastCpu = _process.TotalProcessorTime;

            var header = new StringBuilder();
            header.AppendLine("=== 上班用小工具 健康記錄 ===");
            header.AppendLine($"開始時間：{DateTime.Now:yyyy-MM-dd HH:mm:ss}");
            header.AppendLine($"版本：{typeof(HealthMonitor).Assembly.GetName().Version}");
            header.AppendLine($"作業系統：{Environment.OSVersion}");
            header.AppendLine($"CPU 邏輯核心：{Environment.ProcessorCount}");
            header.AppendLine($"行程 ID：{_process.Id}");
            header.AppendLine("欄位：時間 | 控制代碼 | GDI | USER | 執行緒 | 工作集MB | 私用MB | CPU% | 開著的便利貼 | 畫布卡片 | 預覽重建/分 | 備註");
            header.AppendLine("（控制代碼 / USER 物件只會往上累積不會自己下降，破萬就是資源用光了）");
            Append(header.ToString());

            _timer = new DispatcherTimer(DispatcherPriority.Background)
            {
                Interval = TimeSpan.FromMinutes(1)
            };
            _timer.Tick += (_, _) => Sample("每分鐘");
            _timer.Start();
            Sample("啟動");
        }
        catch (Exception ex)
        {
            // 健康記錄永遠不該讓程式開不起來，但失敗原因要留下來才查得到。
            try
            {
                File.AppendAllText(Path.Combine(Path.GetTempPath(), "StickyTools-error.log"),
                    $"[{DateTime.Now:O}] HealthMonitor 啟動失敗：{ex}\n\n", new UTF8Encoding(false));
            }
            catch
            {
                // 連錯誤都寫不進去就算了。
            }
        }
    }

    public static void Stop()
    {
        try
        {
            _timer?.Stop();
            _timer = null;
        }
        catch
        {
            // 關閉時忽略。
        }
    }

    /// <summary>在時間軸上插一行事件，方便對照「幾點做了什麼之後開始壞」。</summary>
    public static void LogEvent(string message)
    {
        try
        {
            Append($"{DateTime.Now:yyyy-MM-dd HH:mm:ss} | 事件 | {message}{Environment.NewLine}");
        }
        catch
        {
            // 記錄失敗不影響程式。
        }
    }

    /// <summary>回傳目前這一刻的可讀統計，給「關於」或錯誤訊息使用。</summary>
    public static string Describe()
    {
        try
        {
            var snapshot = Read();
            return $"控制代碼 {snapshot.Handles}、GDI {snapshot.Gdi}、USER {snapshot.User}、"
                 + $"執行緒 {snapshot.Threads}、記憶體 {snapshot.WorkingSetMb:0} MB";
        }
        catch (Exception ex)
        {
            return "（無法讀取效能資訊：" + ex.Message + "）";
        }
    }

    private static void Sample(string reason)
    {
        try
        {
            var s = Read();
            var builds = Controls.CanvasNoteItem.PreviewBuilds;
            var rebuilds = builds - _lastPreviewBuilds;
            _lastPreviewBuilds = builds;

            var line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} | {s.Handles} | {s.Gdi} | {s.User} | {s.Threads} | "
                     + $"{s.WorkingSetMb:0.0} | {s.PrivateMb:0.0} | {s.CpuPercent:0.0} | {s.OpenNotes} | {s.CanvasCards} | {rebuilds} | {Diagnostics.Snapshot()} | {reason}"
                     + Environment.NewLine;
            Append(line);
            Diagnostics.Reset();
        }
        catch (Exception ex)
        {
            try { Append($"{DateTime.Now:yyyy-MM-dd HH:mm:ss} | 取樣失敗：{ex.Message}{Environment.NewLine}"); }
            catch { /* 忽略 */ }
        }
    }

    private readonly struct Snapshot
    {
        public Snapshot(int handles, uint gdi, uint user, int threads, double workingSetMb,
            double privateMb, double cpuPercent, int openNotes, int canvasCards)
        {
            CanvasCards = canvasCards;
            Handles = handles;
            Gdi = gdi;
            User = user;
            Threads = threads;
            WorkingSetMb = workingSetMb;
            PrivateMb = privateMb;
            CpuPercent = cpuPercent;
            OpenNotes = openNotes;
        }

        public int Handles { get; }
        public uint Gdi { get; }
        public uint User { get; }
        public int Threads { get; }
        public double WorkingSetMb { get; }
        public double PrivateMb { get; }
        public double CpuPercent { get; }
        public int OpenNotes { get; }
        public int CanvasCards { get; }
    }

    private static Snapshot Read()
    {
        _process ??= Process.GetCurrentProcess();
        _process.Refresh();

        var now = DateTime.UtcNow;
        var cpuNow = _process.TotalProcessorTime;
        var elapsedMs = Math.Max(1, (now - _lastCpuAt).TotalMilliseconds);
        var cpuPercent = (cpuNow - _lastCpu).TotalMilliseconds / elapsedMs / Environment.ProcessorCount * 100;
        if (cpuPercent < 0 || cpuPercent > 100) cpuPercent = Math.Clamp(cpuPercent, 0, 100);
        _lastCpuAt = now;
        _lastCpu = cpuNow;

        uint gdi = 0, user = 0;
        try
        {
            gdi = GetGuiResources(_process.Handle, 0);
            user = GetGuiResources(_process.Handle, 1);
        }
        catch
        {
            // 某些受控環境拿不到，留 0。
        }

        var openNotes = 0;
        try
        {
            openNotes = App.Instance?.Manager?.Notes.Count(note => note.IsOpen) ?? 0;
        }
        catch
        {
            // 啟動初期 Manager 可能還沒建好。
        }

        // 畫布上真正存在的卡片數。使用者回報「便利貼會從畫布消失」，
        // 這個數字掉下去的那一刻就是問題發生的時間點。
        var canvasCards = 0;
        try
        {
            canvasCards = App.Instance?.Console?.CanvasItemCount ?? 0;
        }
        catch
        {
            // 控制台還沒建好。
        }

        return new Snapshot(
            _process.HandleCount,
            gdi,
            user,
            _process.Threads.Count,
            _process.WorkingSet64 / 1024.0 / 1024.0,
            _process.PrivateMemorySize64 / 1024.0 / 1024.0,
            cpuPercent,
            openNotes,
            canvasCards);
    }

    private static void Append(string text)
    {
        var path = LogPath;
        lock (Gate)
        {
            var dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

            try
            {
                var info = new FileInfo(path);
                if (info.Exists && info.Length > MaxBytes)
                    File.Move(path, path + ".old", true);
            }
            catch
            {
                // 輪替失敗就繼續往同一個檔寫。
            }

            File.AppendAllText(path, text, new UTF8Encoding(false));
        }
    }

    /// <summary>
    /// 健康記錄放在使用者設定資料夾（%LOCALAPPDATA%\StickyTools\logs），
    /// **不放在 exe 旁邊**，避免使用者覺得礙眼或不小心刪掉。
    /// 要給開發者看時，從系統匣「匯出健康記錄」匯出到桌面。
    /// </summary>
    private static string DecidePath()
    {
        try
        {
            var root = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (!string.IsNullOrEmpty(root))
            {
                var dir = Path.Combine(root, "StickyTools", "logs");
                Directory.CreateDirectory(dir);
                return Path.Combine(dir, FileName);
            }
        }
        catch
        {
            // 落到 %TEMP%。
        }

        return Path.Combine(Path.GetTempPath(), FileName);
    }

    /// <summary>
    /// 把目前的記錄複製一份到桌面（檔名帶時間），並回傳路徑。
    /// 使用者只要把這個檔傳給開發者就好，不用去翻隱藏的資料夾。
    /// </summary>
    public static string Export()
    {
        var source = LogPath;

        // 先補一筆「現在」的數據，匯出的檔案才會是最新的狀態。
        try { Sample("匯出"); } catch { /* 取樣失敗就照現有內容匯出 */ }

        var folder = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        if (string.IsNullOrEmpty(folder) || !Directory.Exists(folder))
            folder = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

        var target = Path.Combine(folder, $"上班用小工具-健康記錄-{DateTime.Now:yyyyMMdd-HHmm}.log");
        File.Copy(source, target, true);
        return target;
    }
}
