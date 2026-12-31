using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;
using StickyTools.App.Controls;
using StickyTools.App.Data;
using StickyTools.App.Helpers;
using StickyTools.App.Models;
using StickyTools.App.Services;

namespace StickyTools.App.Views;

public partial class NoteWindow : Window
{
    private readonly Note _note;
    private readonly NoteWindowManager _manager;
    private readonly NoteDatabase _database;
    private readonly AppSettingsService _settings;
    private readonly DispatcherTimer _saveTimer;

    private bool _loading = true;
    private bool _contentDirty;
    private bool _syncingToolbar;
    private bool _syncingPin;
    private double _selectedFontSize = 14;
    private bool _updatingTitle;
    private bool _deleteClose;
    private bool _shutdownClose;
    private bool _selectionDragging;
    private readonly DispatcherTimer _selectionTimer;
    private readonly DispatcherTimer _objectSaveTimer = new() { Interval = TimeSpan.FromMilliseconds(280) };
    private readonly HashSet<NoteObject> _dirtyObjects = new();
    private NoteObject? _lastDeletedObject;
    private Paragraph? _popupParagraph;

    public NoteWindow(Note note, NoteWindowManager manager, NoteDatabase database, AppSettingsService settings)
    {
        _note = note;
        _manager = manager;
        _database = database;
        _settings = settings;

        InitializeComponent();
        _note.PropertyChanged += NoteOnPropertyChanged;
        Closed += (_, _) =>
        {
            _note.PropertyChanged -= NoteOnPropertyChanged;
            _saveTimer?.Stop();
            _selectionTimer?.Stop();
            _objectSaveTimer.Stop();
            _dirtyObjects.Clear();
            _objectViews.Clear();
            _wiredImages.Clear();
            _lineWidthCache.Clear();
        };

        Width = Math.Max(MinWidth, note.Width);
        Height = Math.Max(MinHeight, note.Height);
        Left = note.X;
        Top = note.Y;
        Opacity = Math.Clamp(note.Opacity, 0.3, 1.0);
        Topmost = note.Topmost;

        Editor.FontFamily = SystemFonts.MessageFontFamily;
        LoadDocument();
        LoadObjects();
        ApplyPalette();
        SetTitleText(note.Title);

        PinButton.IsChecked = note.Topmost;
        OpacitySlider.Value = Opacity;
        OpacityText.Text = $"{Opacity * 100:0}%";
        Editor.ContextMenu = BuildEditorMenu();
        Editor.CommandBindings.Add(new CommandBinding(ApplicationCommands.Copy,
            (_, _) => CopySelection(false),
            (_, e) => e.CanExecute = !Editor.Selection.IsEmpty));
        Editor.CommandBindings.Add(new CommandBinding(ApplicationCommands.Cut,
            (_, _) => CopySelection(true),
            (_, e) => e.CanExecute = !Editor.Selection.IsEmpty));
        CommandManager.AddPreviewExecutedHandler(Editor, Editor_PreviewCommandExecuted);
        DataObject.AddPastingHandler(Editor, Editor_Pasting);
        TextCompositionManager.AddPreviewTextInputStartHandler(Editor, Editor_TextInputStart);
        TextCompositionManager.AddPreviewTextInputUpdateHandler(Editor, Editor_TextInputUpdate);
        TextCompositionManager.AddPreviewTextInputHandler(Editor, Editor_TextInput);
        // The IME must stay associated with the editor. WPF's RichTextBox inside a
        // layered (AllowsTransparency) window can lose that association, which is
        // what makes the composition text appear at the screen origin.
        // 輸入法定位：掛在視窗訊息上（WM_IME_STARTCOMPOSITION 等），
        // 內文（RichTextBox）和標題列（TextBox）都會被釘在游標旁邊。
        ImeHelper.Attach(this);
        InputMethod.SetIsInputMethodEnabled(Editor, true);
        Editor.LostKeyboardFocus += (_, _) => _imeComposing = false;
        TitleBox.LostKeyboardFocus += (_, _) => _imeComposing = false;
        Activated += (_, _) =>
        {
            // 回到便利貼時先取消上一次可能卡住的組字，再把位置釘回去。
            ImeHelper.ResetStaleComposition(this);
            ImeHelper.PinToFocused(this);
        };
        UpdateBottomToolbar();

        _saveTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(850) };
        _saveTimer.Tick += SaveTimer_Tick;
        _objectSaveTimer.Tick += (_, _) => FlushObjectSaves();

