using System;
using System.Windows;
using System.Windows.Input;
using StickyTools.App.Services;

namespace StickyTools.App.Views;

/// <summary>A small, rounded "About" card. It is modal to the app but not to the OS.</summary>
public partial class AboutWindow : Window
{
    private UpdateInfo? _available;
    private bool _updating;

    public AboutWindow()
    {
        InitializeComponent();
        var version = typeof(AboutWindow).Assembly.GetName().Version;
        if (version is not null)
            VersionText.Text = $"v{version.Major}.{version.Minor}.{version.Build}";

        // 啟動時背景檢查如果已經找到新版，這裡直接顯示，不用再按一次。
        if (UpdateService.LastKnownAvailable is { } known)
            ShowAvailable(known);
    }

    private void Header_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left) return;
        try
        {
            DragMove();
        }
        catch
        {
            // A drag that starts outside the non-client area can throw; ignore it.
        }
    }

    private async void CheckUpdate_Click(object sender, RoutedEventArgs e)
    {
        CheckUpdateButton.IsEnabled = false;
        ApplyUpdateButton.IsEnabled = false;
        UpdateProgress.Visibility = Visibility.Collapsed;
        UpdateStatusText.Text = "正在檢查 GitHub 上的版本…";

        try
        {
            var info = await UpdateService.CheckAsync();
            if (info is null)
            {
                _available = null;
                ApplyUpdateButton.Visibility = Visibility.Collapsed;
                UpdateNotesText.Visibility = Visibility.Collapsed;
                UpdateStatusText.Text = $"已是最新版本（{UpdateService.CurrentVersionText}）。";
                UpdateService.LastKnownAvailable = null;
            }
            else
            {
                ShowAvailable(info);
            }
        }
        catch (Exception ex)
        {
            UpdateStatusText.Text = "檢查失敗：" + ex.Message;
        }
        finally
        {
            CheckUpdateButton.IsEnabled = true;
            ApplyUpdateButton.IsEnabled = true;
        }
    }

    private void ShowAvailable(UpdateInfo info)
    {
        _available = info;
        UpdateService.LastKnownAvailable = info;
        UpdateStatusText.Text = $"有新版本 {info.VersionText}（目前 {UpdateService.CurrentVersionText}）。";
        ApplyUpdateButton.Content = $"下載並更新 {info.VersionText}";
        ApplyUpdateButton.Visibility = Visibility.Visible;
        ApplyUpdateButton.IsEnabled = true;

        if (!string.IsNullOrWhiteSpace(info.ShortNotes))
        {
            UpdateNotesText.Text = info.ShortNotes;
            UpdateNotesText.Visibility = Visibility.Visible;
        }
        else
        {
            UpdateNotesText.Visibility = Visibility.Collapsed;
        }
    }

    private async void ApplyUpdate_Click(object sender, RoutedEventArgs e)
    {
        if (_available is null) return;

        // 一次只允許一個更新流程：連點不會再叫起第二個更新小幫手。
        if (_updating) return;
        _updating = true;

        CheckUpdateButton.IsEnabled = false;
        ApplyUpdateButton.IsEnabled = false;
        UpdateProgress.Visibility = Visibility.Visible;
        UpdateStatusText.Text = "正在下載新版本…";

        var progress = new Progress<double>(value => UpdateProgress.Value = value);

        try
        {
            var staged = await UpdateService.DownloadAsync(_available, progress);
            UpdateStatusText.Text = "下載完成。程式會關閉、替換成新版本，然後自動重新開啟。";

            var answer = MessageBox.Show(
                $"新版本 {_available.VersionText} 已經下載完成。\n\n" +
                "現在關閉程式並更新嗎？\n（便利貼與畫布資料不會受到影響）",
                "上班用小工具", MessageBoxButton.OKCancel, MessageBoxImage.Question);

            if (answer != MessageBoxResult.OK)
            {
                UpdateStatusText.Text = "已取消，下次再更新。";
                UpdateProgress.Visibility = Visibility.Collapsed;
                CheckUpdateButton.IsEnabled = true;
                ApplyUpdateButton.IsEnabled = true;
                return;
            }

            UpdateService.LaunchUpdater(staged);
            Application.Current.Shutdown();
        }
        catch (Exception ex)
        {
            UpdateStatusText.Text = "更新失敗：" + ex.Message;
            UpdateProgress.Visibility = Visibility.Collapsed;
            CheckUpdateButton.IsEnabled = true;
            ApplyUpdateButton.IsEnabled = true;
            _updating = false;
        }
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}
