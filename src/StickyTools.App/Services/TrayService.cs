using System;
using System.Drawing;
using System.Windows.Forms;

namespace StickyTools.App.Services;

public sealed class TrayService : IDisposable
{
    private readonly NotifyIcon _notifyIcon;
    private readonly ContextMenuStrip _menu;

    public event EventHandler? ShowConsoleRequested;
    public event EventHandler? NewNoteRequested;
    public event EventHandler? AboutRequested;
    public event EventHandler? ExitRequested;

    public TrayService()
    {
        var icon = Icon.ExtractAssociatedIcon(Environment.ProcessPath ?? string.Empty) ?? SystemIcons.Application;
        _notifyIcon = new NotifyIcon
        {
            Icon = icon,
            Text = "上班用小工具",
            Visible = true
        };

        _menu = new ContextMenuStrip();
        var showItem = new ToolStripMenuItem("顯示控制台");
        showItem.Click += (_, _) => ShowConsoleRequested?.Invoke(this, EventArgs.Empty);
        var newItem = new ToolStripMenuItem("新增便利貼");
        newItem.Click += (_, _) => NewNoteRequested?.Invoke(this, EventArgs.Empty);
        var startupItem = new ToolStripMenuItem("開機啟動")
        {
            CheckOnClick = true,
            Checked = StartupService.IsEnabled(),
        };
        startupItem.Click += (_, _) =>
        {
            var wanted = startupItem.Checked;
            if (StartupService.TrySetEnabled(wanted, out var error)) return;
            startupItem.Checked = !wanted;
            System.Windows.Forms.MessageBox.Show("無法變更開機啟動設定：\n\n" + (error ?? "未知錯誤"),
                "上班用小工具", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        };
        _menu.Opening += (_, _) => startupItem.Checked = StartupService.IsEnabled();
        var healthItem = new ToolStripMenuItem("匯出健康記錄");
        healthItem.Click += (_, _) => ExportHealthLog();
        var aboutItem = new ToolStripMenuItem("關於 上班用小工具");
        aboutItem.Click += (_, _) => AboutRequested?.Invoke(this, EventArgs.Empty);
        var exitItem = new ToolStripMenuItem("結束");
        exitItem.Click += (_, _) => ExitRequested?.Invoke(this, EventArgs.Empty);
        _menu.Items.Add(showItem);
        _menu.Items.Add(newItem);
        _menu.Items.Add(startupItem);
        _menu.Items.Add(healthItem);
        _menu.Items.Add(new ToolStripSeparator());
        _menu.Items.Add(aboutItem);
        _menu.Items.Add(new ToolStripSeparator());
        _menu.Items.Add(exitItem);
        _notifyIcon.ContextMenuStrip = _menu;
        _notifyIcon.DoubleClick += (_, _) => ShowConsoleRequested?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// 把健康記錄匯出到桌面並選取它。記錄本身放在使用者設定資料夾（不放在 exe 旁邊），
    /// 使用者不會在程式資料夾看到它，需要時再匯出即可。
    /// </summary>
    private void ExportHealthLog()
    {
        try
        {
            var path = HealthMonitor.Export();
            System.Diagnostics.Process.Start("explorer.exe", $"/select,\"{path}\"");
            _notifyIcon.ShowBalloonTip(3500, "已匯出健康記錄",
                "檔案放在桌面上，可以直接傳給開發者。", ToolTipIcon.Info);
        }
        catch (Exception ex)
        {
            System.Windows.Forms.MessageBox.Show("匯出健康記錄失敗：\n\n" + ex.Message, "上班用小工具",
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    /// <summary>有新版本時用氣球提示；實際更新仍然要使用者自己到「關於」頁按。</summary>
    public void NotifyUpdate(string versionText)
    {
        try
        {
            _notifyIcon.ShowBalloonTip(5000, "上班用小工具 有新版本",
                $"{versionText} 已推出。按兩下圖示，或在控制台右鍵→「關於」查看。",
                ToolTipIcon.Info);
        }
        catch
        {
            // 系統匣提示失敗不影響程式。
        }
    }

    public void ShowHint()
    {
        try
        {
            _notifyIcon.ShowBalloonTip(3500, "上班用小工具",
                "控制台已隱藏到系統匣，便利貼仍會保留。按兩下圖示即可叫回。",
                ToolTipIcon.Info);
        }
        catch
        {
            // Balloon tips are best-effort on Windows 11.
        }
    }

    public void Dispose()
    {
        _notifyIcon.Visible = false;
        _notifyIcon.Dispose();
        _menu.Dispose();
    }
}
