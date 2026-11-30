using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using StickyTools.App.Models;

namespace StickyTools.App.Views;

public partial class TrashWindow : Window
{
    private readonly ConsoleWindow _owner;

    public TrashWindow(ConsoleWindow owner)
    {
        InitializeComponent();
        _owner = owner;
        Reload();
    }

    private void Reload()
    {
        var rows = _owner.LoadTrashRecords()
            .Select(record => new TrashRow(record))
            .ToList();
        ItemsList.ItemsSource = rows;
        CountText.Text = $"{rows.Count} 個項目";
        EmptyText.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        ItemsList.Visibility = rows.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        RestoreButton.IsEnabled = rows.Count > 0;
        DeleteButton.IsEnabled = rows.Count > 0;
        EmptyButton.IsEnabled = rows.Count > 0;
        if (rows.Count > 0) ItemsList.SelectedIndex = 0;
    }

    private TrashRow? SelectedRow => ItemsList.SelectedItem as TrashRow;

    private void RestoreButton_Click(object sender, RoutedEventArgs e) => RestoreSelected();

    private void RestoreSelected()
    {
        var row = SelectedRow;
        if (row is null) return;
        if (!_owner.RestoreTrashEntry(row.Record.Id))
        {
            MessageBox.Show(this, "項目還原失敗，可能原分頁或資料已不存在。", "資源回收筒",
                MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        Reload();
    }

    private void DeleteButton_Click(object sender, RoutedEventArgs e)
    {
        var row = SelectedRow;
        if (row is null) return;
        if (MessageBox.Show(this, $"確定要永久刪除「{row.Name}」嗎？此動作無法復原。", "資源回收筒",
                MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes)
            return;
        _owner.DeleteTrashEntry(row.Record.Id);
        Reload();
    }

    private void EmptyButton_Click(object sender, RoutedEventArgs e)
    {
        if (MessageBox.Show(this, "確定要清空整個資源回收筒嗎？此動作無法復原。", "資源回收筒",
                MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes)
            return;
        _owner.EmptyTrash();
        Reload();
    }

    private void ItemsList_MouseDoubleClick(object sender, System.Windows.Input.MouseButtonEventArgs e) =>
        RestoreSelected();

    private void Window_PreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == System.Windows.Input.Key.Escape)
        {
            Close();
            e.Handled = true;
        }
        else if (e.Key == System.Windows.Input.Key.Delete)
        {
            DeleteButton_Click(sender, new RoutedEventArgs());
            e.Handled = true;
        }
    }

    private void CloseButton_Click(object sender, RoutedEventArgs e) => Close();

    private sealed class TrashRow
    {
        public TrashRow(TrashRecord record)
        {
            Record = record;
            KindLabel = record.Kind switch
            {
                TrashKinds.Tab => "分頁",
                TrashKinds.Note => "便利貼",
                TrashKinds.Image => "圖片",
                _ => "項目"
            };
            Name = string.IsNullOrWhiteSpace(record.Name) ? "未命名" : record.Name;
            DeletedText = record.DeletedAt.ToLocalTime().ToString("yyyy/MM/dd HH:mm");
        }

        public TrashRecord Record { get; }
        public string KindLabel { get; }
        public string Name { get; }
        public string DeletedText { get; }
    }
}