        // SelectionChanged fires for every pixel while dragging a selection. Doing
        // the toolbar/popup work on each event is what made selecting text stutter,
        // so it is coalesced into one update after the selection settles.
        _selectionTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(160) };
        _selectionTimer.Tick += (_, _) =>
        {
            _selectionTimer.Stop();
            UpdateSelectionUi();
        };

        MouseLeave += (_, _) => Mouse.OverrideCursor = null;
        LocationChanged += NoteWindow_LocationChanged;
        SizeChanged += NoteWindow_SizeChanged;
        Closing += NoteWindow_Closing;
        Loaded += NoteWindow_Loaded;
        Deactivated += (_, _) => FormatPopup.IsOpen = false;
        PreviewMouseLeftButtonDown += Window_PreviewMouseLeftButtonDown;
        PreviewMouseMove += Window_PreviewMouseMove;
        PreviewMouseLeftButtonUp += Window_PreviewMouseLeftButtonUp;
        Editor.PreviewMouseLeftButtonUp += Editor_PreviewMouseLeftButtonUp;

        _loading = false;
        UpdateFooter();
        SyncToolbar();
    }

    /// <summary>
    /// The widest page the note will ever request. The actual page width is measured
    /// from the content so a short note has no horizontal scrollbar, while a long
    /// line or table still gets one instead of being wrapped.
    /// </summary>
    private const double MaxDocumentWidth = 8000;
    private const double DocumentTopInset = 10;

    private void LoadDocument()
    {
        Editor.Document.PagePadding = new Thickness(0, DocumentTopInset, 0, 0);
        if (_note.Content is { Length: > 0 })
        {
            RichTextHelper.LoadXamlPackage(Editor.Document, _note.Content);
        }
        // Loading a XamlPackage resets PageWidth. A provisional width avoids a
        // layout jump; the Loaded/SizeChanged pass replaces it after measuring.
        Editor.Document.PageWidth = Math.Max(120, Editor.ActualWidth > 40 ? Editor.ActualWidth - 12 : 600);
        Editor.Document.PagePadding = new Thickness(0, DocumentTopInset, 0, 0);
        if (Editor.Document.Blocks.Count == 0)
            Editor.Document.Blocks.Add(new Paragraph { Margin = new Thickness(0) });
        RichTextHelper.ApplyDefaultLineHeight(Editor.Document);
        WireImages();
        NormalizeDocumentFormatting();
    }

    /// <summary>
    /// Older notes were saved with the muted text palette and a looser line spacing.
    /// Normalising on load makes every note match the current palette and keeps the
    /// body spacing equal to the spacing inside table cells.
    /// </summary>
    private void NormalizeDocumentFormatting()
    {
        try
        {
            var palette = NotePalette.Get(_note.Color);
            RichTextHelper.NormalizeTextColors(Editor.Document, palette.Ink,
                NotePalette.IsDark(palette), PalettePopup.ContentColors);
            RichTextHelper.NormalizeLineSpacing(Editor.Document);
            RichTextHelper.ApplyDefaultLineHeight(Editor.Document);
        }
        catch (Exception ex)
        {
            Debug.WriteLine(ex);
        }
    }

    private readonly HashSet<Image> _wiredImages = new();

    private void WireImages()
    {
        try
        {
            foreach (var image in RichTextHelper.EnumerateImages(Editor.Document))
            {
                if (!_wiredImages.Add(image)) continue;
                image.PreviewMouseLeftButtonDown += Image_PreviewMouseLeftButtonDown;
                // The editor-level menu is used instead; the per-image menu was being
                // hidden by the RichTextBox context menu.
                image.ContextMenu = null;
                // Older notes were saved with the full XamlPackage bitmap (which also
                // serializes the image into the document) and may hold very large
                // screenshots. Show a downscaled, cached copy instead.
                if (image.Tag is not BitmapSource && image.Source is BitmapSource source)
                {
                    image.Tag = source;
                    image.Source = ImageLoader.DownscaleForDisplay(source, 640);
                }
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine(ex);
        }
    }

    private void Image_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is Image image)
        {
            SelectImage(image);
            e.Handled = true;
        }
    }

    private void NoteWindow_Loaded(object sender, RoutedEventArgs e)
    {
        ClampPosition();
        UpdateFooter();
        SyncToolbar();
        Editor.Focus();
        // Run after layout: legacy inline pictures then have real widths and can
        // be converted to draggable objects before the user ever deletes one.
        MigrateInlineImages();
        QueueDocumentWidthUpdate();
        Dispatcher.BeginInvoke(new Action(() =>
        {
            ScrollBarStyler.Apply(Editor);
            ScrollBarStyler.Apply(this);
            QueueGradientTextContrast();
        }), DispatcherPriority.Background);
        Dispatcher.BeginInvoke(new Action(() =>
        {
            ScrollBarStyler.Apply(Editor);
            ScrollBarStyler.Apply(this);
        }), DispatcherPriority.ApplicationIdle);
    }

    private void ClampPosition()
    {
        if (double.IsNaN(Left) || double.IsNaN(Top)) return;
        var safe = ScreenHelper.Clamp(new Rect(Left, Top, Width, Height));
        if (safe.Width < Width) Width = Math.Max(MinWidth, safe.Width);
        if (safe.Height < Height) Height = Math.Max(MinHeight, safe.Height);
        if (Math.Abs(safe.Left - Left) > 0.5 || Math.Abs(safe.Top - Top) > 0.5)
        {
            Left = safe.Left;
            Top = safe.Top;
        }
    }

    private void UpdateFooter()
    {
        var plain = RichTextHelper.GetPlainText(Editor.Document)
            .Replace("\uFFFC", string.Empty, StringComparison.Ordinal);
        CountText.Text = $"{plain.Trim().Length} 字";
        StatusText.Text = _contentDirty
            ? "編輯中…"
            : "已儲存 " + FormatTimestamp(_note.UpdatedAtLocal);
    }

    private static string FormatTimestamp(DateTime time) =>
        time.Date == DateTime.Now.Date
            ? "今天 " + time.ToString("HH:mm")
            : time.ToString("MM/dd HH:mm");

    private void ScheduleSave(bool content)
    {
        if (_loading) return;
        if (content) _contentDirty = true;
        _saveTimer.Stop();
        _saveTimer.Start();
    }

    private void SaveTimer_Tick(object? sender, EventArgs e)
    {
        _saveTimer.Stop();
        // Defer the XamlPackage rewrite until the user stops dragging.
        if (_interacting) return;
        Persist(_contentDirty);
    }

    public void SaveNow()
    {
        if (_loading) return;
        _saveTimer.Stop();
        FlushObjectSaves();
        Persist(true);
    }

    private void Persist(bool content)
    {
        if (_loading || _note.Id <= 0) return;

        if (WindowState == WindowState.Normal && !_maximized)
        {
            _note.X = Left;
            _note.Y = Top;
            _note.Width = Width;
            _note.Height = Height;
        }
        _note.Opacity = Opacity;
        _note.Topmost = Topmost;
        _note.IsOpen = IsVisible;

        if (content)
        {
            // 只有「這次真的有編輯」才更新最後修改時間。
            // 關閉便利貼、結束程式都會走到 SaveNow()，以前會害時間變成關掉的那一刻。
            var edited = _contentDirty;
            try
            {
                var document = Editor.Document;
                var plain = RichTextHelper.GetPlainText(document)
                    .Replace("\uFFFC", string.Empty, StringComparison.Ordinal)
                    .Trim();
                _note.PlainText = plain;
                _note.Title = TitleBox.Text.Trim();
                _note.HasImage = RichTextHelper.ContainsImage(document) || _objects.Exists(o => o.IsImage);
                _note.Content = RichTextHelper.SaveXamlPackage(document);
                UpdateThumbnail(document);
                _database.UpdateContent(_note, touchUpdatedAt: edited);
                _contentDirty = false;
            }
            catch (Exception ex)
            {
                // A text change can still be in flight during a timer tick. Keep the
                // dirty flag and try again instead of surfacing a crash dialog.
                Debug.WriteLine(ex);
                _contentDirty = true;
            }
        }

        try
        {
            _database.UpdateState(_note);
            UpdateFooter();
        }
        catch (Exception ex)
        {
            Debug.WriteLine(ex);
        }
    }

    /// <summary>
    /// Builds the card thumbnail only when the source image actually changed.
    /// Re-encoding a full-resolution screenshot every 850 ms debounce tick was a
    /// steady CPU and large-object-heap cost while typing in a note with a picture.
    /// </summary>
    private void UpdateThumbnail(FlowDocument document)
    {
        // A thumbnail is cosmetic: never let it abort the content save.
        try
        {
            var image = RichTextHelper.FirstImage(document);
            if (image is null)
            {
                if (_thumbnailSource is null && _note.ThumbnailBytes is null) return;
                _thumbnailSource = null;
                _note.ThumbnailBytes = null;
                return;
            }

            if (ReferenceEquals(image, _thumbnailSource)) return;
            _thumbnailSource = image;
            var original = RichTextHelper.GetFullResolution(image);
            _note.ThumbnailBytes = original is not null ? ImageLoader.EncodeThumbnail(original) : null;
        }
        catch (Exception ex)
        {
            Debug.WriteLine(ex);
        }
    }

    private Image? _thumbnailSource;

    private void NoteWindow_LocationChanged(object? sender, EventArgs e)
    {
        if (_loading || WindowState != WindowState.Normal) return;
        ScheduleSave(false);
    }

    private void NoteWindow_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        UpdateBottomToolbar();
        if (!_loading) QueueDocumentWidthUpdate();
        QueueGradientTextContrast();
        // Only persist when the size changed quietly; during a drag the save is
        // deferred until the drag finishes (see EndInteraction).
        if (_loading || _interacting || WindowState != WindowState.Normal) return;
        ScheduleSave(false);
    }

    private void UpdateBottomToolbar()
    {
        if (BottomToolbar is null) return;
        var hidden = _note.ToolbarHidden;
        BottomToolbar.Visibility = hidden ? Visibility.Collapsed : Visibility.Visible;
        ToolbarRow.Height = hidden ? new GridLength(0) : new GridLength(40);
        ToolbarHideButton.IsChecked = hidden;
        ToolbarHideGlyph.Text = hidden ? "\uE70E" : "\uE70D";
        ToolbarHideButton.ToolTip = hidden ? "顯示工作列" : "隱藏工作列";
    }

    private void ToolbarHideButton_Click(object sender, RoutedEventArgs e)
    {
        _note.ToolbarHidden = !_note.ToolbarHidden;
        _database.UpdateState(_note);
        UpdateBottomToolbar();
    }

    private bool _documentWidthPending;

    private void QueueDocumentWidthUpdate()
    {
        if (_loading || _imeComposing || _documentWidthPending) return;
        _documentWidthPending = true;
        Dispatcher.BeginInvoke(new Action(() =>
        {
            _documentWidthPending = false;
            UpdateDocumentPageWidth();
        }), DispatcherPriority.Background);
    }

    /// <summary>
    /// Sets the page just wide/tall enough for the content and floating objects.
    /// Short content therefore has no scrollbars; long or off-screen content can
    /// always be reached. The object layer is clipped to the editor viewport so a
    /// table cannot paint over the scrollbar gutter.
    /// </summary>
    private void UpdateDocumentPageWidth()
    {
        if (!IsLoaded) return;
        Diagnostics.DocWidth++;

        var viewportWidth = Editor.ViewportWidth > 1
            ? Editor.ViewportWidth
            : Math.Max(100, Editor.ActualWidth - 20);
        var viewportHeight = Editor.ViewportHeight > 1
            ? Editor.ViewportHeight
            : Math.Max(100, Editor.ActualHeight - 20);

        var layoutChanged = false;
        var desired = Math.Max(viewportWidth, MeasureDocumentWidth(viewportWidth));
        var width = Math.Min(MaxDocumentWidth, desired);
        if (Math.Abs(Editor.Document.PageWidth - width) > 2)
        {
            Editor.Document.PageWidth = width;
            layoutChanged = true;
        }

        var objectBottom = 0.0;
        foreach (var item in _objects)
        {
            var height = Math.Max(40, item.Height);
            if (_objectViews.TryGetValue(item, out var view) && view.ActualHeight > 0)
                height = Math.Max(height, view.ActualHeight);
            objectBottom = Math.Max(objectBottom, item.Y + height + 30);
        }

        // Keep the document auto-paginated. Setting PageHeight on an empty document
        // does not grow its scroll extent and can clip the page instead.
        if (!double.IsNaN(Editor.Document.PageHeight))
        {
            Editor.Document.PageHeight = double.NaN;
            layoutChanged = true;
        }

        // Bottom page padding is part of the FlowDocument extent and gives the
        // RichTextBox a real area to scroll through.
        var contentHeight = Math.Max(0, Editor.ExtentHeight - Editor.Document.PagePadding.Bottom);
        var bottomPadding = objectBottom > viewportHeight + 2
            ? Math.Max(0, Math.Min(12000, objectBottom - contentHeight))
            : 0;
        if (Math.Abs(Editor.Document.PagePadding.Bottom - bottomPadding) > 1 ||
            Math.Abs(Editor.Document.PagePadding.Top - DocumentTopInset) > 0.5)
        {
            Editor.Document.PagePadding = new Thickness(0, DocumentTopInset, 0, bottomPadding);
            layoutChanged = true;
        }

        if (layoutChanged)
            Editor.UpdateLayout();

        // Re-read after the page size changed: newly appeared scrollbars reduce the
        // viewport and must not be covered by the object layer.
        // ViewportWidth/Height can transiently be 0 during a scroll or resize;
        // assigning that would collapse the overlay and make the table vanish.
        if (Editor.ViewportWidth > 1 && Math.Abs(ObjectLayer.Width - Editor.ViewportWidth) > 0.5)
            ObjectLayer.Width = Editor.ViewportWidth;
        if (Editor.ViewportHeight > 1 && Math.Abs(ObjectLayer.Height - Editor.ViewportHeight) > 0.5)
            ObjectLayer.Height = Editor.ViewportHeight;
    }

    // Measuring every line with FormattedText runs on each keystroke. Paragraphs the
    // user did not touch keep the same text and format, so their widths are cached
    // instead of being re-measured; this is what made long notes feel sticky while
    // typing or selecting.
    private readonly Dictionary<string, double> _lineWidthCache = new(StringComparer.Ordinal);

    private double MeasureLineWidth(Paragraph paragraph, string sample, double dpi)
    {
        var size = paragraph.FontSize > 0 ? paragraph.FontSize : 14;
        var key = string.Concat(
            paragraph.FontFamily.Source, "|", paragraph.FontStyle.ToString(), "|",
            paragraph.FontWeight.ToString(), "|", paragraph.FontStretch.ToString(), "|",
            size.ToString("0.##", CultureInfo.InvariantCulture), "|", sample);
        if (_lineWidthCache.TryGetValue(key, out var cached)) return cached;

        var typeface = new Typeface(paragraph.FontFamily, paragraph.FontStyle,
            paragraph.FontWeight, paragraph.FontStretch);
        var formatted = new FormattedText(sample, CultureInfo.CurrentUICulture,
            FlowDirection.LeftToRight, typeface, size, Brushes.Black, dpi);
        var width = formatted.WidthIncludingTrailingWhitespace;
        if (_lineWidthCache.Count > 4096) _lineWidthCache.Clear();
        _lineWidthCache[key] = width;
        return width;
    }

    private double MeasureDocumentWidth(double viewport)
    {
        var max = viewport;
        var dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        foreach (var paragraph in RichTextHelper.EnumerateParagraphs(Editor.Document))
        {
            var text = new TextRange(paragraph.ContentStart, paragraph.ContentEnd).Text;
            foreach (var line in text.Split('\n'))
            {
                var sample = line.TrimEnd('\r');
                if (sample.Length == 0) continue;
                max = Math.Max(max, MeasureLineWidth(paragraph, sample, dpi) + 28);
            }
        }

        // RichTextBox tables are laid out from their column widths. Measuring only
        // text was why a note containing just a wide table had no horizontal bar.
        foreach (var table in Editor.Document.Blocks.OfType<Table>())
        {
            var tableWidth = table.Columns.Sum(column => Math.Max(20, column.Width.Value));
            tableWidth += Math.Max(0, table.CellSpacing) * Math.Max(0, table.Columns.Count - 1);
            max = Math.Max(max, tableWidth + 30);
        }

        // Floating tables/pictures sit above the editor. If one extends past the
        // visible canvas, the page must grow too; otherwise the object layer is
        // clipped and there is no scrollbar that can ever reach its right edge.
        foreach (var item in _objects)
        {
            var width = Math.Max(80, item.Width);
            if (_objectViews.TryGetValue(item, out var view) && view.ActualWidth > 0)
                width = Math.Max(width, view.ActualWidth);
            max = Math.Max(max, item.X + width + 42);
        }

        return max;
    }

    private void NoteWindow_Closing(object? sender, CancelEventArgs e)
    {
        _selectionTimer.Stop();
        _saveTimer.Stop();
        if (_deleteClose || _shutdownClose)
            return;

        // Do not keep a hidden NoteWindow per note. The previous hide-on-close
        // behavior left every RichTextBox, FlowDocument, image and undo stack
        // alive in NoteWindowManager for the lifetime of the process.
        SaveNow();
        _note.IsOpen = false;
        _database.UpdateState(_note);
        FormatPopup.IsOpen = false;
    }

    /// <summary>The note instance this view is bound to.</summary>
    public Note BoundNote => _note;

    public bool IsImeComposing => _imeComposing;

    public void ActivateNote()
    {
        if (!IsVisible) Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        _note.IsOpen = true;
        _database.UpdateState(_note);
        Show();
        Activate();
        Editor.Focus();
    }

    public void ApplyTopmost(bool topmost)
    {
        _syncingPin = true;
        Topmost = topmost;
        PinButton.IsChecked = topmost;
        _syncingPin = false;
    }

    public void CloseForDelete()
    {
        _deleteClose = true;
        _saveTimer.Stop();
        FormatPopup.IsOpen = false;
        Close();
    }

    public void CloseForShutdown()
    {
        _shutdownClose = true;
        SaveNow();
        _saveTimer.Stop();
        FormatPopup.IsOpen = false;
        Close();
    }

    private void TitleBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left) return;
        if (e.ClickCount == 2) return;
        if (e.ButtonState == MouseButtonState.Pressed) DragMove();
    }

    private void PinButton_Checked(object sender, RoutedEventArgs e)
    {
        if (_loading || _syncingPin) return;
        Topmost = true;
        _note.Topmost = true;
        _database.UpdateState(_note);
    }

    private void PinButton_Unchecked(object sender, RoutedEventArgs e)
    {
        if (_loading || _syncingPin) return;
        Topmost = false;
        _note.Topmost = false;
        _database.UpdateState(_note);
    }

    private void ResizeGrip_DragDelta(object sender, DragDeltaEventArgs e)
    {
        BeginInteraction();
        Width = Math.Max(MinWidth, Width + e.HorizontalChange);
        Height = Math.Max(MinHeight, Height + e.VerticalChange);
    }

    private void ResizeGrip_DragCompleted(object sender, DragCompletedEventArgs e) => EndInteraction();

    private void OpacitySlider_ValueChanged(object? sender, EventArgs e)
    {
        if (_loading) return;
        Opacity = Math.Clamp(OpacitySlider.Value, 0.3, 1.0);
        OpacityText.Text = $"{Opacity * 100:0}%";
        _note.Opacity = Opacity;
        ScheduleSave(false);
    }

    private void CloseButton_Click(object sender, RoutedEventArgs e) => Close();

    private void MinimizeNoteButton_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private bool _maximized;
    private Rect _normalBounds;

    private void MaximizeNoteButton_Click(object sender, RoutedEventArgs e) => ToggleMaximize();

    private void ToggleMaximize()
    {
        if (_maximized)
        {
            _maximized = false;
            RootBorder.Margin = new Thickness(10);
            RootBorder.CornerRadius = new CornerRadius(14);
            RootBorder.BorderThickness = new Thickness(1);
            WindowResizeBehavior.SetSuspended(this, false);
            Left = _normalBounds.Left;
            Top = _normalBounds.Top;
            Width = _normalBounds.Width;
            Height = _normalBounds.Height;
            MaximizeNoteGlyph.Text = "\uE922";
        }
        else
        {
            _normalBounds = new Rect(Left, Top, Width, Height);
            var area = ScreenHelper.WorkAreaFor(this);
            _maximized = true;
            RootBorder.Margin = new Thickness(0);
            RootBorder.CornerRadius = new CornerRadius(0);
            RootBorder.BorderThickness = new Thickness(0);
            WindowResizeBehavior.SetSuspended(this, true);
            Left = area.Left;
            Top = area.Top;
            Width = area.Width;
            Height = area.Height;
            MaximizeNoteGlyph.Text = "\uE923";
        }
        ScheduleSave(false);
    }

    private bool _applyingOwnColor;

    private void NoteOnPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(Note.Color) || _applyingOwnColor) return;
        ApplyPalette();
    }

    private void ApplyPalette()
    {
        var palette = NotePalette.Get(_note.Color);
        var dark = NotePalette.IsDark(palette);

        // The whole window (chrome, toolbar, hover, selection, scroll bars) is derived
        // from the paper colour; the accent is only used for dividers and highlights.
        AppTheme.Apply(this, AppTheme.NoteTheme(palette));

        var ink = AppTheme.Brush(palette.Ink);
        Editor.Foreground = ink;
        Editor.CaretBrush = ink;
        Editor.Document.Foreground = ink;
        RichTextHelper.NormalizeTextColors(Editor.Document, palette.Ink, dark,
            PalettePopup.ContentColors);
        Editor.SelectionBrush = AppTheme.Brush(palette.Accent);
        Editor.SelectionOpacity = dark ? 0.55 : 0.34;

        TitleBox.Foreground = ink;
        TitleBox.CaretBrush = ink;
        TitleBox.SelectionBrush = Editor.SelectionBrush;
        TitleBox.SelectionOpacity = Editor.SelectionOpacity;

        OpacitySlider.Accent = AppTheme.Brush(palette.Accent);
        // Use the same themed track as the editor scroll bars. The old formula
        // used the solid fallback colour, so gradient papers kept a beige track.
        OpacitySlider.TrackBrush = (Brush)FindResource("TrackBrush");
        OpacityText.Foreground = (Brush)FindResource("InkMutedBrush");
        // Do not set a local Foreground here: it overrides ToolToggleStyle's
        // checked/unchecked triggers and made the pin ignore the paper theme.
        PinButton.ClearValue(Control.ForegroundProperty);

        var accent = (Brush)FindResource("AccentBrush");
        TextColorButton.Foreground = accent;
        HighlightButton.Foreground = accent;

        // Table lines stay black on every paper colour.
        foreach (var table in Editor.Document.Blocks.OfType<Table>())
            ApplyTableBorders(table);

        QueueGradientTextContrast();
        if (!_loading) ScheduleSave(true);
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
        if (!IsLoaded) return;
        var palette = NotePalette.Get(_note.Color);
        if (!palette.IsGradient) return;
        try
        {
            GradientTextContrast.Apply(Editor.Document, Editor, RootBorder, palette);
        }
        catch (Exception ex)
        {
            Debug.WriteLine(ex);
        }
    }

    /// <summary>Table grid lines are always black, whatever the paper colour is.</summary>
    private static void ApplyTableBorders(Table table)
    {
        foreach (var row in table.RowGroups.SelectMany(group => group.Rows))
        foreach (var cell in row.Cells)
        {
            cell.BorderBrush = Brushes.Black;
            cell.BorderThickness = new Thickness(1);
        }
    }

    // ── floating objects (pictures and tables) ─────────────────────────

    private readonly List<NoteObject> _objects = new();
    private readonly Dictionary<NoteObject, FrameworkElement> _objectViews = new();
    private NoteObject? _selectedObject;

    private void LoadObjects()
    {
        _objects.Clear();
        _objectViews.Clear();
        ObjectLayer.Children.Clear();
        _selectedObject = null;
        if (_note.Id <= 0) return;
        try
        {
            foreach (var item in _database.LoadNoteObjects(_note.Id))
            {
                _objects.Add(item);
                AddObjectView(item);
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine(ex);
        }
        QueueDocumentWidthUpdate();
    }

    private void AddObjectView(NoteObject item)
    {
        FrameworkElement view;
        if (item.IsTable)
        {
            var oldWidth = item.Width;
            var oldHeight = item.Height;
            var table = new NoteTableObject(item, SelectObject, OnObjectChanged);
            table.AttachRemove(RemoveObject);
            view = table;

            // Older builds stored bounds before columns/rows changed, leaving the
            // object record smaller than its real grid. Repair it once when opened.
            if (item.Id > 0 &&
                (Math.Abs(item.Width - oldWidth) > 0.5 || Math.Abs(item.Height - oldHeight) > 0.5))
            {
                try { _database.UpdateNoteObject(item); }
                catch (Exception ex) { Debug.WriteLine(ex); }
            }
        }
        else
        {
            view = new NoteImageObject(item, SelectObject, OnObjectChanged, RemoveObject);
        }

        _objectViews[item] = view;
        ObjectLayer.Children.Add(view);
    }

    private void SelectObject(NoteObject model)
    {
        _selectedObject = model;
        foreach (var pair in _objectViews)
        {
            var selected = ReferenceEquals(pair.Key, model);
            switch (pair.Value)
            {
                case NoteImageObject image:
                    image.SetSelected(selected);
                    break;
                case NoteTableObject table:
                    table.SetSelected(selected);
                    break;
            }
        }
        FormatPopup.IsOpen = false;
    }

    private void ClearObjectSelection()
    {
        if (_selectedObject is null) return;
        _selectedObject = null;
        foreach (var pair in _objectViews)
        {
            switch (pair.Value)
            {
                case NoteImageObject image:
                    image.SetSelected(false);
                    break;
                case NoteTableObject table:
                    table.SetSelected(false);
                    break;
            }
        }
    }

    private void OnObjectChanged(NoteObject model, bool geometry)
    {
        _dirtyObjects.Add(model);
        if (geometry)
        {
            // Geometry changes are cheap and should be durable immediately.
            FlushObjectSaves();
            QueueDocumentWidthUpdate();
        }
        else
        {
            // Typing into a cell used to write the whole table to SQLite on every
            // keystroke. Coalesce those writes into one short idle save.
            _objectSaveTimer.Stop();
            _objectSaveTimer.Start();
        }
        // Table text lives in the object payload, not in the FlowDocument. Marking
        // the note content dirty here rewrote the complete XamlPackage (and its
        // thumbnail) after every typing pause, which caused the visible stutter.
        ScheduleSave(false);
    }

    private void FlushObjectSaves()
    {
        _objectSaveTimer.Stop();
        if (_dirtyObjects.Count == 0) return;
        foreach (var item in _dirtyObjects.ToList())
        {
            try
            {
                if (item.Id > 0) _database.UpdateNoteObject(item);
            }
            catch (Exception ex)
            {
                Debug.WriteLine(ex);
            }
        }
        _dirtyObjects.Clear();
    }

    private static NoteObject CloneObject(NoteObject source) => new()
    {
        Id = source.Id,
        NoteId = source.NoteId,
        Kind = source.Kind,
        X = source.X,
        Y = source.Y,
        Width = source.Width,
        Height = source.Height,
        Z = source.Z,
        Data = source.Data?.ToArray(),
        Payload = source.Payload,
    };

    private void RemoveObject(NoteObject model)
    {
        if (!_objects.Contains(model)) return;

        if (model.IsTable)
        {
            var result = MessageBox.Show(this,
                "確定要刪除這張表格嗎？\n\n刪除後仍可按 Ctrl+Z 復原。",
                "刪除表格", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No);
            if (result != MessageBoxResult.Yes) return;
        }

        // Keep a copy for Ctrl+Z. The SQLite row is removed now so the undo also
        // has to recreate it; a visual-only restore would vanish on next open.
        _lastDeletedObject = CloneObject(model);
        _dirtyObjects.Remove(model);
        try
        {
            if (model.Id > 0) _database.DeleteNoteObject(model.Id);
        }
        catch (Exception ex)
        {
            Debug.WriteLine(ex);
        }
        _objects.Remove(model);
        if (_objectViews.Remove(model, out var view)) ObjectLayer.Children.Remove(view);
        if (ReferenceEquals(_selectedObject, model)) _selectedObject = null;
        QueueDocumentWidthUpdate();
        ScheduleSave(false);
    }

    private bool RestoreLastDeletedObject()
    {
        if (_lastDeletedObject is not { } snapshot) return false;

        var item = CloneObject(snapshot);
        item.Id = 0;
        item.NoteId = _note.Id;
        _objects.Add(item);
        AddObjectView(item);
        try
        {
            _database.InsertNoteObject(item);
            _lastDeletedObject = null;
            SelectObject(item);
            QueueDocumentWidthUpdate();
            ScheduleSave(false);
            return true;
        }
        catch (Exception ex)
        {
            Debug.WriteLine(ex);
            _objects.Remove(item);
            if (_objectViews.Remove(item, out var view)) ObjectLayer.Children.Remove(view);
            return false;
        }
    }

    private Point ObjectOrigin(Point? requested, double width)
    {
        var point = requested ?? new Point(Editor.HorizontalOffset + 60, Editor.VerticalOffset + 60);
        var origin = new Point(Math.Max(0, point.X), Math.Max(0, point.Y));
        // Keep a freshly inserted object inside the visible part of the note.
        var right = Editor.HorizontalOffset + Math.Max(140, Editor.ViewportWidth - 12);
        if (width > 0 && origin.X + width > right) origin.X = Math.Max(0, right - width);
        return origin;
    }

    private NoteObject AddImageObject(BitmapSource bitmap, Point? requested = null)
    {
        var width = Math.Min(bitmap.PixelWidth, 320);
        var height = bitmap.PixelWidth > 0
            ? Math.Max(24, width * bitmap.PixelHeight / (double)bitmap.PixelWidth)
            : 180;
        var origin = ObjectOrigin(requested, Math.Max(40, width));
        var model = new NoteObject
        {
            NoteId = _note.Id,
            Kind = "image",
            X = origin.X,
            Y = origin.Y,
            Width = Math.Max(40, width),
            Height = Math.Max(30, height),
            Z = 100 + _objects.Count,
            Data = ImageLoader.EncodePng(bitmap),
        };

        try
        {
            _database.InsertNoteObject(model);
        }
        catch (Exception ex)
        {
            Debug.WriteLine(ex);
        }
        _objects.Add(model);
        AddObjectView(model);
        SelectObject(model);
        ScheduleSave(true);
        return model;
    }

    private NoteObject AddTableObject(int rows, int columns, Point? requested = null)
    {
        var table = TableModel.Create(rows, columns);
        var origin = ObjectOrigin(requested, table.TotalWidth() + 22);
        var model = new NoteObject
        {
            NoteId = _note.Id,
            Kind = "table",
            X = origin.X,
            Y = origin.Y,
            Width = table.TotalWidth() + 20,
            Height = table.TotalHeight() + 20,
            Z = 100 + _objects.Count,
            Payload = table.ToJson(),
        };

        try
        {
            _database.InsertNoteObject(model);
        }
        catch (Exception ex)
        {
            Debug.WriteLine(ex);
        }
        _objects.Add(model);
        AddObjectView(model);
        SelectObject(model);
        ScheduleSave(true);
        return model;
    }

    private void InsertImageAsObject(BitmapSource bitmap)
    {
        Point point;
        try
        {
            var rect = Editor.CaretPosition.GetCharacterRect(LogicalDirection.Forward);
            point = new Point(rect.Left + Editor.HorizontalOffset, rect.Top + Editor.VerticalOffset);
        }
        catch
        {
            point = new Point(Editor.HorizontalOffset + 40, Editor.VerticalOffset + 40);
        }
        AddImageObject(bitmap, point);
    }

    private void Editor_ScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        ObjectOffset.X = -Editor.HorizontalOffset;
        ObjectOffset.Y = -Editor.VerticalOffset;
        QueueGradientTextContrast();
    }

    /// <summary>
    /// Pictures saved inside the text flow by older builds lose their fixed position
    /// on every reflow, so they become floating objects the first time the note opens.
    /// </summary>
    private void MigrateInlineImages()
    {
        if (_note.Id <= 0) return;
        try
        {
            var images = RichTextHelper.EnumerateImages(Editor.Document).ToList();
            if (images.Count == 0) return;

            var migrated = new List<NoteObject>();
            var migratedFrom = new List<Image>();
            foreach (var image in images)
            {
                var source = RichTextHelper.GetFullResolution(image);
                if (source is null) continue;
                Point origin;
                try
                {
                    origin = image.TransformToAncestor(Editor).Transform(new Point(0, 0));
                }
                catch
                {
                    continue;
                }

                var model = new NoteObject
                {
                    NoteId = _note.Id,
                    Kind = "image",
                    X = Math.Max(0, origin.X + Editor.HorizontalOffset),
                    Y = Math.Max(0, origin.Y + Editor.VerticalOffset),
                    Width = Math.Max(40, image.ActualWidth > 0 ? image.ActualWidth : 240),
                    Height = Math.Max(30, image.ActualHeight > 0 ? image.ActualHeight : 180),
                    Z = 100 + _objects.Count + migrated.Count,
                    Data = ImageLoader.EncodePng(source),
                };
                _database.InsertNoteObject(model);
                migrated.Add(model);
                migratedFrom.Add(image);
            }

            if (migrated.Count == 0) return;
            // Only the pictures that really became objects may leave the document.
            foreach (var image in migratedFrom) RichTextHelper.RemoveImage(image);
            foreach (var model in migrated)
            {
                _objects.Add(model);
                AddObjectView(model);
            }
            Persist(true);
        }
        catch (Exception ex)
        {
            Debug.WriteLine(ex);
        }
    }

    private void SetTitleText(string? title)
    {
        _updatingTitle = true;
        TitleBox.Text = title ?? string.Empty;
        _updatingTitle = false;
    }

    private void TitleBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_loading || _updatingTitle) return;
        _note.Title = TitleBox.Text.Trim();
        ScheduleSave(true);
    }

    private void TitleBox_GotFocus(object sender, RoutedEventArgs e)
    {
        if (!string.IsNullOrWhiteSpace(TitleBox.Text))
            TitleBox.SelectAll();
    }

    private void TitleBox_LostFocus(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        _note.Title = TitleBox.Text.Trim();
        SetTitleText(_note.Title);
        ScheduleSave(true);
    }

    private void NewNoteButton_Click(object sender, RoutedEventArgs e)
    {
        _manager.CreateNote(new Rect(Left, Top, Width, Height));
    }

    // ── 便利貼主題色：視窗內面板 ────────────────────────────────────────────
    // 以前用 PalettePopup 的 Popup，程式跑久之後會出現「點了沒反應」。
    // 控制台的主題面板早就改成視窗內覆蓋層，這裡改成同一套做法。

    private void OpenThemeSheet()
    {
        HealthMonitor.LogEvent("開啟便利貼主題色面板");
        BuildThemeSheet();
        ThemeSheet.Visibility = Visibility.Visible;
    }

    private void CloseThemeSheet() => ThemeSheet.Visibility = Visibility.Collapsed;

    private void ThemeSheet_Backdrop_Click(object sender, MouseButtonEventArgs e)
    {
        CloseThemeSheet();
        e.Handled = true;
    }

    private void ThemeSheet_Card_Click(object sender, MouseButtonEventArgs e) => e.Handled = true;

    private void ThemeSheet_Close_Click(object sender, RoutedEventArgs e) => CloseThemeSheet();

    private void BuildThemeSheet()
    {
        ThemeSwatchPanel.Children.Clear();
        var ink = TryFindResource("NoteInkBrush") as Brush ?? Brushes.Black;
        var edge = TryFindResource("NoteEdgeBrush") as Brush ?? Brushes.Gray;

        foreach (var palette in NotePalette.Items)
        {
            var brush = palette.IsGradient
                ? AppTheme.Gradient(14,
                    (palette.GradientA, 0),
                    (palette.GradientC, 0.48),
                    (palette.GradientB, 1))
                : (Brush)new SolidColorBrush(palette.Background);

            var selected = string.Equals(palette.Key, _note.Color, StringComparison.OrdinalIgnoreCase);
            var swatch = new Border
            {
                Width = 42,
                Height = 42,
                Margin = new Thickness(2),
                CornerRadius = new CornerRadius(8),
                Background = brush,
                BorderBrush = selected ? ink : edge,
                BorderThickness = new Thickness(selected ? 2.5 : 1),
                Cursor = Cursors.Hand,
                ToolTip = palette.Name,
            };

            var picked = palette;
            swatch.MouseLeftButtonDown += (_, _) =>
            {
                CloseThemeSheet();
                ApplyPaletteChoice(picked);
            };
            ThemeSwatchPanel.Children.Add(swatch);
        }
    }

    private void ApplyPaletteChoice(NotePaletteInfo palette)
    {
        if (string.Equals(_note.Color, palette.Key, StringComparison.Ordinal)) return;

        _applyingOwnColor = true;
        try
        {
            _note.Color = palette.Key;
        }
        finally
        {
            _applyingOwnColor = false;
        }

        ApplyPalette();
        // 換紙色不算「編輯內文」，所以不更新最後修改時間。
        _database.UpdateContent(_note, touchUpdatedAt: false);
        HealthMonitor.LogEvent($"便利貼主題色改為 {palette.Key}");
    }

    private void MoreButton_Click(object sender, RoutedEventArgs e)
    {
        PalettePopup.CloseOpen();
        var menu = new ContextMenu
        {
            PlacementTarget = MoreButton,
            Placement = PlacementMode.Bottom
        };

        var color = new MenuItem { Header = "主題色" };
        color.Click += (_, _) =>
        {
            // 選單關閉後再開面板，避免選單放開滑鼠的事件把面板一起關掉。
            Dispatcher.BeginInvoke(new Action(OpenThemeSheet), DispatcherPriority.Background);
        };
        menu.Items.Add(color);

        var overview = new MenuItem { Header = "畫布總覽" };
        overview.Click += (_, _) => StickyTools.App.App.Instance?.ShowConsole();
        menu.Items.Add(overview);

        var copy = new MenuItem { Header = "複製便利貼" };
        copy.Click += (_, _) => CopyThisNote();
        menu.Items.Add(copy);

        var delete = new MenuItem { Header = "刪除便利貼" };
        delete.Click += (_, _) => DeleteThisNote();
        menu.Items.Add(delete);

        menu.IsOpen = true;
    }

    private void CopyThisNote()
    {
        var clone = new Note
        {
            Title = _note.Title,
            PlainText = _note.PlainText,
            Content = _note.Content is { Length: > 0 } content ? content.ToArray() : Array.Empty<byte>(),
            HasImage = _note.HasImage,
            ThumbnailBytes = _note.ThumbnailBytes?.ToArray(),
            X = Left + 26,
            Y = Top + 26,
            Width = Width,
            Height = Height,
            Opacity = Opacity,
            Topmost = false,
            Color = _note.Color,
            ToolbarHidden = _note.ToolbarHidden,
            TabId = _note.TabId,
            CanvasX = _note.CanvasX + 26,
            CanvasY = _note.CanvasY + 26,
            CanvasWidth = _note.CanvasWidth,
            CanvasHeight = _note.CanvasHeight
        };
        _manager.AddClonedNote(clone);
        StatusText.Text = "已複製便利貼";
    }

    private void DeleteThisNote()
    {
        var result = MessageBox.Show(this,
            $"確定要刪除「{(string.IsNullOrWhiteSpace(_note.Title) ? "空白便利貼" : _note.Title)}」嗎？此動作無法復原。",
            "刪除便利貼", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No);
        if (result != MessageBoxResult.Yes) return;
        // Let the console run its delete pipeline (trash entry, undo, canvas
        // resync) instead of deleting the row here; that keeps the console card
        // and the database in lockstep.
        if (StickyTools.App.App.Instance?.Console is { } console)
        {
            console.DeleteNoteFromWindow(_note);
            return;
        }
        _manager.Delete(_note);
    }

    private void BottomFormat_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: string tag }) return;
        switch (tag)
        {
            case "Bold":
                ApplyBold();
                break;
            case "Italic":
                ApplyItalic();
                break;
            case "Underline":
                ApplyUnderline();
                break;
            case "Strike":
                ApplyStrike();
                break;
            case "Bullets":
                EditingCommands.ToggleBullets.Execute(null, Editor);
                break;
        }
        Editor.Focus();
        ScheduleSave(true);
        SyncToolbar();
    }

    // Explicit toggles instead of EditingCommands: the button state and the actual
    // character formatting must not drift apart, and a checked button has to stop
    // applying the format when it is clicked again.
    private void ApplyBold()
    {
        var bold = !RichTextHelper.IsBold(Editor);
        Editor.Selection.ApplyPropertyValue(TextElement.FontWeightProperty,
            bold ? FontWeights.Bold : FontWeights.Normal);
    }

    private void ApplyItalic()
    {
        var italic = !RichTextHelper.IsItalic(Editor);
        Editor.Selection.ApplyPropertyValue(TextElement.FontStyleProperty,
            italic ? FontStyles.Italic : FontStyles.Normal);
    }

    private void ApplyUnderline()
    {
        var current = Editor.Selection.GetPropertyValue(Inline.TextDecorationsProperty);
        var decorations = current is TextDecorationCollection collection
            ? collection.ToList()
            : new List<TextDecoration>();
        var had = decorations.Any(d => d.Location == TextDecorationLocation.Underline);
        decorations = decorations.Where(d => d.Location != TextDecorationLocation.Underline).ToList();
        if (!had)
            decorations.Add(new TextDecoration
            {
                Location = TextDecorationLocation.Underline,
                Pen = new Pen(Editor.Foreground, 1.4)
            });
        Editor.Selection.ApplyPropertyValue(Inline.TextDecorationsProperty, new TextDecorationCollection(decorations));
    }

    private void ApplyStrike()
    {
        var current = Editor.Selection.GetPropertyValue(Inline.TextDecorationsProperty);
        var decorations = current is TextDecorationCollection collection
            ? collection.ToList()
            : new List<TextDecoration>();
        var had = decorations.Any(d => d.Location == TextDecorationLocation.Strikethrough);
        decorations = decorations.Where(d => d.Location != TextDecorationLocation.Strikethrough).ToList();
        if (!had)
            decorations.Add(new TextDecoration
            {
                Location = TextDecorationLocation.Strikethrough,
                Pen = new Pen(Editor.Foreground, 1.4)
            });
        Editor.Selection.ApplyPropertyValue(Inline.TextDecorationsProperty, new TextDecorationCollection(decorations));
    }

    private double _lineSpacing = RichTextHelper.DefaultLineSpacing;

    private void LineSpacingBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            LineSpacingBox.Text = _lineSpacing.ToString("0.##", CultureInfo.InvariantCulture);
            e.Handled = true;
            return;
        }
        if (e.Key != Key.Enter) return;
        ApplyLineSpacingFromText();
        e.Handled = true;
    }

    private void LineSpacingBox_GotFocus(object sender, RoutedEventArgs e) => LineSpacingBox.SelectAll();

    private void LineSpacingDownButton_Click(object sender, RoutedEventArgs e) => ApplyLineSpacing(_lineSpacing - 0.05);

    private void LineSpacingUpButton_Click(object sender, RoutedEventArgs e) => ApplyLineSpacing(_lineSpacing + 0.05);

    private void ApplyLineSpacingFromText()
    {
        if (double.TryParse(LineSpacingBox.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) ||
            double.TryParse(LineSpacingBox.Text, NumberStyles.Float, CultureInfo.CurrentCulture, out value))
            ApplyLineSpacing(value);
        else
            LineSpacingBox.Text = _lineSpacing.ToString("0.##", CultureInfo.InvariantCulture);
    }

    private void ApplyLineSpacing(double factor)
    {
        var clamped = Math.Round(Math.Clamp(factor, 0.6, 4.0), 2);
        _lineSpacing = clamped;
        RichTextHelper.ApplyLineSpacing(Editor, clamped);
        Editor.Focus();
        ScheduleSave(true);
        SyncToolbar();
    }

    private void YearConvert_Click(object sender, RoutedEventArgs e) => ConvertYear();

    private void TableButton_Click(object sender, RoutedEventArgs e)
    {
        TablePickerPopup.Show(TableButton, (rows, columns) =>
        {
            InsertTable(rows, columns);
        });
    }

    private bool _handlingTextChange;
    private bool _textChangedPending;
    private bool _imeComposing;
    private bool _resetFormattingAfterEnter;

    private void Editor_TextInputStart(object sender, TextCompositionEventArgs e)
    {
        _imeComposing = true;
        ImeHelper.PinToCaret(this, Editor);
    }

    private void Editor_TextInputUpdate(object sender, TextCompositionEventArgs e)
    {
        _imeComposing = true;
        // Repositions the composition/candidate window as the caret advances.
        ImeHelper.PinToCaret(this, Editor);
    }

    private void Editor_TextInput(object sender, TextCompositionEventArgs e)
    {
        _imeComposing = false;
        QueueDocumentWidthUpdate();
        Dispatcher.BeginInvoke(new Action(ResetFormattingAtEmptyParagraph),
            DispatcherPriority.Background);
    }

    private void Editor_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_loading || _handlingTextChange) return;
        Diagnostics.TextChanged++;

        // WPF raises TextChanged while the text container may still be changing.
        // Reading the document (footer text, image enumeration) in that window can
        // throw "Cannot call method when text container is changing", which is the
        // crash seen when deleting an image. Save can be scheduled immediately;
        // document reads are deferred to the dispatcher.
        _handlingTextChange = true;
        try
        {
            ScheduleSave(true);
        }
        finally
        {
            _handlingTextChange = false;
        }

        if (_textChangedPending) return;
        _textChangedPending = true;

        Dispatcher.BeginInvoke(new Action(() =>
        {
            _textChangedPending = false;
            if (_loading) return;
            try
            {
                UpdateFooter();
                QueueDocumentWidthUpdate();
                var images = RichTextHelper.EnumerateImages(Editor.Document).ToList();
                if (images.Count > 0) WireImages();
                if (_selectedImage is not null && !images.Contains(_selectedImage))
                    ClearImageSelection();
                if (_resetFormattingAfterEnter && !_imeComposing)
                {
                    _resetFormattingAfterEnter = false;
                    try { RichTextHelper.ResetCharacterFormat(Editor); }
                    catch (Exception ex) { Debug.WriteLine(ex); }
                }
                else
                {
                    ResetFormattingAtEmptyParagraph();
                }
                QueueGradientTextContrast();
            }
            catch (Exception ex)
            {
                Debug.WriteLine(ex);
            }
        }), DispatcherPriority.Background);
    }

    /// <summary>
    /// WPF leaves the caret's character formatting on the new empty paragraph after
    /// Enter. Reset it once the new paragraph exists, without intercepting Enter
    /// (which would break Microsoft IME composition).
    /// </summary>
    private void ResetFormattingAtEmptyParagraph()
    {
        if (_loading || _imeComposing || !Editor.Selection.IsEmpty) return;
        var paragraph = Editor.CaretPosition.Paragraph;
        if (paragraph is null) return;
        var text = new TextRange(paragraph.ContentStart, paragraph.ContentEnd).Text
            .Replace("\r", string.Empty, StringComparison.Ordinal)
            .Replace("\n", string.Empty, StringComparison.Ordinal)
            .Trim();
        if (text.Length != 0) return;
        try
        {
            RichTextHelper.ResetCharacterFormat(Editor);
        }
        catch (Exception ex)
        {
            Debug.WriteLine(ex);
        }
    }

    private void Editor_SelectionChanged(object sender, RoutedEventArgs e)
    {
        if (_loading || _syncingToolbar || _handlingTextChange) return;

        // While the user is dragging a selection, do no document work at all; the
        // coalesced update below runs once the mouse is released.
        if (_selectionDragging)
        {
            FormatPopup.IsOpen = false;
            _popupParagraph = null;
            return;
        }

        QueueSelectionUpdate();
    }

    private void QueueSelectionUpdate()
    {
        if (_loading) return;
        _selectionTimer.Stop();
        _selectionTimer.Start();
    }

    private void UpdateSelectionUi()
    {
        if (_loading || _selectionDragging) return;
        SyncToolbar();

        if (_selectedImage is not null || Editor.Selection.IsEmpty)
        {
            FormatPopup.IsOpen = false;
            _popupParagraph = null;
            return;
        }

        ShowFormatPopup();
    }

    private void Editor_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (!_selectionDragging) return;
        _selectionDragging = false;
        QueueSelectionUpdate();
    }

    private void ShowFormatPopup()
    {
        if (_loading || !IsActive || Editor.Selection.IsEmpty || _selectedImage is not null)
        {
            FormatPopup.IsOpen = false;
            _popupParagraph = null;
            return;
        }

        try
        {
            var paragraph = Editor.Selection.Start.Paragraph;
            var wasOpen = FormatPopup.IsOpen;
            _selectedFontSize = Math.Clamp(RichTextHelper.GetFontSize(Editor), 6, 160);
            if (!wasOpen)
                FontSizeBox.Text = _selectedFontSize.ToString("0.#", CultureInfo.InvariantCulture);

            // Re-positioning an already open popup on every selection change forces a
            // full popup layout pass. Only move it when the paragraph changes.
            if (!wasOpen || !ReferenceEquals(paragraph, _popupParagraph))
            {
                var rect = Editor.Selection.Start.GetCharacterRect(LogicalDirection.Forward);
                const double width = 340.0;
                var left = Math.Max(0, Math.Min(rect.Left, Math.Max(0, Editor.ActualWidth - width)));
                var top = rect.Top > 44 ? rect.Top - 40 : rect.Bottom + 6;
                FormatPopup.HorizontalOffset = left;
                FormatPopup.VerticalOffset = top;
                _popupParagraph = paragraph;
            }

            FormatPopup.IsOpen = true;
        }
        catch (Exception ex)
        {
            Debug.WriteLine(ex);
        }
    }

    private void SyncToolbar()
    {
        if (_loading || _syncingToolbar) return;
        _syncingToolbar = true;
        try
        {
            // Both toolbars mirror the formatting at the caret, like Word.
            var bold = RichTextHelper.IsBold(Editor);
            var italic = RichTextHelper.IsItalic(Editor);
            var underline = RichTextHelper.IsUnderline(Editor);
            var strike = RichTextHelper.IsStrike(Editor);
            BoldButton.IsChecked = bold;
            ItalicButton.IsChecked = italic;
            UnderlineButton.IsChecked = underline;
            BottomBoldButton.IsChecked = bold;
            BottomItalicButton.IsChecked = italic;
            BottomUnderlineButton.IsChecked = underline;
            BottomStrikeButton.IsChecked = strike;

            var size = Math.Clamp(RichTextHelper.GetFontSize(Editor), 6, 160);
            _selectedFontSize = size;
            // Do not overwrite a number the user is currently typing.
            if (!FontSizeBox.IsKeyboardFocusWithin)
                FontSizeBox.Text = size.ToString("0.#", CultureInfo.InvariantCulture);

            _lineSpacing = RichTextHelper.GetLineSpacing(Editor);
            if (!LineSpacingBox.IsKeyboardFocusWithin)
                LineSpacingBox.Text = _lineSpacing.ToString("0.##", CultureInfo.InvariantCulture);
        }
        finally
        {
            _syncingToolbar = false;
        }
    }

    private void FontSizeDownButton_Click(object sender, RoutedEventArgs e) => StepFontSize(-1);

    private void FontSizeUpButton_Click(object sender, RoutedEventArgs e) => StepFontSize(1);

    private void StepFontSize(int direction)
    {
        // Always step from the size captured when the popup opened (or last applied).
        // Reading the TextBox here is fragile because clicking the button may move
        // focus and the text can be empty/partially selected.
        ApplyFontSize(_selectedFontSize + direction);
    }

    private void FontSizeBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            FontSizeBox.Text = _selectedFontSize.ToString("0.#", CultureInfo.InvariantCulture);
            e.Handled = true;
            return;
        }
        if (e.Key != Key.Enter) return;
        ApplyFontSizeFromText();
        e.Handled = true;
    }

    private void FontSizeBox_GotFocus(object sender, RoutedEventArgs e)
    {
        FontSizeBox.SelectAll();
    }

    private void ApplyFontSizeFromText()
    {
        if (double.TryParse(FontSizeBox.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var size) ||
            double.TryParse(FontSizeBox.Text, NumberStyles.Float, CultureInfo.CurrentCulture, out size))
        {
            ApplyFontSize(size);
        }
        else
        {
            FontSizeBox.Text = _selectedFontSize.ToString("0.#", CultureInfo.InvariantCulture);
        }
    }

    private void ApplyFontSize(double size)
    {
        var clamped = Math.Clamp(size, 6, 160);
        _selectedFontSize = clamped;
        RichTextHelper.ApplyFontSize(Editor, clamped);
        Editor.Focus();
        ScheduleSave(true);
        SyncToolbar();
        if (!FontSizeBox.IsKeyboardFocusWithin)
            FontSizeBox.Text = clamped.ToString("0.#", CultureInfo.InvariantCulture);
    }

    private void BoldButton_Click(object sender, RoutedEventArgs e)
    {
        EditingCommands.ToggleBold.Execute(null, Editor);
        Editor.Focus();
        ScheduleSave(true);
        SyncToolbar();
    }

    private void ItalicButton_Click(object sender, RoutedEventArgs e)
    {
        EditingCommands.ToggleItalic.Execute(null, Editor);
        Editor.Focus();
        ScheduleSave(true);
        SyncToolbar();
    }

    private void UnderlineButton_Click(object sender, RoutedEventArgs e)
    {
        EditingCommands.ToggleUnderline.Execute(null, Editor);
        Editor.Focus();
        ScheduleSave(true);
        SyncToolbar();
    }

    private void StrikeButton_Click(object sender, RoutedEventArgs e)
    {
        ToggleStrike();
        Editor.Focus();
        ScheduleSave(true);
        SyncToolbar();
    }

    private void ToggleStrike()
    {
        if (Editor.Selection.IsEmpty) return;
        var current = Editor.Selection.GetPropertyValue(Inline.TextDecorationsProperty);
        var decorations = current is TextDecorationCollection collection
            ? collection.ToList()
            : new List<TextDecoration>();
        var hasStrike = decorations.Any(d => d.Location == TextDecorationLocation.Strikethrough);
        if (hasStrike)
        {
            decorations = decorations.Where(d => d.Location != TextDecorationLocation.Strikethrough).ToList();
        }
        else
        {
            decorations.Add(new TextDecoration
            {
                Location = TextDecorationLocation.Strikethrough,
                Pen = new Pen(Editor.Foreground, 1.4)
            });
        }

        Editor.Selection.ApplyPropertyValue(Inline.TextDecorationsProperty, new TextDecorationCollection(decorations));
    }

    private void TextColor_Click(object sender, RoutedEventArgs e)
    {
        PalettePopup.Show(TextColorButton, PalettePopup.ContentColors, color =>
        {
            RichTextHelper.ApplyForeground(Editor, new SolidColorBrush(color));
            Editor.Focus();
            ScheduleSave(true);
        });
    }

    private void AddColorItem(ItemsControl menu, string name, Color color)
    {
        var swatch = new Border
        {
            Width = 14,
            Height = 14,
            CornerRadius = new CornerRadius(3),
            Background = new SolidColorBrush(color),
            BorderBrush = Brushes.Black,
            BorderThickness = new Thickness(0.4)
        };
        var panel = new StackPanel { Orientation = Orientation.Horizontal };
        panel.Children.Add(swatch);
        panel.Children.Add(new TextBlock { Text = name, Margin = new Thickness(8, 0, 0, 0) });
        var item = new MenuItem { Header = panel };
        item.Click += (_, _) =>
        {
            RichTextHelper.ApplyForeground(Editor, new SolidColorBrush(color));
            Editor.Focus();
            ScheduleSave(true);
        };
        menu.Items.Add(item);
    }

    private void Highlight_Click(object sender, RoutedEventArgs e)
    {
        PalettePopup.Show(HighlightButton, PalettePopup.HighlightColors, color =>
        {
            RichTextHelper.ApplyBackground(Editor, new SolidColorBrush(color));
            Editor.Focus();
            ScheduleSave(true);
        }, includeNone: true);
    }

    private void AddHighlightItem(ItemsControl menu, string name, Color? color)
    {
        var swatch = new Border
        {
            Width = 14,
            Height = 14,
            CornerRadius = new CornerRadius(3),
            Background = color is { } value ? new SolidColorBrush(value) : Brushes.White,
            BorderBrush = color is null ? (Brush)FindResource("InkMutedBrush") : Brushes.Black,
            BorderThickness = new Thickness(color is null ? 0.8 : 0.4)
        };
        var swatchHost = new Grid { Width = 14, Height = 14 };
        swatchHost.Children.Add(swatch);
        if (color is null)
        {
            swatchHost.Children.Add(new TextBlock
            {
                Text = "×",
                FontSize = 10,
                Foreground = (Brush)FindResource("InkMutedBrush"),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            });
        }

        var panel = new StackPanel { Orientation = Orientation.Horizontal };
        panel.Children.Add(swatchHost);
        panel.Children.Add(new TextBlock { Text = name, Margin = new Thickness(8, 0, 0, 0) });
        var item = new MenuItem { Header = panel };
        item.Click += (_, _) =>
        {
            RichTextHelper.ApplyBackground(Editor, color is { } value ? new SolidColorBrush(value) : null);
            Editor.Focus();
            ScheduleSave(true);
        };
        menu.Items.Add(item);
    }

    private void ClearFormattingButton_Click(object sender, RoutedEventArgs e)
    {
        RichTextHelper.ClearFormatting(Editor);
        Editor.Focus();
        ScheduleSave(true);
        SyncToolbar();
    }

    private ContextMenu BuildEditorMenu()
    {
        var menu = new ContextMenu();
        menu.Items.Add(new MenuItem { Header = "全選", Command = ApplicationCommands.SelectAll, CommandTarget = Editor });
        var cut = new MenuItem { Header = "剪下" };
        cut.Click += (_, _) => CopySelection(true);
        menu.Items.Add(cut);
        var copy = new MenuItem { Header = "複製" };
        copy.Click += (_, _) => CopySelection(false);
        menu.Items.Add(copy);
        var paste = new MenuItem { Header = "貼上" };
        paste.Click += (_, _) => PasteFromClipboard();
        menu.Items.Add(paste);
        var pastePlain = new MenuItem { Header = "貼上純文字" };
        pastePlain.Click += (_, _) => PastePlainText();
        menu.Items.Add(pastePlain);
        menu.Items.Add(new Separator());

        var image = new MenuItem { Header = "插入圖片…" };
        image.Click += (_, _) => InsertImage();
        menu.Items.Add(image);

        var time = new MenuItem { Header = "插入當前時間" };
        time.Click += (_, _) => InsertTime();
        menu.Items.Add(time);

        var year = new MenuItem { Header = "民國／西元轉換" };
        year.Click += (_, _) => ConvertYear();
        menu.Items.Add(year);

        var context = GetTableContext();
        if (context is { } tableContext)
        {
            menu.Items.Add(new Separator());
            var tableMenu = new MenuItem { Header = "表格" };
            var addRow = new MenuItem { Header = "新增列（下方）" };
            addRow.Click += (_, _) => AddTableRow(tableContext.Table, tableContext.Row);
            tableMenu.Items.Add(addRow);
            var deleteRow = new MenuItem { Header = "刪除目前列" };
            deleteRow.Click += (_, _) => DeleteTableRow(tableContext.Table, tableContext.Row);
            tableMenu.Items.Add(deleteRow);
            var addColumn = new MenuItem { Header = "新增欄（右側）" };
            addColumn.Click += (_, _) => AddTableColumn(tableContext.Table, tableContext.Cell);
            tableMenu.Items.Add(addColumn);
            var deleteColumn = new MenuItem { Header = "刪除目前欄" };
            deleteColumn.Click += (_, _) => DeleteTableColumn(tableContext.Table, tableContext.Cell);
            tableMenu.Items.Add(deleteColumn);
            tableMenu.Items.Add(new Separator());
            var distribute = new MenuItem { Header = "平均分配欄寬" };
            distribute.Click += (_, _) => DistributeColumns(tableContext.Table);
            tableMenu.Items.Add(distribute);
            var moveUp = new MenuItem { Header = "表格上移" };
            moveUp.Click += (_, _) => MoveTable(tableContext.Table, -1);
            tableMenu.Items.Add(moveUp);
            var moveDown = new MenuItem { Header = "表格下移" };
            moveDown.Click += (_, _) => MoveTable(tableContext.Table, 1);
            tableMenu.Items.Add(moveDown);
            menu.Items.Add(tableMenu);
        }

        return menu;
    }

    private (Table Table, TableRow Row, TableCell Cell)? GetTableContext()
    {
        var paragraph = Editor.CaretPosition.Paragraph;
        if (paragraph is null) return null;
        var cell = FindAncestor<TableCell>(paragraph);
        var row = cell is null ? null : FindAncestor<TableRow>(cell);
        var table = row is null ? null : FindAncestor<Table>(row);
        if (cell is null || row is null || table is null) return null;
        return (table, row, cell);
    }

    private TableCell NewTableCell() => new(new Paragraph())
    {
        Padding = new Thickness(4, 2, 4, 2),
        BorderBrush = Brushes.Black,
        BorderThickness = new Thickness(1),
    };

    private void AddTableRow(Table table, TableRow current)
    {
        var row = new TableRow();
        for (var i = 0; i < Math.Max(1, table.Columns.Count); i++)
            row.Cells.Add(NewTableCell());
        if (current.Parent is TableRowGroup group)
            group.Rows.Insert(Math.Min(group.Rows.IndexOf(current) + 1, group.Rows.Count), row);
        Editor.Focus();
        ScheduleSave(true);
    }

    private void DeleteTableRow(Table table, TableRow row)
    {
        if (row.Parent is not TableRowGroup group || group.Rows.Count <= 1) return;
        group.Rows.Remove(row);
        Editor.Focus();
        ScheduleSave(true);
    }

    private void AddTableColumn(Table table, TableCell current)
    {
        var row = FindAncestor<TableRow>(current);
        if (row is null) return;
        var index = row.Cells.IndexOf(current);
        table.Columns.Add(new TableColumn { Width = new GridLength(74) });
        foreach (var tableRow in table.RowGroups.SelectMany(g => g.Rows))
            tableRow.Cells.Insert(Math.Min(index + 1, tableRow.Cells.Count), NewTableCell());
        Editor.Focus();
        ScheduleSave(true);
    }

    private void DeleteTableColumn(Table table, TableCell current)
    {
        if (table.Columns.Count <= 1) return;
        var row = FindAncestor<TableRow>(current);
        if (row is null) return;
        var index = row.Cells.IndexOf(current);
        if (index < 0) return;
        table.Columns.RemoveAt(Math.Min(index, table.Columns.Count - 1));
        foreach (var tableRow in table.RowGroups.SelectMany(g => g.Rows))
            if (index < tableRow.Cells.Count) tableRow.Cells.RemoveAt(index);
        Editor.Focus();
        ScheduleSave(true);
    }

    /// <summary>Turns every column into the same width, like Word's distribute columns.</summary>
    private void DistributeColumns(Table table)
    {
        var count = table.Columns.Count;
        if (count == 0) return;
        var available = Math.Max(200, Editor.ActualWidth - 46);
        var width = Math.Max(38, Math.Floor(available / count));
        for (var i = 0; i < count; i++)
            table.Columns[i].Width = new GridLength(width);
        Editor.Focus();
        ScheduleSave(true);
    }

    /// <summary>A FlowDocument lays blocks out in order, so a table moves by swapping
    /// it with its neighbour block instead of being positioned freely.</summary>
    private void MoveTable(Table table, int delta)
    {
        var blocks = table.SiblingBlocks;
        if (blocks is null || delta == 0) return;
        var list = blocks.ToList();
        var index = list.IndexOf(table);
        var target = index + delta;
        if (index < 0 || target < 0 || target >= list.Count) return;

        var anchor = list[target];
        blocks.Remove(table);
        if (delta > 0) blocks.InsertAfter(anchor, table);
        else blocks.InsertBefore(anchor, table);
        Editor.Focus();
        ScheduleSave(true);
    }

    private ColumnBoundary? FindColumnBoundary(Point point)
    {
        try
        {
            var position = Editor.GetPositionFromPoint(point, true);
            var paragraph = position?.Paragraph;
            if (paragraph is null) return null;
            var cell = FindAncestor<TableCell>(paragraph);
            var row = cell is null ? null : FindAncestor<TableRow>(cell);
            var table = row is null ? null : FindAncestor<Table>(row);
            if (cell is null || row is null || table is null) return null;
            if (row.Cells.Count < 2) return null;

            for (var i = 1; i < row.Cells.Count; i++)
            {
                var start = row.Cells[i].Blocks.FirstBlock?.ContentStart;
                if (start is null) continue;
                var rect = start.GetCharacterRect(LogicalDirection.Forward);
                if (Math.Abs(point.X - rect.Left) <= 5)
                    return new ColumnBoundary(table, i, rect.Left);
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine(ex);
        }
        return null;
    }

    private readonly record struct ColumnBoundary(Table Table, int Index, double X);

    private ColumnBoundary? _columnBoundary;
    private double _columnStartX;
    private double _columnLeftWidth;
    private double _columnRightWidth;

    private void Editor_PreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (_columnBoundary is { } active && e.LeftButton == MouseButtonState.Pressed)
        {
            var point = e.GetPosition(Editor);
            var delta = point.X - _columnStartX;
            var index = active.Index;
            if (index <= 0 || index >= active.Table.Columns.Count) return;
            active.Table.Columns[index - 1].Width = new GridLength(Math.Max(30, _columnLeftWidth + delta));
            active.Table.Columns[index].Width = new GridLength(Math.Max(30, _columnRightWidth - delta));
            e.Handled = true;
            return;
        }

        if (e.LeftButton == MouseButtonState.Pressed) return;
        var boundary = FindColumnBoundary(e.GetPosition(Editor));
        Mouse.OverrideCursor = boundary is null ? null : Cursors.SizeWE;
    }

    private bool TryBeginColumnResize(Point point)
    {
        var boundary = FindColumnBoundary(point);
        if (boundary is not { } hit) return false;
        var index = hit.Index;
        if (index <= 0 || index >= hit.Table.Columns.Count) return false;

        _columnBoundary = hit;
        _columnStartX = point.X;
        _columnLeftWidth = hit.Table.Columns[index - 1].Width.Value;
        _columnRightWidth = hit.Table.Columns[index].Width.Value;
        if (double.IsNaN(_columnLeftWidth) || _columnLeftWidth <= 0) _columnLeftWidth = 74;
        if (double.IsNaN(_columnRightWidth) || _columnRightWidth <= 0) _columnRightWidth = 74;
        Editor.CaptureMouse();
        return true;
    }

    private void AddAlignmentItem(MenuItem parent, string header, TextAlignment alignment)
    {
        var item = new MenuItem { Header = header };
        item.Click += (_, _) =>
        {
            RichTextHelper.ApplyAlignment(Editor, alignment);
            Editor.Focus();
            ScheduleSave(true);
        };
        parent.Items.Add(item);
    }

    private void InsertImage()
    {
        var dialog = new OpenFileDialog
        {
            Title = "插入圖片",
            Filter = "圖片檔案|*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.webp;*.tif;*.tiff;*.ico|所有檔案|*.*",
            Multiselect = true
        };
        if (dialog.ShowDialog(this) != true) return;
        var inserted = false;
        foreach (var file in dialog.FileNames)
        {
            var image = ImageLoader.LoadBitmap(file);
            if (image is null) continue;
            InsertImageAsObject(image);
            inserted = true;
        }
        if (inserted) ScheduleSave(true);
    }

    private void PasteImage()
    {
        var image = ImageLoader.TryGetClipboardImage();
        if (image is null) return;
        InsertImageAsObject(image);
    }

    /// <summary>Text pastes go through the editor; image payloads become objects.</summary>
    private void PasteFromClipboard()
    {
        var image = ImageLoader.TryGetClipboardImage();
        if (image is not null)
        {
            InsertImageAsObject(image);
            ScheduleSave(true);
            return;
        }
        ApplicationCommands.Paste.Execute(null, Editor);
    }

    /// <summary>
    /// Rich text is the default paste path. This command deliberately uses only the
    /// Unicode payload so Word/web formatting never enters the note.
    /// </summary>
    private void PastePlainText()
    {
        try
        {
            var text = Clipboard.GetText(TextDataFormat.UnicodeText);
            if (string.IsNullOrEmpty(text)) return;
            RichTextHelper.InsertPlainText(Editor, text);
            Editor.Focus();
            ScheduleSave(true);
        }
        catch (Exception ex)
        {
            Debug.WriteLine(ex);
        }
    }

    /// <summary>
    /// Copies only the selection as RTF + plain text. The stock RichTextBox copy
    /// serializes a full XamlPackage, which is the source of the multi-second
    /// stutter on otherwise small selections.
    /// </summary>
    private void CopySelection(bool cut)
    {
        if (Editor.Selection.IsEmpty) return;
        var start = Editor.Selection.Start;
        var end = Editor.Selection.End;
        var range = new TextRange(start, end);
        var data = new DataObject();
        var text = range.Text.Replace("\uFFFC", string.Empty);
        try
        {
            data.SetData(DataFormats.UnicodeText, text);
            data.SetData(DataFormats.Text, text);
            using var stream = new MemoryStream();
            range.Save(stream, DataFormats.Rtf);
            data.SetData(DataFormats.Rtf, Encoding.UTF8.GetString(stream.ToArray()));
        }
        catch (Exception ex)
        {
            Debug.WriteLine(ex);
        }

        var copied = false;
        for (var attempt = 0; attempt < 4; attempt++)
        {
            try
            {
                // Do not request an immediate clipboard flush. Flushing forces
                // Windows and clipboard-history tools to copy the payload again.
                Clipboard.SetDataObject(data, false);
                copied = true;
                break;
            }
            catch (Exception ex)
            {
                Debug.WriteLine(ex);
                Thread.Sleep(20);
            }
        }

        if (!copied || !cut) return;
        range.Text = string.Empty;
        ScheduleSave(true);
    }

    /// <summary>
    /// Every image paste becomes a floating NoteObject. The old path let WPF put
    /// an InlineUIContainer into the text flow, which could not be dragged like an
    /// inserted picture and could throw while being deleted from the document.
    /// </summary>
    private void Editor_Pasting(object sender, DataObjectPastingEventArgs e)
    {
        var image = ImageLoader.TryGetImage(e.DataObject);
        if (image is null)
        {
            // A dark paper must not receive black runs from Word or another note.
            Dispatcher.BeginInvoke(new Action(NormalizeDarkTextAfterPaste), DispatcherPriority.Background);
            return;
        }

        e.CancelCommand();
        Dispatcher.BeginInvoke(new Action(() =>
        {
            if (!IsVisible) return;
            InsertImageAsObject(image);
            ScheduleSave(true);
        }), DispatcherPriority.Background);
    }

    private void NormalizeDarkTextAfterPaste()
    {
        var palette = NotePalette.Get(_note.Color);
        if (!NotePalette.IsDark(palette)) return;
        try
        {
            RichTextHelper.NormalizeTextColors(Editor.Document, palette.Ink, true,
                PalettePopup.ContentColors);
        }
        catch (Exception ex)
        {
            Debug.WriteLine(ex);
        }
    }

    private void ConvertYear()
    {
        if (Editor.Selection.IsEmpty)
        {
            StatusText.Text = "請先選取要轉換的年份";
            return;
        }

        var selected = Editor.Selection.Text;
        var converted = YearConverter.Convert(selected);
        if (string.Equals(selected, converted, StringComparison.Ordinal))
        {
            StatusText.Text = "選取文字中沒有可轉換的年份";
            return;
        }

        Editor.Selection.Text = converted;
        ScheduleSave(true);
        StatusText.Text = "已轉換年份";
    }

    private void InsertTime()
    {
        var stamp = DateTime.Now.ToString("yyyy/MM/dd HH:mm");
        if (!Editor.Selection.IsEmpty) Editor.Selection.Text = stamp;
        else Editor.CaretPosition.InsertTextInRun(stamp);
        Editor.Focus();
        ScheduleSave(true);
    }

    private void InsertTable(int rows, int columns)
    {
        rows = Math.Clamp(rows, 1, 40);
        columns = Math.Clamp(columns, 1, 20);
        AddTableObject(rows, columns);
    }

    private ImageResizeAdorner? _imageAdorner;
    private AdornerLayer? _imageAdornerLayer;
    private Image? _selectedImage;

    private Image? _resizingImage;
    private int _resizeCorner;
    private Point _resizeStartPoint;
    private double _resizeStartWidth;
    private double _resizeStartHeight;

    // RichTextBox swallows mouse input before the adorner Thumbs can start a drag,
    // so resizing and moving are driven from the window tunnel instead.
    private Image? _movingImage;
    private Point _moveStart;
    private bool _movedImage;

    private void Window_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left) return;
        var point = e.GetPosition(this);

        if (_selectedImage is not null && TryBeginImageResize(point))
        {
            e.Handled = true;
            return;
        }

        var image = ImageUnder(point);
        if (image is null) return;
        SelectImage(image);
        BeginInteraction();
        _movingImage = image;
        _moveStart = point;
        _movedImage = false;
        CaptureMouse();
        e.Handled = true;
    }

    private Image? ImageUnder(Point windowPoint)
    {
        try
        {
            var editorPoint = Editor.PointFromScreen(PointToScreen(windowPoint));
            if (editorPoint.X < 0 || editorPoint.Y < 0 ||
                editorPoint.X > Editor.ActualWidth || editorPoint.Y > Editor.ActualHeight)
                return null;
            var hit = VisualTreeHelper.HitTest(Editor, editorPoint)?.VisualHit;
            return FindAncestor<Image>(hit);
        }
        catch
        {
            return null;
        }
    }

    private bool TryGetImageBounds(Image image, out Rect bounds)
    {
        bounds = Rect.Empty;
        try
        {
            var origin = image.TransformToAncestor(this).Transform(new Point(0, 0));
            if (image.ActualWidth <= 0 || image.ActualHeight <= 0) return false;
            bounds = new Rect(origin.X, origin.Y, image.ActualWidth, image.ActualHeight);
            return true;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>0-3 corners, 4 west, 5 east, 6 north, 7 south, -1 inside the image.</summary>
    private static int ImageZoneAt(Rect bounds, Point point)
    {
        const double hit = 16;
        var withinX = point.X >= bounds.Left - hit && point.X <= bounds.Right + hit;
        var withinY = point.Y >= bounds.Top - hit && point.Y <= bounds.Bottom + hit;
        if (!withinX || !withinY) return -1;
        var nearLeft = Math.Abs(point.X - bounds.Left) <= hit;
        var nearRight = Math.Abs(point.X - bounds.Right) <= hit;
        var nearTop = Math.Abs(point.Y - bounds.Top) <= hit;
        var nearBottom = Math.Abs(point.Y - bounds.Bottom) <= hit;

        if (nearLeft && nearTop) return 0;
        if (nearRight && nearTop) return 1;
        if (nearLeft && nearBottom) return 2;
        if (nearRight && nearBottom) return 3;
        if (nearLeft) return 4;
        if (nearRight) return 5;
        if (nearTop) return 6;
        if (nearBottom) return 7;
        return -1;
    }

    private bool TryBeginImageResize(Point point)
    {
        var image = _selectedImage;
        if (image is null || !TryGetImageBounds(image, out var bounds)) return false;
        var zone = ImageZoneAt(bounds, point);
        if (zone < 0) return false;

        BeginInteraction();
        _resizingImage = image;
        _resizeCorner = zone;
        _resizeStartPoint = point;
        _resizeStartWidth = bounds.Width;
        _resizeStartHeight = bounds.Height;
        CaptureMouse();
        return true;
    }

    private void Window_PreviewMouseMove(object sender, MouseEventArgs e)
    {
        var point = e.GetPosition(this);

        if (_resizingImage is not null && e.LeftButton == MouseButtonState.Pressed)
        {
            ResizeSelectedImage(point);
            e.Handled = true;
            return;
        }

        if (_movingImage is not null && e.LeftButton == MouseButtonState.Pressed)
        {
            if (!_movedImage && (point - _moveStart).Length < 8) return;
            _movedImage = true;
            e.Handled = true;
        }
    }

    private void ResizeSelectedImage(Point point)
    {
        var image = _resizingImage;
        if (image is null) return;
        var dx = point.X - _resizeStartPoint.X;
        var dy = point.Y - _resizeStartPoint.Y;
        var width = _resizeStartWidth;
        var height = _resizeStartHeight;

        switch (_resizeCorner)
        {
            case 0: width -= dx; height -= dy; break;
            case 1: width += dx; height -= dy; break;
            case 2: width -= dx; height += dy; break;
            case 3: width += dx; height += dy; break;
            case 4: width -= dx; break;
            case 5: width += dx; break;
            case 6: height -= dy; break;
            case 7: height += dy; break;
        }

        image.Stretch = Stretch.Fill;
        image.Width = Math.Max(24, width);
        image.Height = Math.Max(24, height);
        // One arrange pass per frame; Update() would force the whole window layout.
        _imageAdorner?.InvalidateArrange();
    }

    private void Window_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (_selectionDragging)
        {
            _selectionDragging = false;
            QueueSelectionUpdate();
        }

        if (_columnBoundary is not null)
        {
            _columnBoundary = null;
            if (Editor.IsMouseCaptured) Editor.ReleaseMouseCapture();
            Mouse.OverrideCursor = null;
            ScheduleSave(true);
            e.Handled = true;
            return;
        }

        if (_resizingImage is not null)
        {
            _resizingImage = null;
            ReleaseMouseCapture();
            EndInteraction();
            ScheduleSave(true);
            _imageAdorner?.InvalidateArrange();
            Editor.Focus();
            e.Handled = true;
            return;
        }

        if (_movingImage is null) return;
        var image = _movingImage;
        var moved = _movedImage;
        _movingImage = null;
        _movedImage = false;
        ReleaseMouseCapture();
        EndInteraction();
        if (moved) MoveImageTo(image, e.GetPosition(this));
        e.Handled = true;
    }

    /// <summary>
    /// Moves the picture to the drop position inside the note. A FlowDocument lays
    /// inline content out itself, so "anywhere" means the paragraph under the cursor.
    /// </summary>
    private void MoveImageTo(Image image, Point windowPoint)
    {
        try
        {
            var editorPoint = Editor.PointFromScreen(PointToScreen(windowPoint));
            var pointer = Editor.GetPositionFromPoint(editorPoint, true);
            var target = pointer?.Paragraph;
            if (pointer is null || target is null) return;
            if (image.Parent is not InlineUIContainer container) return;
            if (ReferenceEquals(FindAncestor<Paragraph>(container), target)) return;

            Dispatcher.BeginInvoke(new Action(() =>
            {
                try
                {
                    switch (container.Parent)
                    {
                        case Paragraph parent:
                            parent.Inlines.Remove(container);
                            break;
                        case Span span:
                            span.Inlines.Remove(container);
                            break;
                        default:
                            return;
                    }

                    var next = pointer.GetAdjacentElement(LogicalDirection.Forward) as Inline;
                    if (next is not null) target.Inlines.InsertBefore(next, container);
                    else target.Inlines.Add(container);

                    ScheduleSave(true);
                    Dispatcher.BeginInvoke(new Action(() => _imageAdorner?.InvalidateArrange()),
                        DispatcherPriority.Background);
                }
                catch (Exception ex)
                {
                    Debug.WriteLine(ex);
                }
            }), DispatcherPriority.Background);
        }
        catch (Exception ex)
        {
            Debug.WriteLine(ex);
        }
    }

    private bool _interacting;

    public bool IsInteracting => _interacting;

    private bool _hadRootEffect;

    /// <summary>
    /// Tells the note window that a continuous drag/resize started somewhere (window
    /// edge, corner grip or image handle). While it runs, the drop shadow and the
    /// debounced background save are suspended, then both are restored on release.
    /// Text layout is kept as-is; when the save finally runs, RichText's own
    /// incremental keyboard path (OnTextChanged) rewraps only the changed area.
    /// </summary>
    public void BeginInteraction()
    {
        if (_interacting) return;
        _interacting = true;
        // Every frame of a resize re-renders the shadow over the whole window.
        _hadRootEffect = RootBorder.Effect is not null;
        if (_hadRootEffect) RootBorder.Effect = null;
        _saveTimer.Stop();
    }

    public void EndInteraction()
    {
        if (!_interacting) return;
        _interacting = false;
        if (_hadRootEffect)
            RootBorder.Effect = (Effect)FindResource("RootShadowEffect");
        _hadRootEffect = false;
        ScheduleSave(false);
    }

    private void Editor_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        // The resize handles live in an adorner above the editor. Do not clear the
        // image selection or mark the event handled when the click is on a handle,
        // otherwise the Thumb never receives its drag.
        if (FindAncestor<ImageResizeAdorner>(e.OriginalSource as DependencyObject) is not null)
            return;

        _selectionDragging = true;

        if (TryBeginColumnResize(e.GetPosition(Editor)))
        {
            e.Handled = true;
            return;
        }

        FormatPopup.IsOpen = false;
        var hit = VisualTreeHelper.HitTest(Editor, e.GetPosition(Editor))?.VisualHit;
        var image = FindAncestor<Image>(hit);
        if (image is not null)
        {
            SelectImage(image);
            e.Handled = true;
        }
        else
        {
            ClearImageSelection();
            // Clicking the text editor takes the context back from a floating
            // table; Backspace must now delete text, not the previously selected table.
            ClearObjectSelection();
        }
    }

    private void Editor_PreviewMouseRightButtonDown(object sender, MouseButtonEventArgs e)
    {
        var point = e.GetPosition(Editor);
        var hit = VisualTreeHelper.HitTest(Editor, point)?.VisualHit;
        var image = FindAncestor<Image>(hit);
        if (image is not null)
        {
            SelectImage(image);
            ShowImageMenu(image);
            e.Handled = true;
            return;
        }

        var position = Editor.GetPositionFromPoint(point, true);
        if (position is null) return;

        // Right-clicking inside the current selection must keep it so the
        // context-menu Copy command can copy the selected text. Handle the
        // right-click ourselves; letting RichTextBox process it would move the
        // caret and collapse the selection.
        var selection = Editor.Selection;
        var insideSelection = !selection.IsEmpty &&
                              selection.Start.CompareTo(position) <= 0 &&
                              selection.End.CompareTo(position) >= 0;
        if (insideSelection)
        {
            _rightClickSelectionStart = selection.Start;
            _rightClickSelectionEnd = selection.End;
            Editor.Selection.Select(selection.Start, selection.End);
        }
        else
        {
            _rightClickSelectionStart = null;
            _rightClickSelectionEnd = null;
            Editor.CaretPosition = position;
        }
        e.Handled = true;
        OpenEditorContextMenu();
    }

    private TextPointer? _rightClickSelectionStart;
    private TextPointer? _rightClickSelectionEnd;

    private void OpenEditorContextMenu()
    {
        var menu = BuildEditorMenu();
        menu.PlacementTarget = Editor;
        menu.Placement = PlacementMode.MousePoint;
        menu.Opened += (_, _) =>
        {
            if (_rightClickSelectionStart is null || _rightClickSelectionEnd is null) return;
            var start = _rightClickSelectionStart;
            var end = _rightClickSelectionEnd;
            Dispatcher.BeginInvoke(new Action(() =>
            {
                try
                {
                    if (!Editor.Selection.IsEmpty &&
                        Editor.Selection.Start.CompareTo(start) == 0 &&
                        Editor.Selection.End.CompareTo(end) == 0)
                        return;
                    Editor.Selection.Select(start, end);
                }
                catch
                {
                    // The document may have changed while the menu was opening.
                }
            }), DispatcherPriority.Background);
        };
        menu.IsOpen = true;
    }

    private void Editor_PreviewCommandExecuted(object sender, ExecutedRoutedEventArgs e)
    {
        if ((e.Command == ApplicationCommands.Copy || e.Command == ApplicationCommands.Cut) &&
            _selectedImage is null && !Editor.Selection.IsEmpty)
        {
            CopySelection(e.Command == ApplicationCommands.Cut);
            e.Handled = true;
        }
    }

    private void Editor_PreviewMouseRightButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (_rightClickSelectionStart is null || _rightClickSelectionEnd is null) return;
        e.Handled = true;
        try
        {
            Editor.Selection.Select(_rightClickSelectionStart, _rightClickSelectionEnd);
        }
        catch
        {
            // The document may have changed while the menu was open.
        }
    }

    private void Editor_ContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        // Do not let the RichTextBox replace the image menu with the text menu.
        var hit = VisualTreeHelper.HitTest(Editor, Mouse.GetPosition(Editor))?.VisualHit;
        if (FindAncestor<Image>(hit) is not null)
        {
            e.Handled = true;
            return;
        }

        // The menu content depends on whether the caret is inside a table.
        Editor.ContextMenu = BuildEditorMenu();
    }

    private void ShowImageMenu(Image image)
    {
        var menu = new ContextMenu
        {
            PlacementTarget = Editor,
            Placement = PlacementMode.MousePoint
        };

        menu.Items.Add(MakeImageMenuItem("小圖（240 px）", () => ResizeNoteImage(image, 240)));
        menu.Items.Add(MakeImageMenuItem("中圖（360 px）", () => ResizeNoteImage(image, 360)));
        menu.Items.Add(MakeImageMenuItem("大圖（480 px）", () => ResizeNoteImage(image, 480)));
        menu.Items.Add(MakeImageMenuItem("原始大小", () =>
        {
            var full = RichTextHelper.GetFullResolution(image);
            ResizeNoteImage(image, full is null ? image.Width : Math.Min(full.PixelWidth, image.ActualWidth * 2));
        }));
        menu.Items.Add(new Separator());
        menu.Items.Add(MakeImageMenuItem("移除圖片", () => RemoveImageSafe(image)));
        menu.IsOpen = true;
    }

    private static MenuItem MakeImageMenuItem(string header, Action action)
    {
        var item = new MenuItem { Header = header };
        item.Click += (_, _) => action();
        return item;
    }

    private void ResizeNoteImage(Image image, double width)
    {
        RichTextHelper.ResizeImage(image, width);
        ScheduleSave(true);
        Dispatcher.BeginInvoke(new Action(() => _imageAdorner?.InvalidateArrange()),
            DispatcherPriority.Background);
    }

    private void RemoveImageSafe(Image image)
    {
        ClearImageSelection();
        // Removing an InlineUIContainer while the text container is mutating is what
        // produced the "text container is changing" exception. Let the current input
        // event finish first, then mutate the document and save.
        Dispatcher.BeginInvoke(new Action(() =>
        {
            try
            {
                RichTextHelper.RemoveImage(image);
                ScheduleSave(true);
                UpdateFooter();
            }
            catch (Exception ex)
            {
                Debug.WriteLine(ex);
            }
            if (IsVisible) Editor.Focus();
        }), DispatcherPriority.Background);
    }

    private void SelectImage(Image image)
    {
        if (ReferenceEquals(_selectedImage, image) && _imageAdorner is not null) return;
        ClearImageSelection();
        var layer = AdornerLayer.GetAdornerLayer(image) ?? AdornerLayer.GetAdornerLayer(Editor);
        if (layer is null) return;
        _selectedImage = image;
        _imageAdornerLayer = layer;
        var accent = NotePalette.AccentBrush(_note.Color);
        _imageAdorner = new ImageResizeAdorner(image, () => ScheduleSave(true), accent);
        layer.Add(_imageAdorner);
        // Keep keyboard focus in the editor so Delete / Backspace reach the
        // image-removal handler instead of the previously active window.
        Activate();
        Editor.Focus();
    }

    private void ClearImageSelection()
    {
        if (_imageAdornerLayer is not null && _imageAdorner is not null)
            _imageAdornerLayer.Remove(_imageAdorner);
        _imageAdorner = null;
        _imageAdornerLayer = null;
        _selectedImage = null;
    }

    private static T? FindAncestor<T>(DependencyObject? current) where T : DependencyObject
    {
        while (current is not null)
        {
            if (current is T match) return match;
            current = current is Visual
                ? VisualTreeHelper.GetParent(current)
                : LogicalTreeHelper.GetParent(current);
        }
        return null;
    }

    private void Editor_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        // A selected image is handled here instead of letting RichTextBox delete the
        // InlineUIContainer directly, which can raise the text-container exception.
        if (e.Key is Key.Delete or Key.Back && _selectedImage is { } selectedImage)
        {
            RemoveImageSafe(selectedImage);
            e.Handled = true;
            return;
        }

        if (e.Key == Key.Escape && _imeComposing)
        {
            _imeComposing = false;
            return;
        }

        if (e.Key == Key.ImeProcessed) return;

        if (e.Key == Key.Enter && !_imeComposing)
            _resetFormattingAfterEnter = true;

        // Let WPF and the active IME own Enter. Intercepting it while the IME was
        // committing a candidate is what made the caret jump back to the old line.
        var ctrl = (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control;
        if (ctrl)
        {
            switch (e.Key)
            {
                case Key.B:
                    EditingCommands.ToggleBold.Execute(null, Editor);
                    e.Handled = true;
                    SyncToolbar();
                    return;
                case Key.I:
                    EditingCommands.ToggleItalic.Execute(null, Editor);
                    e.Handled = true;
                    SyncToolbar();
                    return;
                case Key.U:
                    EditingCommands.ToggleUnderline.Execute(null, Editor);
                    e.Handled = true;
                    SyncToolbar();
                    return;
                case Key.C:
                    if (_selectedImage is null && !Editor.Selection.IsEmpty)
                    {
                        CopySelection(false);
                        e.Handled = true;
                    }
                    return;
                case Key.X:
                    if (_selectedImage is null && !Editor.Selection.IsEmpty)
                    {
                        CopySelection(true);
                        e.Handled = true;
                    }
                    return;
                // Ctrl+V is handled here as well as in DataObject.Pasting: some
                // clipboard providers expose PNG only as a byte array, and the
                // direct path guarantees it becomes a floating object.
                case Key.V:
                    var image = ImageLoader.TryGetClipboardImage();
                    if (image is not null)
                    {
                        InsertImageAsObject(image);
                        e.Handled = true;
                        ScheduleSave(true);
                    }
                    return;
            }
        }

        if (e.Key == Key.Tab)
        {
            Editor.CaretPosition.InsertTextInRun("\t");
            e.Handled = true;
            ScheduleSave(true);
        }
    }

    private bool IsCaretInList()
    {
        DependencyObject? current = Editor.CaretPosition.Paragraph;
        while (current is not null)
        {
            if (current is ListItem) return true;
            current = (current as FrameworkContentElement)?.Parent
                      ?? (current as FrameworkElement)?.Parent;
        }
        return false;
    }

    private void Editor_PreviewDragOver(object sender, DragEventArgs e)
    {
        if (e.Data.GetDataPresent(DataFormats.FileDrop) || e.Data.GetDataPresent(DataFormats.Bitmap))
        {
            e.Effects = DragDropEffects.Copy;
            e.Handled = true;
        }
        else
        {
            e.Effects = DragDropEffects.None;
            e.Handled = true;
        }
    }

    private void Editor_Drop(object sender, DragEventArgs e)
    {
        var images = ImageLoader.GetDroppedImages(e.Data);
        if (images.Count == 0) return;
        var position = RichTextHelper.GetPositionFromPoint(Editor, e.GetPosition(Editor));
        if (position is not null) Editor.CaretPosition = position;
        foreach (var image in images) InsertImageAsObject(image);
        e.Handled = true;
        ScheduleSave(true);
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && ThemeSheet.Visibility == Visibility.Visible)
        {
            CloseThemeSheet();
            e.Handled = true;
            return;
        }

        var ctrl = (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control;

        if (ctrl && e.Key == Key.Z && RestoreLastDeletedObject())
        {
            e.Handled = true;
            return;
        }

        // Floating pictures use the same object selection as tables; they are not
        // the inline Image case handled by Editor_PreviewKeyDown.
        if (!ctrl && (e.Key is Key.Back or Key.Delete) &&
            _selectedObject is { IsImage: true } selectedImageObject)
        {
            RemoveObject(selectedImageObject);
            e.Handled = true;
            return;
        }

        // Deleting the table is only valid while the table itself owns focus.
        // When the user is editing or has selected note text, the Editor owns
        // focus, and Backspace must go to the text editor instead.
        if (!ctrl && (e.Key is Key.Back or Key.Delete) &&
            _selectedObject is { IsTable: true } selectedTable &&
            _objectViews.TryGetValue(selectedTable, out var selectedView))
        {
            var focused = Keyboard.FocusedElement as DependencyObject;
            var focusedBox = focused as TextBoxBase;
            var focusedTable = focused is null ? null : FindAncestor<NoteTableObject>(focused);
            if (focusedBox is null && ReferenceEquals(focusedTable, selectedView))
            {
                RemoveObject(selectedTable);
                e.Handled = true;
                return;
            }
        }

        if (!ctrl) return;
        switch (e.Key)
        {
            case Key.S:
                SaveNow();
                e.Handled = true;
                break;
            case Key.W:
                Close();
                e.Handled = true;
                break;
        }
    }
}



