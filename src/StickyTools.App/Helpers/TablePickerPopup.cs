using System;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace StickyTools.App.Helpers;

/// <summary>
/// Word-style table size picker: hover a 10x8 grid and click, or type the column
/// and row count directly and press 插入.
/// </summary>
public static class TablePickerPopup
{
    private const int MaxRows = 8;
    private const int MaxColumns = 10;

    private static Brush Res(FrameworkElement target, string key, Brush fallback) =>
        target.TryFindResource(key) as Brush ?? fallback;

    public static void Show(FrameworkElement target, Action<int, int> picked)
    {
        var popup = new Popup
        {
            PlacementTarget = target,
            Placement = PlacementMode.Bottom,
            StaysOpen = false,
            AllowsTransparency = true,
            PopupAnimation = PopupAnimation.Fade,
            HorizontalOffset = -150,
            VerticalOffset = 4,
        };

        var root = new StackPanel { Width = 252 };
        var label = new TextBlock
        {
            Text = "插入表格",
            FontWeight = FontWeights.SemiBold,
            FontSize = 13,
            Foreground = Res(target, "InkBrush", Brushes.Black),
            Margin = new Thickness(2, 0, 0, 6),
        };
        root.Children.Add(label);

        var grid = new UniformGrid
        {
            Rows = MaxRows,
            Columns = MaxColumns,
            Width = 228,
            Height = 182,
        };

        var cells = new Border[MaxRows, MaxColumns];
        for (var row = 0; row < MaxRows; row++)
        {
            for (var column = 0; column < MaxColumns; column++)
            {
                var cell = new Border
                {
                    Margin = new Thickness(1),
                    BorderBrush = Res(target, "BorderBrush", Brushes.Gray),
                    BorderThickness = new Thickness(1),
                    Background = Brushes.Transparent,
                    CornerRadius = new CornerRadius(2),
                };
                var r = row;
                var c = column;
                cell.MouseEnter += (_, _) => Highlight(cells, r, c, label, target);
                cell.MouseLeftButtonUp += (_, _) =>
                {
                    popup.IsOpen = false;
                    picked(r + 1, c + 1);
                };
                cells[row, column] = cell;
                grid.Children.Add(cell);
            }
        }

        root.Children.Add(grid);

        var hint = new TextBlock
        {
            Text = "選擇列數與欄數，或直接輸入數字",
            FontSize = 11.5,
            Foreground = Res(target, "InkMutedBrush", Brushes.Gray),
            Margin = new Thickness(2, 6, 0, 0),
        };
        root.Children.Add(hint);

        var columnsBox = NumberBox(target, "3");
        var rowsBox = NumberBox(target, "3");

        var apply = new Button
        {
            Content = "插入",
            Padding = new Thickness(14, 4, 14, 4),
            FontSize = 13,
            Margin = new Thickness(8, 0, 0, 0),
            Style = target.TryFindResource("PrimaryButtonStyle") as Style,
        };

        void Insert()
        {
            var columns = Parse(columnsBox.Text, 3, MaxColumns);
            var rows = Parse(rowsBox.Text, 3, MaxRows);
            popup.IsOpen = false;
            picked(rows, columns);
        }

        foreach (var box in new[] { columnsBox, rowsBox })
            box.KeyDown += (_, e) =>
            {
                if (e.Key != Key.Enter) return;
                Insert();
                e.Handled = true;
            };
        apply.Click += (_, _) => Insert();

        var inputRow = new DockPanel { LastChildFill = false, Margin = new Thickness(2, 8, 0, 0) };
        inputRow.Children.Add(Caption("欄", target));
        inputRow.Children.Add(columnsBox);
        inputRow.Children.Add(Caption("列", target));
        inputRow.Children.Add(rowsBox);
        DockPanel.SetDock(apply, Dock.Right);
        inputRow.Children.Add(apply);
        root.Children.Add(inputRow);

        popup.Child = new Border
        {
            Background = Res(target, "SurfaceAltBrush", Brushes.White),
            BorderBrush = Res(target, "BorderStrongBrush", Brushes.Gray),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(11),
            Padding = new Thickness(9),
            Child = root,
            Effect = new System.Windows.Media.Effects.DropShadowEffect
            {
                BlurRadius = 16,
                ShadowDepth = 2,
                Opacity = 0.24,
                Color = Color.FromRgb(0x1A, 0x13, 0x0C),
            },
        };
        popup.IsOpen = true;
    }

    private static int Parse(string text, int fallback, int max) =>
        int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value)
            ? Math.Clamp(value, 1, max)
            : fallback;

    private static TextBlock Caption(string text, FrameworkElement target) => new()
    {
        Text = text,
        FontSize = 12.5,
        VerticalAlignment = VerticalAlignment.Center,
        Margin = new Thickness(2, 0, 4, 0),
        Foreground = Res(target, "InkMutedBrush", Brushes.Gray),
    };

    private static TextBox NumberBox(FrameworkElement target, string text) => new()
    {
        Text = text,
        Width = 44,
        Height = 28,
        FontSize = 12.5,
        Padding = new Thickness(2),
        MaxLength = 2,
        TextAlignment = TextAlignment.Center,
        VerticalContentAlignment = VerticalAlignment.Center,
        Margin = new Thickness(0, 0, 8, 0),
        Foreground = Res(target, "InkBrush", Brushes.Black),
        Background = Res(target, "SurfaceBrush", Brushes.White),
        BorderBrush = Res(target, "BorderBrush", Brushes.Gray),
    };

    private static void Highlight(Border[,] cells, int row, int column, TextBlock label, FrameworkElement target)
    {
        label.Text = $"{row + 1} × {column + 1}　插入表格";
        var accent = Res(target, "AccentBrush", Brushes.Tomato);
        var light = Res(target, "AccentSoftBrush", Brushes.MistyRose);
        for (var r = 0; r < cells.GetLength(0); r++)
        {
            for (var c = 0; c < cells.GetLength(1); c++)
            {
                var inside = r <= row && c <= column;
                cells[r, c].Background = inside ? light : Brushes.Transparent;
                cells[r, c].BorderBrush = inside ? accent : Res(target, "BorderBrush", Brushes.Gray);
            }
        }
    }
}
