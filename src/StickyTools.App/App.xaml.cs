using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using StickyTools.App.Data;
using StickyTools.App.Helpers;
using StickyTools.App.Services;
using StickyTools.App.Views;

namespace StickyTools.App;

public partial class App : Application
{
    private SingleInstance? _singleInstance;
    private bool _cleanedUp;

    public static App Instance => (App)Current;

    public NoteDatabase Database { get; private set; } = null!;
    public AppSettingsService Settings { get; private set; } = null!;
    public NoteWindowManager Manager { get; private set; } = null!;
    public TrayService Tray { get; private set; } = null!;
    public ConsoleWindow? Console { get; private set; }

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        DispatcherUnhandledException += OnDispatcherUnhandledException;
        SessionEnding += (_, _) => Cleanup();

        // 更新小幫手模式：被主程式叫起來接手「換檔 + 重開」，做完就自己結束。
        // 一定要放在單一實例檢查之前，否則會被 mutex 擋掉。
        if (e.Args.Length >= 2 && string.Equals(e.Args[0], "--apply-update", StringComparison.Ordinal))
        {
            var parentPid = e.Args.Length >= 3 && int.TryParse(e.Args[2], out var pid) ? pid : 0;
            Shutdown(ApplyUpdate(e.Args[1], parentPid));
            return;
        }

        _singleInstance = new SingleInstance();
        if (!_singleInstance.IsFirstInstance)
        {
            _singleInstance.Dispose();
            Shutdown();
            return;
        }

        try
        {
            Database = new NoteDatabase(PortableStorage.DatabasePath);
            Settings = new AppSettingsService(Database);
            Manager = new NoteWindowManager(Database, Settings);
            Tray = new TrayService();
            Tray.ShowConsoleRequested += (_, _) => ShowConsole();
            Tray.NewNoteRequested += (_, _) => NewNote();
            Tray.AboutRequested += (_, _) => ShowAbout();
            Tray.ExitRequested += (_, _) => ExitApp();

            // 每分鐘把資源用量寫進 exe 旁的「健康記錄.log」。使用者回報「開久了整組壞掉」，
            // 這個檔案是唯一能回頭追時間點與兇手的東西，不做任何操作行為的改變。
            HealthMonitor.Start();

            // 上次更新留下的暫存 exe（換檔後偶爾還被鎖著刪不掉），啟動時補清一次。
            UpdateService.CleanupStaged();
            TryDeleteOldExe();

            Console = new ConsoleWindow(Manager, Settings, Database);
            MainWindow = Console;
            Console.Show();
            _singleInstance.Listen(() => Dispatcher.BeginInvoke(ShowConsole));

            foreach (var note in Manager.Notes.Where(note => note.IsOpen).ToList())
            {
                Manager.Open(note);
            }

            StartUpdateCheck();
        }
        catch (Exception ex)
        {
            MessageBox.Show("無法啟動上班用小工具：\n\n" + ex.Message, "上班用小工具",
                MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown();
        }
    }

    /// <summary>
    /// 一天一次的背景版本檢查。只提示，不下載、不替換；使用者要自己到「關於」頁按更新。
    /// </summary>
    private void StartUpdateCheck()
    {
        if (!UpdateService.ShouldAutoCheck()) return;

        _ = Task.Run(async () =>
        {
            UpdateInfo? info = null;
            try
            {
                info = await UpdateService.CheckAsync();
            }
            catch
            {
                // 檢查失敗就算了，不要打擾使用者。
            }

            UpdateService.MarkAutoCheckDone();
            if (info is null) return;

            _ = Dispatcher.BeginInvoke(new Action(() =>
            {
                UpdateService.LastKnownAvailable = info;
                Tray?.NotifyUpdate(info.VersionText);
            }));
        });
    }

    /// <summary>換檔後舊的 exe 會改名成 .old，下次啟動時刪掉。</summary>
    private static void TryDeleteOldExe()
    {
        try
        {
            var exe = Environment.ProcessPath;
            if (string.IsNullOrEmpty(exe)) return;

            var old = exe + ".old";
            if (File.Exists(old)) File.Delete(old);
        }
        catch
        {
            // 還被鎖著就下次再刪。
        }
    }

