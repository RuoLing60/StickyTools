using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Documents;
using System.Windows.Threading;
using System.Windows.Media;
using StickyTools.App.Helpers;
using StickyTools.App.Services;
using StickyTools.App.Models;
using StickyTools.App.Views;

namespace StickyTools.App.Controls;

public partial class CanvasNoteItem : UserControl
{
    private Point _dragStart;
    private bool _dragging;
    private bool _moved;
    private Rect _dragGeometry;
    private Rect? _resizeGeometry;

    public CanvasNoteItem(Note note, ConsoleWindow owner)
    {
        InitializeComponent();
        Note = note;
        Owner = owner;
        DataContext = note;
        SyncPosition();
        ApplyPalette();
        RefreshPreview();
        PreviewBox.PreviewMouseLeftButtonDown += PreviewBox_PreviewMouseLeftButtonDown;
        // The table snapshots live in a sibling canvas. Keep them aligned with the
        // RichTextBox document when its internal ScrollViewer moves.
        PreviewBox.AddHandler(ScrollViewer.ScrollChangedEvent,
            new ScrollChangedEventHandler(PreviewBox_ScrollChanged), true);
        PreviewBox.SizeChanged += (_, _) =>
        {
            UpdatePreviewPageWidth();
            PositionObjectPreviews();
            ScrollBarStyler.Apply(PreviewBox);
        };
        Loaded += (_, _) =>
        {
            Dispatcher.BeginInvoke(new Action(() => ScrollBarStyler.Apply(PreviewBox)),
                DispatcherPriority.Background);
            Dispatcher.BeginInvoke(new Action(() => ScrollBarStyler.Apply(PreviewBox)),
                DispatcherPriority.ApplicationIdle);
        };
        SizeChanged += (_, _) =>
        {
            Diagnostics.CardSize++;
            UpdatePreviewPageWidth();
            RefreshObjectPreviews();
            QueueGradientTextContrast();
        };
        // The note window rewrites Note.Content on every 850 ms debounce tick while
        // the user types. Reparsing that XamlPackage and rebuilding the card's
        // RichTextBox for each tick was the console's biggest recurring cost, so
        // preview refreshes are coalesced instead of running per save.
        _previewTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(450) };
        _previewTimer.Tick += (_, _) =>
        {
            _previewTimer!.Stop();
            if (!_detached) RefreshPreview();
        };
        note.PropertyChanged += NoteOnPropertyChanged;
        Unloaded += (_, _) => Detach();
    }

    private DispatcherTimer? _previewTimer;

    private void SchedulePreviewRefresh()
    {
        if (_detached || _previewTimer is null) return;
        _previewTimer.Stop();
        _previewTimer.Start();
    }

    private bool _detached;

    public void Detach()
    {
        if (_detached) return;
        _detached = true;
        _previewTimer?.Stop();
        Note.PropertyChanged -= NoteOnPropertyChanged;
        try
        {
            _previewDocument?.Blocks.Clear();
            _previewDocument = null;
            PreviewBox.Document = null;
            ObjectPreviewLayer.Children.Clear();
        }
        catch
        {
            // The visual tree may already be unloading.
        }
    }

    public Note Note { get; }
    public ConsoleWindow Owner { get; }
    public bool IsSelected { get; private set; }

    public void SetSelected(bool selected)
    {
        IsSelected = selected;
        CardBorder.BorderBrush = selected ? (Brush)FindResource("AccentBrush") : Brushes.Transparent;
        ResizeLayer.Visibility = selected ? Visibility.Visible : Visibility.Collapsed;
        // Selection itself no longer owns a fixed z layer: the card's persisted
        // CanvasZ keeps it in place, and only an explicit raise (click/drag) moves
        // it to the top, so a stale card cannot suddenly cover the one just moved.
    }

    /// <summary>Raises this card to the top of the canvas z-order and persists it.</summary>
    public void Raise() => Owner.RaiseNote(Note);

    public void SyncPosition()
    {
        // ClearType gets blurry when a card sits on a fractional device pixel.
        // Snap the card's canvas origin to the physical pixel grid.
        var dpi = VisualTreeHelper.GetDpi(this);
        var scaleX = dpi.DpiScaleX > 0 ? dpi.DpiScaleX : 1;
        var scaleY = dpi.DpiScaleY > 0 ? dpi.DpiScaleY : 1;
        Canvas.SetLeft(this, Math.Round(Note.CanvasX * scaleX) / scaleX);
        Canvas.SetTop(this, Math.Round(Note.CanvasY * scaleY) / scaleY);
    }

    private void NoteOnPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(Note.CanvasX) or nameof(Note.CanvasY)) SyncPosition();
        if (e.PropertyName is nameof(Note.Color) or nameof(Note.Title)) ApplyPalette();
        if (e.PropertyName is nameof(Note.Color) or nameof(Note.Content) or nameof(Note.HasImage) or
            nameof(Note.PlainText))
            SchedulePreviewRefresh();
    }

    private void ApplyPalette()
    {
        var palette = NotePalette.Get(Note.Color);
        // Scope the note theme to the card so its preview scroll bars use the
        // note's own colours instead of the console's theme.
        AppTheme.Apply(this, AppTheme.NoteTheme(palette));

        var ink = AppTheme.Brush(palette.Ink);
        CardBorder.SetResourceReference(Border.BackgroundProperty, "NoteSurfaceBrush");
        PreviewBox.Foreground = ink;
        if (PreviewBox.Document is { } document)
            document.Foreground = ink;
        CardTitle.Foreground = ink;
        CardTime.Foreground = ink;
        CardTime.Opacity = 0.64;
        CardPin.Foreground = AppTheme.Brush(palette.Accent);
        CardBorder.BorderBrush = IsSelected ? (Brush)FindResource("AccentBrush") : Brushes.Transparent;
    }

    private FlowDocument? _previewDocument;
    private readonly List<(NoteObject Item, FrameworkElement Host)> _previewObjectHosts = new();
    private double _previewObjectRight;
    private double _previewObjectBottom;
    private const double PreviewTablePad = 9;
    private const double PreviewTableDragBar = 22;

    /// <summary>
    /// Matches NoteWindow's DocumentTopInset. Without it the first line's ascender
    /// rides the card's top edge and gets clipped by the rounded border at non-100%
    /// display scaling.
    /// </summary>
    private const double PreviewTopInset = 10;

    /// <summary>全域計數：每分鐘重建了幾次卡片預覽，健康記錄會讀它。</summary>
    public static int PreviewBuilds;

    /// <summary>單張卡片最近一分鐘的重建次數，用來偵測「預覽一直重建」的迴圈。</summary>
    private int _rebuildsThisMinute;
    private DateTime _rebuildWindowStart = DateTime.UtcNow;
    private bool _rebuildLoopReported;

    private void RefreshPreview()
    {
        // 健康記錄用：累計與單卡計數。
        PreviewBuilds++;
        Diagnostics.PreviewBuild++;

        var now = DateTime.UtcNow;
        if (now - _rebuildWindowStart > TimeSpan.FromMinutes(1))
        {
            _rebuildWindowStart = now;
            _rebuildsThisMinute = 0;
            _rebuildLoopReported = false;
        }

        _rebuildsThisMinute++;

        // 一張卡片一分鐘內重建超過 40 次，幾乎一定是迴圈（正常使用只有打字後幾次）。
        // 先記錄一次，然後跳過重建，避免它把 CPU 與記憶體吃光。
        if (_rebuildsThisMinute > 40)
        {
            if (!_rebuildLoopReported)
            {
                _rebuildLoopReported = true;
                HealthMonitor.LogEvent($"預覽重建異常：便利貼 #{Note.Id} 一分鐘內重建 {_rebuildsThisMinute} 次，已暫停重建");
            }
            return;
        }

        // Reuse the same document whenever possible: replacing PreviewBox.Document
        // forces the card's whole RichTextBox render tree to be rebuilt, which shows
        // up as a stutter when the console is resizing or several cards change.
        var document = _previewDocument ??= new FlowDocument
        {
            PagePadding = new Thickness(0, PreviewTopInset, 0, 0),
            PageWidth = RichTextHelper.NoWrapPageWidth,
            ColumnWidth = double.PositiveInfinity,
            FontFamily = (FontFamily)FindResource("AppFont"),
            FontSize = 12.5,
            Foreground = NotePalette.InkBrush(Note.Color),
        };
        document.Foreground = NotePalette.InkBrush(Note.Color);

        document.Blocks.Clear();
        if (Note.Content is { Length: > 0 })
        {
            var loaded = NewDocument();
            RichTextHelper.LoadXamlPackage(loaded, Note.Content);
            var blocks = new List<Block>();
            foreach (var block in loaded.Blocks) blocks.Add(block);
            foreach (var block in blocks)
            {
                loaded.Blocks.Remove(block);
                document.Blocks.Add(block);
            }
        }

        // Keep a page wide enough for the content: XamlPackage resets PageWidth, and
        // a fixed 2600 would leave a huge empty horizontal scroll range. The top
        // inset mirrors NoteWindow so the first line is never clipped by the card.
        document.PagePadding = new Thickness(0, PreviewTopInset, 0, 0);
        if (PreviewBox.Document != document) PreviewBox.Document = document;
        UpdatePreviewPageWidth();
        RefreshObjectPreviews();
        QueueGradientTextContrast();
    }

    private bool _gradientContrastQueued;

    private void QueueGradientTextContrast()
    {
        if (_gradientContrastQueued) return;
        _gradientContrastQueued = true;
        Dispatcher.BeginInvoke(new Action(() =>
        {
            _gradientContrastQueued = false;
            ApplyGradientTextContrast();
        }), DispatcherPriority.Background);
    }

    private void ApplyGradientTextContrast()
    {
        if (!IsLoaded || PreviewBox.Document is not { } document ||
            CardBorder.ActualWidth < 1 || CardBorder.ActualHeight < 1)
            return;
        var palette = NotePalette.Get(Note.Color);
        if (!palette.IsGradient) return;
        try
        {
            GradientTextContrast.Apply(document, PreviewBox, CardBorder, palette);
        }
        catch (System.Exception ex)
        {
            System.Diagnostics.Debug.WriteLine(ex);
        }
    }

    /// <summary>
    /// Draws read-only table snapshots over the text preview. Floating tables are
    /// not part of the FlowDocument, so without this layer a note containing only
    /// a table looked like an empty card.
    /// </summary>
    private void RefreshObjectPreviews()
    {
        ObjectPreviewLayer.Children.Clear();
        _previewObjectHosts.Clear();
        _previewObjectRight = 0;
        _previewObjectBottom = 0;

        UpdateObjectPreviewViewport();
        if (Note.Id <= 0) return;

        var dividerBrush = TryFindResource("NoteDividerBrush") as Brush ?? Brushes.DimGray;
        var inkBrush = TryFindResource("NoteInkBrush") as Brush ?? Brushes.Black;
        var headerBrush = TryFindResource("NoteTableHeaderBrush") as Brush ?? dividerBrush;
        // The note table draws real black cell borders. At card scale a divider
        // brush can read as "no border", so keep the text/ink contrast here.
        var previewBorderBrush = inkBrush is SolidColorBrush inkSolid
            ? new SolidColorBrush(Color.FromArgb(150, inkSolid.Color.R, inkSolid.Color.G, inkSolid.Color.B))
            : dividerBrush;
        foreach (var item in Owner.LoadNoteObjectsForPreview(Note.Id))
        {
            if (!item.IsTable) continue;
            var table = TableModel.FromJson(item.Payload);
            if (table is null) continue;
            table.EnsureGrid(table.Rows.Count, table.Columns.Count);
            var width = table.TotalWidth();
            var height = table.TotalHeight();
            if (width <= 0 || height <= 0) continue;

            // The preview is deliberately 1:1 with the note. It must not shrink to
            // fit the card: the card's scroll bars pan it exactly like the text.
            var objectWidth = Math.Max(width + PreviewTablePad * 2 + 2, item.Width);
            var objectHeight = Math.Max(height + PreviewTableDragBar + PreviewTablePad * 2 + 2, item.Height);

            var grid = new Grid
            {
                Width = width,
                Height = height,
                Background = Brushes.Transparent,
                SnapsToDevicePixels = true,
            };
            foreach (var column in table.Columns)
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(20, column)) });
            foreach (var row in table.Rows)
                grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(Math.Max(18, row)) });

            foreach (var cell in table.Cells)
            {
                var text = new TextBlock
                {
                    Text = cell.Text,
                    FontSize = 11,
                    TextWrapping = TextWrapping.NoWrap,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    Margin = new Thickness(1),
                };
                text.Foreground = inkBrush;
                var border = new Border
                {
                    // Keep the cell border visible at actual size; it is no longer
                    // reduced by a fit-to-card transform.
                    BorderThickness = new Thickness(1.5),
                    BorderBrush = previewBorderBrush,
                    Padding = new Thickness(2, 0, 2, 0),
                    Child = text,
                    Background = Brushes.Transparent,
                };
                Grid.SetRow(border, Math.Clamp(cell.Row, 0, Math.Max(0, table.Rows.Count - 1)));
                Grid.SetColumn(border, Math.Clamp(cell.Column, 0, Math.Max(0, table.Columns.Count - 1)));
                Grid.SetRowSpan(border, Math.Max(1, cell.RowSpan));
                Grid.SetColumnSpan(border, Math.Max(1, cell.ColumnSpan));
                grid.Children.Add(border);
            }

            var host = new Grid
            {
                Width = objectWidth,
                Height = objectHeight,
                Background = Brushes.Transparent,
            };
            var header = new Border
            {
                Height = PreviewTableDragBar,
                Margin = new Thickness(PreviewTablePad, 0, PreviewTablePad, 0),
                VerticalAlignment = VerticalAlignment.Top,
                Background = headerBrush,
                BorderBrush = previewBorderBrush,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6, 6, 0, 0),
                Child = new TextBlock
                {
                    Text = "⠿",
                    FontSize = 11,
                    Opacity = 0.55,
                    Foreground = inkBrush,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                },
            };
            var frame = new Border
            {
                Margin = new Thickness(PreviewTablePad, PreviewTableDragBar, PreviewTablePad, PreviewTablePad),
                BorderBrush = previewBorderBrush,
                BorderThickness = new Thickness(1),
                Background = Brushes.Transparent,
                Child = grid,
            };
            host.Children.Add(header);
            host.Children.Add(frame);
            Canvas.SetLeft(host, item.X);
            Canvas.SetTop(host, item.Y);
            ObjectPreviewLayer.Children.Add(host);
            _previewObjectHosts.Add((item, host));
            _previewObjectRight = Math.Max(_previewObjectRight, item.X + objectWidth);
            _previewObjectBottom = Math.Max(_previewObjectBottom, item.Y + objectHeight);
        }

        PositionObjectPreviews();
        UpdatePreviewPageWidth();
    }

    private void PreviewBox_ScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        PositionObjectPreviews();
        QueueGradientTextContrast();
    }

    private void UpdateObjectPreviewViewport()
    {
        var width = PreviewBox.ViewportWidth > 1
            ? PreviewBox.ViewportWidth
            : Math.Max(0, PreviewBox.ActualWidth - 18);
        var height = PreviewBox.ViewportHeight > 1
            ? PreviewBox.ViewportHeight
            : Math.Max(0, PreviewBox.ActualHeight - 18);
        width = Math.Min(4000, width);
        height = Math.Min(4000, height);
        // Zero is transient during load/resize; assigning it would collapse the
        // overlay and make the table disappear.
        if (width > 1) ObjectPreviewLayer.Width = width;
        if (height > 1) ObjectPreviewLayer.Height = height;
    }

    private void PositionObjectPreviews()
    {
        UpdateObjectPreviewViewport();
        if (_previewObjectHosts.Count == 0) return;
        var offsetX = PreviewBox.HorizontalOffset;
        var offsetY = PreviewBox.VerticalOffset;
        // Positions are recalculated from the model, not from the previous canvas
        // position, so repeated scroll events cannot accumulate rounding error.
        foreach (var (item, host) in _previewObjectHosts)
        {
            Canvas.SetLeft(host, item.X - offsetX);
            Canvas.SetTop(host, item.Y - offsetY);
        }
    }

    private bool _updatingPreviewWidth;

    private void UpdatePreviewPageWidth()
    {
        var document = _previewDocument;
        if (document is null || _updatingPreviewWidth) return;
        _updatingPreviewWidth = true;
        try
        {
            // Layout can briefly report an enormous available width while the card
            // is being measured inside the console canvas. FlowDocument rejects
            // values above 1,000,000 DIPs, so keep this local calculation bounded.
            var viewport = Math.Max(60, Math.Min(4000, PreviewBox.ActualWidth - 18));
            var max = 0.0;
            var dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
            foreach (var paragraph in RichTextHelper.EnumerateParagraphs(document))
            {
                var text = new TextRange(paragraph.ContentStart, paragraph.ContentEnd).Text;
                foreach (var line in text.Split('\n'))
                {
                    var sample = line.TrimEnd('\r');
                    if (sample.Length == 0) continue;
                    var typeface = new Typeface(paragraph.FontFamily, paragraph.FontStyle,
                        paragraph.FontWeight, paragraph.FontStretch);
                    var size = paragraph.FontSize > 0 ? paragraph.FontSize : 12.5;
                    var formatted = new FormattedText(sample, CultureInfo.CurrentUICulture,
                        FlowDirection.LeftToRight, typeface, size, Brushes.Black, dpi);
                    max = Math.Max(max, formatted.WidthIncludingTrailingWhitespace);
                }
            }

            // Tables are laid out from their column widths, not from their text.
            // Without this a card containing one long table stayed at viewport width,
            // so the right-hand columns were clipped and no scrollbar appeared.
            foreach (var table in document.Blocks.OfType<Table>())
            {
                var tableWidth = table.Columns.Sum(column => Math.Max(20, column.Width.Value));
                tableWidth += Math.Max(0, table.CellSpacing) * Math.Max(0, table.Columns.Count - 1);
                max = Math.Max(max, tableWidth + 10);
            }

            // Floating tables are not blocks in this document, so include their
            // right edge explicitly or the horizontal scrollbar never appears.
            max = Math.Max(max, _previewObjectRight);

            // A little padding for bold runs and trailing glyph overhang.
            var desired = max > 0 ? Math.Min(RichTextHelper.NoWrapPageWidth, max * 1.06 + 18) : viewport;
            var pageWidth = Math.Max(60, Math.Min(RichTextHelper.NoWrapPageWidth,
                Math.Max(viewport, desired)));
            if (Math.Abs(document.PageWidth - pageWidth) > 6)
                document.PageWidth = pageWidth;

            PreviewBox.UpdateLayout();
            UpdatePreviewVerticalExtent();
        }
        finally
        {
            _updatingPreviewWidth = false;
        }
    }

    private void UpdatePreviewVerticalExtent()
    {
        var document = _previewDocument;
        if (document is null || PreviewBox.ViewportHeight <= 1) return;

        var currentPadding = document.PagePadding;
        var topPadding = Math.Max(0, PreviewTopInset - currentPadding.Top);
        var contentHeight = Math.Max(0, PreviewBox.ExtentHeight - currentPadding.Bottom);
        // The table is drawn above the document, so a bottom page padding is what
        // gives the RichTextBox a real vertical extent to scroll through.
        var desiredBottom = _previewObjectBottom > 0 ? _previewObjectBottom + 8 : 0;
        var bottomPadding = desiredBottom > PreviewBox.ViewportHeight + 2
            ? Math.Max(0, Math.Min(12000, desiredBottom - contentHeight))
            : 0;
        if (topPadding > 0.5 || Math.Abs(currentPadding.Bottom - bottomPadding) > 0.5)
        {
            document.PagePadding = new Thickness(0, PreviewTopInset, 0, bottomPadding);
            PreviewBox.UpdateLayout();
        }
    }

    private static FlowDocument NewDocument() => new()
    {
        PagePadding = new Thickness(0, PreviewTopInset, 0, 0),
        PageWidth = RichTextHelper.NoWrapPageWidth,
        ColumnWidth = double.PositiveInfinity,
    };

    private void PreviewBox_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        // Let the preview's own scroll bars work; every other part of the text area
        // drags the card, exactly like the rest of the card.
        try
        {
            if (FindAncestor<ScrollBar>(e.OriginalSource as DependencyObject) is not null) return;
            OnMouseLeftButtonDown(sender, e);
        }
        catch (Exception ex)
        {
            Debug.WriteLine(ex);
        }
    }

    private static T? FindAncestor<T>(DependencyObject? current) where T : DependencyObject
    {
        while (current is not null)
        {
            if (current is T match) return match;
            // Text hits are content elements (Run/Paragraph/FlowDocument), which are
            // not Visuals; VisualTreeHelper.GetParent throws for those.
            current = current is Visual
                ? VisualTreeHelper.GetParent(current)
                : LogicalTreeHelper.GetParent(current);
        }
        return null;
    }

    private void OnMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (!Owner.IsSelectionMode) return;
        Focus();
        Owner.SelectItem(this, Keyboard.Modifiers.HasFlag(ModifierKeys.Control));
        if (e.ClickCount == 2)
        {
            Raise();
            Owner.OpenNoteFromCanvas(Note);
            e.Handled = true;
            return;
        }

        _dragStart = e.GetPosition(Owner.BaseCanvas);
        _dragGeometry = new Rect(Note.CanvasX, Note.CanvasY, Note.CanvasWidth, Note.CanvasHeight);
        _dragging = true;
        _moved = false;
        CaptureMouse();
        // A card that is being dragged is the one on top; reordering happens as
        // soon as the press is registered so it cannot be overtaken mid-drag.
        Raise();
        e.Handled = true;
    }

    private void OnMouseMove(object sender, MouseEventArgs e)
    {
        if (!_dragging || e.LeftButton != MouseButtonState.Pressed) return;
        var point = e.GetPosition(Owner.BaseCanvas);
        var dx = point.X - _dragStart.X;
        var dy = point.Y - _dragStart.Y;
        if (!_moved && Math.Abs(dx) < 3 && Math.Abs(dy) < 3) return;
        _moved = true;
        Note.CanvasX = Math.Max(0, Note.CanvasX + dx);
        Note.CanvasY = Math.Max(0, Note.CanvasY + dy);
        _dragStart = point;
    }

    private void OnMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (!_dragging) return;
        _dragging = false;
        ReleaseMouseCapture();
        if (_moved)
        {
            Owner.SaveNoteGeometry(Note);
            Owner.CompleteNoteGeometry(Note, _dragGeometry);
        }
        e.Handled = true;
    }

    private void OnMouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (!Owner.IsSelectionMode) return;
        Owner.OpenNoteFromCanvas(Note);
        e.Handled = true;
    }

    private void OnMouseRightButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (!Owner.IsSelectionMode) return;
        // Right-clicking an already selected item must not collapse a multi-selection.
        if (!Owner.IsSelected(this))
            Owner.SelectItem(this, Keyboard.Modifiers.HasFlag(ModifierKeys.Control));
        Raise();
        Owner.ShowItemMenu(this, e.GetPosition(this));
        e.Handled = true;
    }

    private void OnResizeDragDelta(object sender, DragDeltaEventArgs e)
    {
        if (!Owner.IsSelectionMode || sender is not Thumb thumb) return;
        _resizeGeometry ??= new Rect(Note.CanvasX, Note.CanvasY, Note.CanvasWidth, Note.CanvasHeight);
        var zone = thumb.Tag is string text && int.TryParse(text, out var parsed) ? parsed : 3;
        var dx = e.HorizontalChange;
        var dy = e.VerticalChange;
        var x = Note.CanvasX;
        var y = Note.CanvasY;
        var width = Note.CanvasWidth;
        var height = Note.CanvasHeight;

        if (zone is 0 or 2 or 4) { x += dx; width -= dx; }
        if (zone is 1 or 3 or 5) width += dx;
        if (zone is 0 or 1 or 6) { y += dy; height -= dy; }
        if (zone is 2 or 3 or 7) height += dy;

        const double minWidth = 140;
        const double minHeight = 28;
        if (width < minWidth)
        {
            if (zone is 0 or 2 or 4) x -= minWidth - width;
            width = minWidth;
        }
        if (height < minHeight)
        {
            if (zone is 0 or 1 or 6) y -= minHeight - height;
            height = minHeight;
        }
        if (x < 0) { width += x; x = 0; }
        if (y < 0) { height += y; y = 0; }

        Note.CanvasX = x;
        Note.CanvasY = y;
        Note.CanvasWidth = Math.Max(minWidth, width);
        Note.CanvasHeight = Math.Max(minHeight, height);
        e.Handled = true;
    }

    private void OnResizeDragCompleted(object sender, DragCompletedEventArgs e)
    {
        if (!Owner.IsSelectionMode) return;
        Owner.SaveNoteGeometry(Note);
        if (_resizeGeometry is { } before) Owner.CompleteNoteGeometry(Note, before);
        _resizeGeometry = null;
        e.Handled = true;
    }
}