    /// <summary>
    /// 等原本的行程結束，把暫存的新 exe 換上去，再重新啟動。
    /// 資料庫不經過這裡，所以便利貼不會受到影響。
    /// </summary>
    private static int ApplyUpdate(string stagedExe, int parentPid)
    {
        var logPath = Path.Combine(Path.GetTempPath(), "StickyTools-update.log");

        void Note(string message)
        {
            try
            {
                File.AppendAllText(logPath,
                    $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {message}{Environment.NewLine}");
            }
            catch
            {
                // 記錄失敗不影響換檔。
            }
        }

        // 同一時間只允許一個更新小幫手。連點「下載並更新」時，後面的直接結束，
        // 才不會留下一堆進程互相等待、還占住 .old 檔案刪不掉。
        try
        {
            _ = new Mutex(true, "StickyTools.Update.Helper.v1", out var ownsHelper);
            if (!ownsHelper)
            {
                Note("已有另一個更新小幫手在處理，這次直接結束");
                return 0;
            }
        }
        catch
        {
            // 拿不到 mutex 就照常往下做（極少數權限問題）。
        }

        try
        {
            Note($"開始換檔：exe={Environment.ProcessPath} staged={stagedExe}");
            var exePath = Environment.ProcessPath;
            if (string.IsNullOrEmpty(exePath) || !File.Exists(stagedExe))
            {
                Note("找不到目前程式或暫存檔，中止");
                return 1;
            }

            // 只等「叫我們起來的那個主程式」，不要用進程名稱比對。
            // 以前用名稱比對，連點更新時會有好幾個小幫手互相等對方，全部卡住。
            if (parentPid > 0)
            {
                try
                {
                    using var parent = Process.GetProcessById(parentPid);
                    parent.WaitForExit(60000);
                }
                catch (ArgumentException)
                {
                    // 主程式已經結束。
                }
                catch
                {
                    Thread.Sleep(1500);
                }
            }
            else
            {
                Thread.Sleep(1500);
            }
            Note($"主程式已結束（pid={parentPid}）");

            // Windows 不允許「覆蓋正在執行的 exe」，但允許把它改名。
            // 所以先把舊的搬成 .old、再把新的搬進來；任何一步失敗就搬回去，
            // 不要讓使用者的程式憑空消失（1.4.3 以前就是卡在覆蓋失敗）。
            var backupPath = exePath + ".old";
            var moved = false;
            for (var i = 0; i < 20 && !moved; i++)
            {
                try
                {
                    if (File.Exists(backupPath)) File.Delete(backupPath);
                    File.Move(exePath, backupPath);
                    moved = true;
                }
                catch (Exception ex)
                {
                    Note("把舊 exe 改名失敗，重試：" + ex.Message);
                    Thread.Sleep(500);
                }
            }

            if (!moved)
            {
                Note("無法移開舊 exe，中止");
                return 1;
            }

            try
            {
                File.Move(stagedExe, exePath);
                Note("新 exe 已就位");
            }
            catch (Exception ex)
            {
                Note("搬入新 exe 失敗，還原：" + ex.Message);
                try { File.Move(backupPath, exePath); } catch { /* 還原失敗就只能留著 .old */ }
                return 1;
            }

            Process.Start(new ProcessStartInfo(exePath)
            {
                UseShellExecute = true,
                WorkingDirectory = Path.GetDirectoryName(exePath) ?? Environment.CurrentDirectory
            });
            Note("已重新啟動");
            return 0;
        }
        catch (Exception ex)
        {
            Note("未預期錯誤：" + ex);

            // 盡可能把程式救回來，不要讓使用者兩手空空。
            try
            {
                var old = (Environment.ProcessPath ?? string.Empty) + ".old";
                if (!File.Exists(Environment.ProcessPath ?? string.Empty) && File.Exists(old))
                    File.Move(old, Environment.ProcessPath!);
                if (File.Exists(Environment.ProcessPath ?? string.Empty))
                    Process.Start(new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = true });
            }
            catch
            {
                // 只能放棄。
            }

            return 1;
        }
    }

    public void ShowConsole()
    {
        if (Console is null)
        {
            if (Manager is null) return;
            Console = new ConsoleWindow(Manager, Settings, Database);
            MainWindow = Console;
        }
        Console.ActivateConsole();
    }

    public void NewNote()
    {
        if (Manager is null) return;
        var anchor = Console is { IsVisible: true }
            ? new Rect(Console.Left, Console.Top, Math.Max(300, Console.ActualWidth), Math.Max(260, Console.ActualHeight))
            : ScreenHelper.PrimaryWorkArea;
        Manager.CreateNote(anchor);
    }

    private AboutWindow? _about;

    public void ShowAbout()
    {
        if (_about is { IsVisible: true })
        {
            _about.Activate();
            return;
        }

        _about = new AboutWindow();
        if (Console is { IsVisible: true } owner) _about.Owner = owner;
        _about.Closed += (_, _) => _about = null;
        _about.Show();
        _about.Activate();
    }

    public void ExitApp()
    {
        Cleanup();
        Shutdown();
    }

    private void Cleanup()
    {
        if (_cleanedUp) return;
        _cleanedUp = true;

        try
        {
            Console?.CloseForShutdown();
            Console = null;
            Manager?.Shutdown();
            Tray?.Dispose();
            Database?.Dispose();
            _singleInstance?.Dispose();
        }
        catch
        {
            // Never block shutdown.
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        Cleanup();
        base.OnExit(e);
    }

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        try
        {
            var log = Path.Combine(Path.GetTempPath(), "StickyTools-error.log");
            File.AppendAllText(log, $"[{DateTime.Now:O}] {e.Exception}\n\n");
            HealthMonitor.LogEvent("未處理例外：" + e.Exception.GetType().Name + " " + e.Exception.Message);
        }
        catch
        {
            // Logging is best-effort.
        }

        MessageBox.Show("發生未預期的錯誤：\n\n" + e.Exception.GetType().Name + "\n" + e.Exception.Message,
            "上班用小工具",
            MessageBoxButton.OK, MessageBoxImage.Warning);
        e.Handled = true;
    }
}
