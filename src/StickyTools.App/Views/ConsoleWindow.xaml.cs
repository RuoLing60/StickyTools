using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using Microsoft.Win32;
using StickyTools.App.Controls;
using StickyTools.App.Data;
using StickyTools.App.Helpers;
using StickyTools.App.Models;
using StickyTools.App.Services;

namespace StickyTools.App.Views;

/// <summary>
/// The freeform canvas console. Notes, standalone images, ink and tabs all live here.
/// </summary>
public partial class ConsoleWindow : Window
{
    private static readonly Color[] InkColors = PalettePopup.ContentColors;

    private readonly NoteWindowManager _manager;
    private readonly AppSettingsService _settings;
    private readonly NoteDatabase _database;
    private readonly TrashService _trash;
    private readonly ConsoleHistory _history = new();

    private readonly ObservableCollection<CanvasTab> _tabs = new();
    private readonly List<CanvasImage> _images = new();
    private readonly List<CanvasNoteItem> _noteItems = new();
    private readonly List<CanvasImageItem> _imageItems = new();
    private readonly HashSet<object> _selection = new();
    private readonly DispatcherTimer _stateTimer;
    private TaskCompletionSource<bool>? _confirmTcs;

    /// <summary>
    /// Monotonic z-order counter shared by every canvas tab. Selecting or dragging
    /// an object raises its Z to the next free value so the last-touched object
    /// renders above the older ones; the persisted value is kept on the model
    /// (Note.CanvasZ / CanvasImage.ZIndex) so the order survives reloads.
    /// </summary>
    private int _nextZ;

    private CanvasTab? _tab;
    private List<byte[]> _inkSteps = new();
    private int _inkIndex = -1;
    private bool _loading = true;
    private bool _shuttingDown;
    private bool _suppressSync;
    private bool _selectionMode = true;
    private string _tool = "pen";
    private ConsoleThemeSpec _defaultTheme = PalettePopup.ConsoleThemes[0];
    private ConsoleThemeSpec _theme = PalettePopup.ConsoleThemes[0];
    private Color _inkColor = PalettePopup.ContentColors[0];
    private double _inkThickness = 3;
    private bool _maximized;
    private Rect _normalBounds;
    private bool _updatingExtent;
    private bool _tabStripFocus;
    private bool _stateDirty;
    private bool _canvasItemsDirty;

    private bool _marquee;
    private Point _marqueeStart;
    private Rectangle? _marqueeRect;

    private Point _blankMenuPoint;
    private CanvasTab? _dragTab;
    private Point _tabDragStart;
    private bool _tabDragStarted;
    private Popup? _tabGhost;
    private Border? _tabGhostBorder;
    private DispatcherTimer? _tabGhostTimer;
    private bool _skipTabSwitch;
    private Border? _pressedTabBorder;
    private long _lastTabClickId = -1;
    private DateTime _lastTabClickAt = DateTime.MinValue;
    private uint _internalClipboardSequence;
    private bool _consoleContrastQueued;

    private readonly List<Border> _colorChips = new();
    private readonly List<ToggleButton> _thicknessButtons = new();

    public ConsoleWindow(NoteWindowManager manager, AppSettingsService settings, NoteDatabase database)
    {
        _loading = true;
        InitializeComponent();

        _manager = manager;
        _settings = settings;
        _database = database;
        _trash = new TrashService(database);
        _trash.PurgeExpired();

        var stored = _database.LoadSettings();
        var storedTheme = stored.TryGetValue("console.theme", out var themeHex) ? themeHex : null;
        var storedAccent = stored.TryGetValue("console.accent", out var accentHex) ? accentHex : null;
        // New values are "chrome|accent"; single colours from older builds are mapped
        // onto the closest new pair, and the migrated value is written back below.
        _defaultTheme = ConsoleThemeSpec.Parse(storedTheme)
                        ?? ConsoleThemeSpec.Parse(storedAccent)
                        ?? PalettePopup.ConsoleThemes[0];
        _theme = _defaultTheme;
        ApplyConsoleTheme();
        _database.SetSetting("console.theme", _theme.ToStorage());

        // Four corners and all four edges resize the window; the hit area follows the
        // visible rounded border (inset 10) instead of the invisible window rectangle.
        WindowResizeBehavior.SetInset(this, 10);
        WindowResizeBehavior.SetEnabled(this, true);

        CanvasScroll.PreviewMouseWheel += (_, e) =>
        {
            if (!Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)) return;
            CanvasScroll.ScrollToHorizontalOffset(CanvasScroll.HorizontalOffset - e.Delta);
            e.Handled = true;
        };

        _manager.Notes.CollectionChanged += NotesOnCollectionChanged;
        DrawSurface.Committed += (_, _) => CommitInk();

        // A command binding covers focus that is parked on an item inside the
        // ScrollViewer; Window_PreviewKeyDown also handles Delete directly.
        // TextBoxes keep their normal Delete key.
        CommandBindings.Add(new CommandBinding(
            ApplicationCommands.Delete,
            (_, _) =>
            {
                if (Keyboard.FocusedElement is TextBoxBase) return;
                DeleteSelected();
            },
            (_, e) => e.CanExecute = _selection.Count > 0 && Keyboard.FocusedElement is not TextBoxBase));

        _stateTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(900) };
        _stateTimer.Tick += (_, _) => FlushIfDirty();
        _stateTimer.Start();

        BuildColorPalette();
        BuildThicknessButtons();
        RestoreWindowState();

        foreach (var tab in _database.LoadTabs())
        {
            // Give every existing tab its own persisted copy of the default theme.
            // From here on changing one tab's colour cannot change another tab.
            if (string.IsNullOrWhiteSpace(tab.Theme))
            {
                tab.Theme = _defaultTheme.ToStorage();
                _database.UpdateTab(tab);
            }
            _tabs.Add(tab);
        }
        if (_tabs.Count == 0)
        {
            var tab = new CanvasTab { Name = "畫布 1", SortOrder = 0, Theme = _defaultTheme.ToStorage() };
            _database.InsertTab(tab);
            _tabs.Add(tab);
        }

        _loading = false;
        SetMode(true);
        SwitchTab(_tabs[0]);
    }

    public bool IsSelectionMode => _selectionMode;

    public bool IsSelected(object item) => _selection.Contains(item);

    public Canvas BaseCanvas => BaseCanvasControl;

    private void RestoreWindowState()
    {
        var settings = _settings.Current;
        Width = Math.Max(MinWidth, settings.ConsoleWidth);
        Height = Math.Max(MinHeight, settings.ConsoleHeight);
        Left = settings.ConsoleX ?? (SystemParameters.PrimaryScreenWidth - Width) / 2;
        Top = settings.ConsoleY ?? (SystemParameters.PrimaryScreenHeight - Height) / 2;

        var area = ScreenHelper.WorkAreaFor(this);
        Width = Math.Min(Width, Math.Max(MinWidth, area.Width));
        Height = Math.Min(Height, Math.Max(MinHeight, area.Height));
        var safe = ScreenHelper.Clamp(new Rect(Left, Top, Width, Height));
        Left = safe.Left;
        Top = safe.Top;

        _normalBounds = new Rect(Left, Top, Width, Height);
        OpacitySlider.Minimum = 0.3;
        OpacitySlider.Value = Math.Clamp(settings.ConsoleOpacity, 0.3, 1.0);
        Opacity = OpacitySlider.Value;
        OpacityText.Text = $"{Opacity * 100:0}%";
        PinButton.IsChecked = settings.ConsoleTopmost;
        Topmost = settings.ConsoleTopmost;
    }

    private void BuildColorPalette()
    {
        foreach (var color in InkColors)
        {
            var brush = new SolidColorBrush(color);
            var chip = new Border
            {
                Width = 24,
                Height = 24,
                Margin = new Thickness(3, 0, 3, 0),
                CornerRadius = new CornerRadius(12),
                Background = brush,
                BorderThickness = new Thickness(2),
                BorderBrush = Brushes.Transparent,
                Tag = color,
                Cursor = Cursors.Hand,
                ToolTip = PalettePopup.ToHex(color)
            };
            chip.MouseLeftButtonDown += (_, _) => SetInkColor(color);
            _colorChips.Add(chip);
            ColorPanel.Children.Add(chip);
        }

        // The first stroke used to be drawn with a colour that no chip represented.
        SetInkColor(InkColors[0]);
    }

    private void BuildThicknessButtons()
    {
        var values = new (string Label, double Width)[]
        {
            ("細", 1.8),
            ("中", 3.5),
            ("粗", 7)
        };
        foreach (var (label, width) in values)
        {
            var button = new ToggleButton
            {
                Content = label,
                Tag = width,
                Style = (Style)FindResource("ToolToggleStyle"),
                Padding = new Thickness(7, 2, 7, 2),
                Margin = new Thickness(1, 0, 1, 0),
                IsChecked = Math.Abs(width - _inkThickness) < 0.1
            };
            button.Click += (_, _) => SetInkThickness(width);
            _thicknessButtons.Add(button);
            ThicknessPanel.Children.Add(button);
        }
    }

    private void SetInkColor(Color color)
    {
        _inkColor = color;
        DrawSurface.CurrentColor = color;
        var ring = (Brush)FindResource("InkBrush");
        foreach (var chip in _colorChips)
            chip.BorderBrush = chip.Tag is Color candidate && candidate == color
                ? ring
                : Brushes.Transparent;
    }

    private void SetInkThickness(double value)
    {
        _inkThickness = value;
        DrawSurface.BaseThickness = value;
        foreach (var button in _thicknessButtons)
            button.IsChecked = button.Tag is double d && Math.Abs(d - value) < 0.1;
    }

    private void SetMode(bool selection)
    {
        _selectionMode = selection;
        SelectModeButton.IsChecked = selection;
        PenModeButton.IsChecked = !selection;
        PenOptionsPanel.Visibility = selection ? Visibility.Collapsed : Visibility.Visible;
        PenOptionsBar.Visibility = selection ? Visibility.Collapsed : Visibility.Visible;
        DrawSurface.DrawingEnabled = !selection;
        DrawSurface.IsHitTestVisible = !selection;
        if (selection)
            DrawSurface.Cursor = Cursors.Arrow;
        else
            DrawSurface.Cursor = Cursors.Cross;
    }

    private void SwitchTab(CanvasTab tab)
    {
        if (tab is null) return;
        if (ReferenceEquals(_tab, tab) && _tab is not null) return;

        _tab = tab;
        _tabStripFocus = false;
        _manager.CurrentTabId = tab.Id;
        var tabTheme = ConsoleThemeSpec.Parse(tab.Theme) ?? _defaultTheme;
        if (!SameTheme(tabTheme, _theme))
        {
            _theme = tabTheme;
            ApplyConsoleTheme();
        }
        CanvasHost.Width = Math.Max(800, tab.CanvasWidth);
        CanvasHost.Height = Math.Max(600, tab.CanvasHeight);
        SyncCanvasSize();

        _images.Clear();
        _images.AddRange(_database.LoadCanvasImages(tab.Id));
        _selection.Clear();
        // A tab switch must rebuild the canvas unconditionally; the _canvasItemsDirty
        // flag only coalesces collection events, so the initial load and every tab
        // switch goes through the direct path.
        SyncCanvasItems();
        LoadInk();
        RebuildTabs();
        SubtitleText.Text = $"自由畫布 · {tab.Name}";
        CanvasScroll.ScrollToHome();
        UpdateCanvasExtent();
    }

    /// <summary>Keeps the drawing layers exactly as large as the canvas host.</summary>
    private void SyncCanvasSize()
    {
        BaseCanvasControl.Width = CanvasHost.Width;
        BaseCanvasControl.Height = CanvasHost.Height;
        DrawSurface.Width = CanvasHost.Width;
        DrawSurface.Height = CanvasHost.Height;
        SelectionLayer.Width = CanvasHost.Width;
        SelectionLayer.Height = CanvasHost.Height;
    }

    /// <summary>
    /// The canvas is at least as large as the visible area, so a maximised console
    /// has no scroll bars, and grows only when an item is dragged past the edge.
    /// </summary>
    private void UpdateCanvasExtent()
    {
        if (_tab is null || _updatingExtent) return;
        Diagnostics.CanvasExtent++;
        _updatingExtent = true;
        try
        {
            var viewportWidth = CanvasScroll.ViewportWidth;
            var viewportHeight = CanvasScroll.ViewportHeight;
            if (double.IsNaN(viewportWidth) || viewportWidth <= 0) viewportWidth = Math.Max(320, ActualWidth - 20);
            if (double.IsNaN(viewportHeight) || viewportHeight <= 0) viewportHeight = Math.Max(240, ActualHeight - 120);

            var right = 0.0;
            var bottom = 0.0;
            foreach (var item in _noteItems)
            {
                var bounds = BoundsOf(item);
                right = Math.Max(right, bounds.Right);
                bottom = Math.Max(bottom, bounds.Bottom);
            }
            foreach (var item in _imageItems)
            {
                var bounds = BoundsOf(item);
                right = Math.Max(right, bounds.Right);
                bottom = Math.Max(bottom, bounds.Bottom);
            }

            var width = Math.Max(320, Math.Max(viewportWidth, right + 120));
            var height = Math.Max(240, Math.Max(viewportHeight, bottom + 120));

            // A 12px dead band stops the "scroll bar appears, viewport shrinks,
            // extent shrinks" feedback loop during window resizing.
            if (Math.Abs(width - CanvasHost.Width) > 12) CanvasHost.Width = width;
            if (Math.Abs(height - CanvasHost.Height) > 12) CanvasHost.Height = height;
            SyncCanvasSize();
        }
        finally
        {
            _updatingExtent = false;
        }
    }

    private void SyncCanvasItems()
    {
        if (_tab is null || _suppressSync) return;
        Diagnostics.CanvasSync++;

        // Explicitly unsubscribe old cards before detaching them from the visual
        // tree. Relying only on WPF's Unloaded event can leave a note's
        // PropertyChanged subscription holding the entire visual tree alive.
        foreach (var child in BaseCanvasControl.Children.OfType<CanvasNoteItem>().ToList())
            child.Detach();
        foreach (var child in BaseCanvasControl.Children.OfType<CanvasImageItem>().ToList())
            child.Detach();

        BaseCanvasControl.Children.Clear();
        _noteItems.Clear();
        _imageItems.Clear();
        _selection.Clear();

        var notes = _manager.Notes
            .Where(n => n.TabId == _tab.Id)
            .OrderBy(n => n.CanvasZ)
            .ThenBy(n => n.Id)
            .ToList();
        var images = _images
            .Where(i => i.TabId == _tab.Id)
            .OrderBy(i => i.ZIndex)
            .ThenBy(i => i.Id)
            .ToList();
        foreach (var note in notes)
        {
            var item = new CanvasNoteItem(note, this);
            _noteItems.Add(item);
            BaseCanvasControl.Children.Add(item);
        }

        foreach (var image in images)
        {
            var item = new CanvasImageItem(image, this);
            _imageItems.Add(item);
            BaseCanvasControl.Children.Add(item);
        }
        RefreshCanvasZ();

        UpdateStatus();
        UpdateSelectionVisuals();
        UpdateCanvasExtent();
    }

    /// <summary>
    /// Rebuilds the z-order of every visible canvas card from the persisted model
    /// values. WPF paints children in collection order when their Panel.ZIndex
    /// ties, so the notes and images are re-added to the canvas in ascending z
    /// order after any bulk change (tab switch, paste, restore).
    /// </summary>
    private void RefreshCanvasZ()
    {
        // WPF paints children in collection order when their Panel.ZIndex ties, so
        // the cards are re-added in ascending z order: the lowest layer first.
        var ordered = new List<UIElement>();
        foreach (var item in _noteItems)
        {
            ordered.Add(item);
            Panel.SetZIndex(item, item.Note.CanvasZ);
        }
        foreach (var item in _imageItems)
        {
            ordered.Add(item);
            Panel.SetZIndex(item, item.Image.ZIndex);
        }
        var sorted = ordered
            .Select(child => new { Child = child, Z = Panel.GetZIndex(child) })
            .OrderBy(card => card.Z)
            .ThenBy(card => ordered.IndexOf(card.Child))
            .Select(card => card.Child)
            .ToList();

        var canvas = BaseCanvasControl;
        canvas.Children.Clear();
        foreach (var child in sorted)
            canvas.Children.Add(child);

        // Keep the per-tab counter above every persisted value; without this the
        // next raised object could fall behind an older one after a reload.
        var top = 0;
        foreach (var item in _noteItems) top = Math.Max(top, item.Note.CanvasZ);
        foreach (var item in _imageItems) top = Math.Max(top, item.Image.ZIndex);
        if (top >= _nextZ) _nextZ = top + 1;
    }

    /// <summary>Assigns the next free z-order value to the given owner of an object.</summary>
    private int NextZ() => _nextZ++;

    /// <summary>
    /// Moves one canvas note to the top of the z-order and persists it. The z value
    /// is shared across tabs, so reordering the visual child collection is enough;
    /// only the raised card itself changes its layer.
    /// </summary>
    public void RaiseNote(Note note)
    {
        if (note.Id <= 0) return;
        var z = NextZ();
        note.CanvasZ = z;
        _database.UpdateState(note);
        var item = _noteItems.FirstOrDefault(i => ReferenceEquals(i.Note, note));
        if (item is not null)
        {
            var canvas = BaseCanvasControl;
            var child = (UIElement)item;
            canvas.Children.Remove(child);
            canvas.Children.Add(child);
            Panel.SetZIndex(child, z);
        }
    }

    /// <summary>Moves one canvas image to the top of the z-order and persists it.</summary>
    public void RaiseImage(CanvasImage image)
    {
        if (image.Id <= 0) return;
        var z = NextZ();
        image.ZIndex = z;
        _database.UpdateCanvasImage(image);
        var item = _imageItems.FirstOrDefault(i => ReferenceEquals(i.Image, image));
        if (item is not null)
        {
            var canvas = BaseCanvasControl;
            var child = (UIElement)item;
            canvas.Children.Remove(child);
            canvas.Children.Add(child);
            Panel.SetZIndex(child, z);
        }
    }

    private void UpdateStatus()
    {
        var noteCount = _noteItems.Count;
        var imageCount = _imageItems.Count;
        StatusText.Text = imageCount > 0
            ? $"{noteCount} 張便利貼 · {imageCount} 張圖片"
            : $"{noteCount} 張便利貼";
    }

    private void NotesOnCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (_loading || _suppressSync) return;
        // Several collection events can arrive in one burst (e.g. a bulk paste).
        // The first queued callback rebuilds the canvas and clears the flag, so the
        // rest of the burst are no-ops; terminal paths below rebuild directly.
        _canvasItemsDirty = true;
        Dispatcher.BeginInvoke(new Action(() =>
        {
            if (_loading || _suppressSync) return;
            if (!_canvasItemsDirty) return;
            _canvasItemsDirty = false;
            SyncCanvasItems();
        }), System.Windows.Threading.DispatcherPriority.Background);
    }

    public void SelectItem(object item, bool additive)
    {
        if (!_selectionMode) return;
        _tabStripFocus = false;
        // While a note editor is in the middle of an IME composition, stealing
        // keyboard focus orphans the composition: the pending Microsoft IME text
        // floats on-screen and only commits when Enter is pressed. Skip the focus
        // grab until the composition ends; selection state still updates.
        if (!IsNoteEditorComposing())
        {
            // Activate/Focus are both needed: a click on a transparent canvas item
            // does not always make the window the active keyboard target.
            Activate();
            Focus();
            FocusManager.SetFocusedElement(this, this);
            Keyboard.Focus(this);
        }

        if (additive)
        {
            if (!_selection.Add(item)) _selection.Remove(item);
        }
        else
        {
            _selection.Clear();
            _selection.Add(item);
        }
        UpdateSelectionVisuals();
    }

    private bool IsNoteEditorComposing()
    {
        foreach (NoteWindow window in Application.Current.Windows.OfType<NoteWindow>())
        {
            if (window.IsImeComposing)
                return true;
        }
        return false;
    }

    private void ClearSelection()
    {
        _selection.Clear();
        UpdateSelectionVisuals();
    }

    private void UpdateSelectionVisuals()
    {
        foreach (var item in _noteItems)
            item.SetSelected(_selection.Contains(item));
        foreach (var item in _imageItems)
            item.SetSelected(_selection.Contains(item));
    }

    /// <summary>
    /// Used by the canvas card to draw floating tables inside its preview. The
    /// database is owned by this window, so the card must ask for a snapshot.
    /// </summary>
    /// <summary>
    /// 畫布上實際存在的卡片數。健康記錄會每分鐘記一次，用來抓「便利貼從畫布上消失」的時刻。
    /// </summary>
    public int CanvasItemCount => BaseCanvasControl.Children.Count;

    public IReadOnlyList<NoteObject> LoadNoteObjectsForPreview(long noteId)
    {
        if (noteId <= 0) return Array.Empty<NoteObject>();
        try { return _database.LoadNoteObjects(noteId); }
        catch { return Array.Empty<NoteObject>(); }
    }

    public void OpenNoteFromCanvas(Note note)
    {
        var item = _noteItems.FirstOrDefault(i => ReferenceEquals(i.Note, note));
        if (item is not null) SelectItem(item, false);
        _manager.Open(note);
    }

    public void ShowItemMenu(CanvasNoteItem item, Point position)
    {
        var menu = new ContextMenu();
        var open = new MenuItem { Header = "開啟便利貼" };
        open.Click += (_, _) => OpenNoteFromCanvas(item.Note);
        menu.Items.Add(open);

        var color = new MenuItem { Header = "更改便利貼顏色" };
        color.Click += (_, _) => Dispatcher.BeginInvoke(new Action(() =>
        {
            PalettePopup.ShowNoteThemes(item, NotePalette.Items, palette =>
            {
                var note = item.Note;
                var before = note.Color;
                if (string.Equals(before, palette.Key, StringComparison.Ordinal)) return;
                ApplyNoteColor(note, palette.Key);
                RecordHistory("更改便利貼顏色",
                    () => ApplyNoteColor(note, before),
                    () => ApplyNoteColor(note, palette.Key));
            });
        }), DispatcherPriority.Background);
        menu.Items.Add(color);

        menu.Items.Add(new Separator());
        menu.Items.Add(MenuItemFor("複製", CopySelected));
        menu.Items.Add(MenuItemFor("剪下", CutSelected));
        var paste = MenuItemFor("貼上", PasteFromClipboard);
        paste.IsEnabled = CanvasClipboard.HasContent || ClipboardContainsImage();
        menu.Items.Add(paste);

        menu.Items.Add(new Separator());
        menu.Items.Add(MenuItemFor("刪除", DeleteSelected));

        StyleConsoleMenu(menu);
        menu.PlacementTarget = item;
        menu.Placement = PlacementMode.MousePoint;
        menu.IsOpen = true;
    }

    public void ShowImageMenu(CanvasImageItem item, Point position)
    {
        var menu = new ContextMenu();
        menu.Items.Add(MenuItemFor("複製", CopySelected));
        menu.Items.Add(MenuItemFor("剪下", CutSelected));
        var paste = MenuItemFor("貼上", PasteFromClipboard);
        paste.IsEnabled = CanvasClipboard.HasContent || ClipboardContainsImage();
        menu.Items.Add(paste);
        menu.Items.Add(new Separator());
        menu.Items.Add(MenuItemFor("刪除", DeleteSelected));

        StyleConsoleMenu(menu);
        menu.PlacementTarget = item;
        menu.Placement = PlacementMode.MousePoint;
        menu.IsOpen = true;
    }

    private static MenuItem MenuItemFor(string header, Action action)
    {
        var item = new MenuItem { Header = header };
        item.Click += (_, _) => action();
        return item;
    }

    /// <summary>
    /// Console menus float above the themed canvas, so their background is a
    /// light surface on light themes. Only the text ink is picked by contrast —
    /// black on light surfaces, white on dark ones (the same rule the console
    /// bars use); the hover band, separators and borders stay on the theme's
    /// own brushes so menus match the surrounding chrome.
    /// </summary>
    private void StyleConsoleMenu(ContextMenu menu)
    {
        // 選單是浮在自己的 Popup 裡，DynamicResource 不一定找得到「視窗那一套」主題色：
        // 深色主題時就會出現深色選單底 + 深色文字（看不清楚）。
        // 這裡直接把同一套主題色灌進選單自己的 Resources，背景／文字／hover／分隔線
        // 就一定會用同一組顏色，不再依賴繼承。
        AppTheme.Apply(menu, AppTheme.ConsoleTheme(_theme));

        var surface = (menu.TryFindResource("SurfaceBrush") as SolidColorBrush)
                      ?? (FindResource("SurfaceBrush") as SolidColorBrush);
        var surfaceColor = surface?.Color ?? _theme.Chrome;
        var ink = AppTheme.InkOn(surfaceColor);
        var inkBrush = AppTheme.Brush(ink);

        menu.Foreground = inkBrush;
        menu.Background = menu.TryFindResource("SurfaceBrush") as Brush ?? AppTheme.Brush(surfaceColor);
        // Theme-following elements: leave the menu's own resources (which resolve
        // to the themed SurfaceHoverBrush / BorderBrush via DynamicResource) and
        // do not override them.

        void Recolor(object item)
        {
            if (item is MenuItem mi)
            {
                mi.Foreground = inkBrush;
                RecolorAll(mi, inkBrush);
            }
        }
        void RecolorAll(MenuItem parent, Brush ink)
        {
            foreach (var child in parent.Items)
            {
                if (child is MenuItem sub)
                {
                    sub.Foreground = ink;
                    RecolorAll(sub, ink);
                }
            }
        }

        // The menu instance is recreated on every show; style it once up front
        // and again on Opened in case the theme changed while it was closed.
        foreach (var child in menu.Items) Recolor(child);
        menu.Opened += (_, _) =>
        {
            foreach (var child in menu.Items) Recolor(child);
        };
    }

    private void ApplyNoteColor(Note note, string color)
    {
        note.Color = color;
        // 從畫布上換顏色不算「編輯內文」，不更新最後修改時間。
        _database.UpdateContent(note, touchUpdatedAt: false);
    }

    public void SaveNoteGeometry(Note note)
    {
        _database.UpdateState(note);
        UpdateCanvasExtent();
    }

    public void CompleteNoteGeometry(Note note, Rect before)
    {
        var after = new Rect(note.CanvasX, note.CanvasY, note.CanvasWidth, note.CanvasHeight);
        if (before == after) return;
        RecordHistory("移動或縮放便利貼",
            () => ApplyNoteGeometry(note, before),
            () => ApplyNoteGeometry(note, after));
    }

    private void ApplyNoteGeometry(Note note, Rect bounds)
    {
        note.CanvasX = bounds.X;
        note.CanvasY = bounds.Y;
        note.CanvasWidth = bounds.Width;
        note.CanvasHeight = bounds.Height;
        _database.UpdateState(note);
        UpdateCanvasExtent();
    }

    public void SaveImageGeometry(CanvasImage image)
    {
        _database.UpdateCanvasImage(image);
        UpdateCanvasExtent();
    }

    public void CompleteImageGeometry(CanvasImage image, Rect before)
    {
        var after = new Rect(image.X, image.Y, image.Width, image.Height);
        if (before == after) return;
        RecordHistory("移動或縮放圖片",
            () => ApplyImageGeometry(image, before),
            () => ApplyImageGeometry(image, after));
    }

    private void ApplyImageGeometry(CanvasImage image, Rect bounds)
    {
        image.X = bounds.X;
        image.Y = bounds.Y;
        image.Width = bounds.Width;
        image.Height = bounds.Height;
        _database.UpdateCanvasImage(image);
        UpdateCanvasExtent();
    }

    /// <summary>Grows the canvas so a freshly created item is not placed outside it.</summary>
    private void EnsureCanvasExtent(double right, double bottom)
    {
        if (_tab is null) return;
        var width = Math.Min(6000, Math.Max(CanvasHost.Width, right + 120));
        var height = Math.Min(6000, Math.Max(CanvasHost.Height, bottom + 120));
        if (Math.Abs(width - CanvasHost.Width) <= 12 && Math.Abs(height - CanvasHost.Height) <= 12) return;
        CanvasHost.Width = width;
        CanvasHost.Height = height;
        SyncCanvasSize();
    }

    private void LoadInk()
    {
        if (_tab is null) return;
        _inkSteps = _database.LoadInkSteps(_tab.Id);
        _inkIndex = _tab.CurrentInkStep;
        if (_inkIndex < -1 || _inkIndex >= _inkSteps.Count) _inkIndex = _inkSteps.Count - 1;
        ApplyInkIndex();
    }

    private void ApplyInkIndex()
    {
        if (_tab is null) return;
        DrawingDocument document;
        if (_inkIndex < 0 || _inkIndex >= _inkSteps.Count)
            document = new DrawingDocument();
        else
            document = DrawingDocument.FromJson(Encoding.UTF8.GetString(_inkSteps[_inkIndex]));
        DrawSurface.SetDocument(document);
        _tab.CurrentInkStep = _inkIndex;
        _database.SetInkStep(_tab.Id, _inkIndex);
        UpdateInkButtons();
    }

    private void CommitInk()
    {
        if (_tab is null) return;
        var json = DrawSurface.Document.ToJson();
        var bytes = Encoding.UTF8.GetBytes(json);
        if (_inkIndex < _inkSteps.Count - 1)
            _inkSteps.RemoveRange(_inkIndex + 1, _inkSteps.Count - _inkIndex - 1);
        var previous = _inkIndex;
        _inkSteps.Add(bytes);
        _inkIndex = _inkSteps.Count - 1;
        var stored = _database.AddInkStep(_tab.Id, previous, bytes);
        _inkIndex = stored;
        _tab.CurrentInkStep = stored;
        UpdateInkButtons();
    }

    private void UpdateInkButtons()
    {
        UndoButton.IsEnabled = _history.CanUndo || _inkIndex >= 0;
        RedoButton.IsEnabled = _history.CanRedo || _inkIndex < _inkSteps.Count - 1;
        ResetInkButton.IsEnabled = _inkSteps.Count > 0;
    }

    private void RecordHistory(string label, Action undo, Action redo)
    {
        _history.Record(label, undo, redo);
        UpdateInkButtons();
    }

    private void UndoConsole()
    {
        if (_history.Undo())
        {
            UpdateInkButtons();
            SaveStateNow();
            return;
        }
        UndoInk();
    }

    private void RedoConsole()
    {
        if (_history.Redo())
        {
            UpdateInkButtons();
            SaveStateNow();
            return;
        }
        RedoInk();
    }

    private void UndoInk()
    {
        if (_tab is null || _inkIndex < 0) return;
        _inkIndex--;
        ApplyInkIndex();
    }

    private void RedoInk()
    {
        if (_tab is null || _inkIndex >= _inkSteps.Count - 1) return;
        _inkIndex++;
        ApplyInkIndex();
    }

    private void ResetInk()
    {
        if (_tab is null) return;
        if (MessageBox.Show(this, "確定要清除這一頁的所有畫筆嗎？", "清除畫筆",
                MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            return;
        DrawSurface.SetDocument(new DrawingDocument());
        _inkSteps.Clear();
        _inkIndex = -1;
        _database.ClearInk(_tab.Id);
        _tab.CurrentInkStep = -1;
        UpdateInkButtons();
    }

    private void CopySelected()
    {
        var notes = _selection.OfType<CanvasNoteItem>().Select(i => i.Note).ToList();
        var images = _selection.OfType<CanvasImageItem>().Select(i => i.Image).ToList();
        if (notes.Count == 0 && images.Count == 0) return;
        CanvasClipboard.Copy(notes, images);
        _internalClipboardSequence = GetClipboardSequenceNumber();
    }

    private void CutSelected()
    {
        var notes = _selection.OfType<CanvasNoteItem>().Select(i => i.Note).ToList();
        var images = _selection.OfType<CanvasImageItem>().Select(i => i.Image).ToList();
        if (notes.Count == 0 && images.Count == 0) return;
        CanvasClipboard.Copy(notes, images);
        _internalClipboardSequence = GetClipboardSequenceNumber();
        DeleteBatch(notes, images, false);
    }

    private async void DeleteSelected()
    {
        var notes = _selection.OfType<CanvasNoteItem>().Select(i => i.Note).ToList();
        var images = _selection.OfType<CanvasImageItem>().Select(i => i.Image).ToList();
        if (notes.Count == 0 && images.Count == 0) return;
        if (_confirmTcs is not null) return;
        var count = notes.Count + images.Count;
        if (!await ConfirmAsync("刪除選取的項目", $"確定要刪除選取的 {count} 個項目嗎？")) return;
        DeleteBatch(notes, images, true);
    }

    /// <summary>
    /// Deletes a note on behalf of its NoteWindow. The console owns the canonical
    /// delete pipeline (trash snapshot, undo history, canvas resync), so a card can
    /// never be left behind if the note window closes first.
    /// </summary>
    public void DeleteNoteFromWindow(Note note)
    {
        try
        {
            DeleteBatch(new List<Note> { note }, new List<CanvasImage>(), true);
        }
        catch (Exception ex)
        {
            // The trash snapshot is a convenience. If it fails, still remove the
            // note so the window and the console card cannot outlive the row.
            System.Diagnostics.Debug.WriteLine(ex);
            _manager.Delete(note);
            SyncCanvasItems();
        }
    }

    private void DeleteBatch(List<Note> notes, List<CanvasImage> images, bool toTrash)
    {
        _manager.SaveAll();
        var noteSnapshots = notes
            .Select(note => TrashService.CaptureNote(note, _database.LoadNoteObjects(note.Id)))
            .ToList();
        var imageSnapshots = images.Select(TrashService.CaptureImage).ToList();
        var trashIds = new List<long>();
        if (toTrash)
        {
            foreach (var note in notes) trashIds.Add(_trash.MoveNote(note, _database.LoadNoteObjects(note.Id)));
            foreach (var image in images) trashIds.Add(_trash.MoveImage(image));
        }

        RemoveSelected(notes, images);
        var restoredNotes = new List<Note>();
        var restoredImages = new List<CanvasImage>();
        RecordHistory(toTrash ? "刪除畫布物件" : "剪下畫布物件",
            () =>
            {
                foreach (var id in trashIds) _trash.Remove(id);
                restoredNotes.Clear();
                restoredImages.Clear();
                foreach (var snapshot in noteSnapshots)
                {
                    var tabId = _tabs.Any(t => t.Id == snapshot.TabId)
                        ? snapshot.TabId
                        : _tab?.Id ?? _tabs[0].Id;
                    if (_tab?.Id != tabId) SwitchTab(_tabs.First(t => t.Id == tabId));
                    restoredNotes.Add(RestoreNoteSnapshot(snapshot, tabId));
                }
                foreach (var snapshot in imageSnapshots)
                {
                    var tabId = _tabs.Any(t => t.Id == snapshot.TabId)
                        ? snapshot.TabId
                        : _tab?.Id ?? _tabs[0].Id;
                    if (_tab?.Id != tabId) SwitchTab(_tabs.First(t => t.Id == tabId));
                    restoredImages.Add(RestoreImageSnapshot(snapshot, tabId));
                }
            },
            () =>
            {
                if (restoredNotes.Count == 0 && restoredImages.Count == 0) return;
                if (toTrash)
                {
                    foreach (var note in restoredNotes)
                        _trash.MoveNote(note, _database.LoadNoteObjects(note.Id));
                    foreach (var image in restoredImages)
                        _trash.MoveImage(image);
                }
                var oldNotes = restoredNotes.ToList();
                var oldImages = restoredImages.ToList();
                restoredNotes.Clear();
                restoredImages.Clear();
                RemoveSelected(oldNotes, oldImages);
            });
    }

    private void RemoveSelected(List<Note> notes, List<CanvasImage> images)
    {
        _suppressSync = true;
        try
        {
            foreach (var note in notes) _manager.Delete(note);
            foreach (var image in images)
            {
                _database.DeleteCanvasImage(image.Id);
                _images.Remove(image);
            }
        }
        finally
        {
            _suppressSync = false;
        }
        _selection.Clear();
        SyncCanvasItems();
    }

    private Task<bool> ConfirmAsync(string title, string message)
    {
        ConfirmTitle.Text = title;
        ConfirmMessage.Text = message;
        ConfirmLayer.Visibility = Visibility.Visible;
        _confirmTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        ConfirmYesButton.Focus();
        return _confirmTcs.Task;
    }

    private void CompleteConfirm(bool result)
    {
        ConfirmLayer.Visibility = Visibility.Collapsed;
        var tcs = _confirmTcs;
        _confirmTcs = null;
        tcs?.TrySetResult(result);
    }

    private void ConfirmYes_Click(object sender, RoutedEventArgs e) => CompleteConfirm(true);

    private void ConfirmCancel_Click(object sender, RoutedEventArgs e) => CompleteConfirm(false);

    private void PasteFromClipboard()
    {
        if (_tab is null) return;
        if (CanvasClipboard.HasContent &&
            GetClipboardSequenceNumber() == _internalClipboardSequence)
        {
            PasteInternal();
            return;
        }
        CanvasClipboard.Clear();
        var bitmap = ImageLoader.TryGetClipboardImage();
        if (bitmap is not null)
            AddImageObject(bitmap, GetViewportCenter());
    }

    private void PasteInternal()
    {
        if (_tab is null) return;
        var point = GetViewportCenter();
        var createdNotes = new List<Note>();
        var createdImages = new List<CanvasImage>();
        _suppressSync = true;
        try
        {
            var index = 0;
            var pasteBaseZ = NextZ();
            foreach (var original in CanvasClipboard.Notes)
            {
                var spot = FindFreeNoteSpot(new Point(point.X + index * 26, point.Y + index * 26));
                var clone = new Note
                {
                    Title = original.Title,
                    PlainText = original.PlainText,
                    Content = original.Content is null ? Array.Empty<byte>() : (byte[])original.Content.Clone(),
                    HasImage = original.HasImage,
                    ThumbnailBytes = original.ThumbnailBytes is null ? null : (byte[])original.ThumbnailBytes.Clone(),
                    TabId = _tab.Id,
                    CanvasX = Math.Max(0, spot.X),
                    CanvasY = Math.Max(0, spot.Y),
                    CanvasWidth = original.CanvasWidth,
                    CanvasHeight = original.CanvasHeight,
                    CanvasZ = pasteBaseZ + index,
                    X = Left + 90 + index * 18,
                    Y = Top + 90 + index * 18,
                    Width = 360,
                    Height = 340,
                    Color = original.Color,
                    ToolbarHidden = original.ToolbarHidden,
                    Opacity = 1,
                    Topmost = false
                };
                _manager.AddClonedNote(clone);
                _database.UpdateState(clone);
                createdNotes.Add(clone);
                index++;
            }
            foreach (var original in CanvasClipboard.Images)
            {
                var clone = original.CloneForPaste(index * 24, index * 24);
                clone.TabId = _tab.Id;
                clone.ZIndex = pasteBaseZ + index;
                var imageSpot = FindFreeImageSpot(
                    new Point(point.X + index * 26, point.Y + index * 26), clone.Width, clone.Height);
                clone.X = Math.Max(0, imageSpot.X);
                clone.Y = Math.Max(0, imageSpot.Y);
                _database.InsertCanvasImage(clone);
                _images.Add(clone);
                createdImages.Add(clone);
                index++;
            }
        }
        finally
        {
            _suppressSync = false;
        }
        SyncCanvasItems();

        var currentNotes = createdNotes.ToList();
        var currentImages = createdImages.ToList();
        var noteSnapshots = currentNotes
            .Select(note => TrashService.CaptureNote(note, _database.LoadNoteObjects(note.Id)))
            .ToList();
        var imageSnapshots = currentImages.Select(TrashService.CaptureImage).ToList();
        RecordHistory("貼上畫布物件",
            () =>
            {
                noteSnapshots = currentNotes
                    .Select(note => TrashService.CaptureNote(note, _database.LoadNoteObjects(note.Id)))
                    .ToList();
                imageSnapshots = currentImages.Select(TrashService.CaptureImage).ToList();
                var oldNotes = currentNotes.ToList();
                var oldImages = currentImages.ToList();
                currentNotes.Clear();
                currentImages.Clear();
                RemoveSelected(oldNotes, oldImages);
            },
            () =>
            {
                currentNotes = noteSnapshots
                    .Select(snapshot => RestoreNoteSnapshot(snapshot, _tab?.Id ?? snapshot.TabId))
                    .ToList();
                currentImages = imageSnapshots
                    .Select(snapshot => RestoreImageSnapshot(snapshot, _tab?.Id ?? snapshot.TabId))
                    .ToList();
            });
    }

    private Point GetViewportCenter()
    {
        var x = CanvasScroll.HorizontalOffset + Math.Max(1, CanvasScroll.ViewportWidth) / 2 - 110;
        var y = CanvasScroll.VerticalOffset + Math.Max(1, CanvasScroll.ViewportHeight) / 2 - 90;
        if (_tab is null) return new Point(Math.Max(0, x), Math.Max(0, y));
        return new Point(Math.Clamp(x, 0, Math.Max(0, _tab.CanvasWidth - 240)),
            Math.Clamp(y, 0, Math.Max(0, _tab.CanvasHeight - 220)));
    }

    private bool ClipboardContainsImage()
    {
        try { return Clipboard.ContainsImage() || Clipboard.ContainsFileDropList(); }
        catch { return false; }
    }

    private void AddImageObject(BitmapSource bitmap, Point point)
    {
        if (_tab is null) return;
        var maxWidth = 480.0;
        var scale = Math.Min(1, maxWidth / Math.Max(1, bitmap.PixelWidth));
        var width = Math.Max(80, bitmap.PixelWidth * scale);
        var height = Math.Max(60, bitmap.PixelHeight * scale);
        if (height > 520)
        {
            var shrink = 520 / height;
            width *= shrink;
            height *= shrink;
        }

        var spot = FindFreeImageSpot(point, width, height);
        var image = new CanvasImage
        {
            TabId = _tab.Id,
            X = Math.Max(0, spot.X),
            Y = Math.Max(0, spot.Y),
            Width = width,
            Height = height,
            ZIndex = NextZ()
        };
        image.SetData(ImageLoader.EncodePng(bitmap));
        _database.InsertCanvasImage(image);
        _images.Add(image);
        SyncCanvasItems();
        var item = _imageItems.FirstOrDefault(i => ReferenceEquals(i.Image, image));
        if (item is not null) SelectItem(item, false);
        EnsureCanvasExtent(image.X + image.Width, image.Y + image.Height);

        var snapshot = TrashService.CaptureImage(image);
        var tabId = image.TabId;
        RecordHistory("插入圖片",
            () =>
            {
                if (image.Id > 0) _database.DeleteCanvasImage(image.Id);
                _images.Remove(image);
                if (_tab?.Id == tabId) SyncCanvasItems();
            },
            () => RestoreImageSnapshot(snapshot, tabId));
    }

    private void AddImageFromFile(Point point)
    {
        var dialog = new OpenFileDialog
        {
            Title = "插入圖片",
            Filter = "圖片|*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.webp;*.tif;*.tiff;*.ico|所有檔案|*.*",
            CheckFileExists = true,
            Multiselect = true
        };
        if (dialog.ShowDialog(this) != true) return;
        foreach (var file in dialog.FileNames)
        {
            var bitmap = ImageLoader.LoadBitmap(file);
            if (bitmap is null) continue;
            AddImageObject(bitmap, point);
            point = new Point(point.X + 28, point.Y + 28);
        }
    }

    private void CreateNoteAt(Point point)
    {
        if (_tab is null) return;
        var spot = FindFreeNoteSpot(point);
        var note = _manager.CreateNote(new Rect(Left, Top, Width, Height), _tab.Id, spot.X, spot.Y);
        note.CanvasZ = NextZ();
        _database.UpdateState(note);
        EnsureCanvasExtent(note.CanvasX + note.CanvasWidth, note.CanvasY + note.CanvasHeight);
        var item = _noteItems.FirstOrDefault(i => ReferenceEquals(i.Note, note));
        if (item is not null) SelectItem(item, false);

        var snapshot = TrashService.CaptureNote(note, _database.LoadNoteObjects(note.Id));
        var tabId = note.TabId;
        RecordHistory("新增便利貼",
            () =>
            {
                if (_manager.Notes.Contains(note))
                {
                    _manager.Delete(note);
                    SyncCanvasItems();
                }
            },
            () => RestoreNoteSnapshot(snapshot, tabId));
    }

    private Point FindFreeNoteSpot(Point point)
    {
        const double width = 236, height = 208, step = 26;
        var area = VisibleViewport(width, height);
        point = ClampToViewport(point, width, height);
        var x = point.X;
        var y = point.Y;

        for (var i = 0; i < 40; i++)
        {
            var candidate = new Rect(x, y, width, height);
            if (!IsOccupied(candidate) && area.Contains(candidate)) return new Point(x, y);

            x += step;
            if (x + width > area.Right)
            {
                x = area.Left;
                y += step;
            }
            if (y + height > area.Bottom) break;
        }

        return ClampToViewport(new Point(x, y), width, height);
    }

    private Point FindFreeImageSpot(Point point, double width, double height)
    {
        const double step = 26;
        var area = VisibleViewport(width, height);
        point = ClampToViewport(point, width, height);
        var x = point.X;
        var y = point.Y;

        for (var i = 0; i < 40; i++)
        {
            var candidate = new Rect(x, y, width, height);
            if (!IsOccupied(candidate) && area.Contains(candidate)) return new Point(x, y);

            x += step;
            if (x + width > area.Right)
            {
                x = area.Left;
                y += step;
            }
            if (y + height > area.Bottom) break;
        }

        return ClampToViewport(new Point(x, y), width, height);
    }

    private Rect VisibleViewport(double width, double height)
    {
        var vw = CanvasScroll.ViewportWidth;
        var vh = CanvasScroll.ViewportHeight;
        if (vw <= 0 || vh <= 0) return new Rect(12, 12, Math.Max(width, 2000), Math.Max(height, 1400));
        var left = CanvasScroll.HorizontalOffset + 12;
        var top = CanvasScroll.VerticalOffset + 12;
        return new Rect(left, top, Math.Max(width, vw - 24), Math.Max(height, vh - 24));
    }

    private Point ClampToViewport(Point point, double width, double height)
    {
        var vw = CanvasScroll.ViewportWidth;
        var vh = CanvasScroll.ViewportHeight;
        if (vw <= 0 || vh <= 0) return point;
        var left = CanvasScroll.HorizontalOffset + 12;
        var top = CanvasScroll.VerticalOffset + 12;
        var maxX = Math.Max(left, left + vw - width - 24);
        var maxY = Math.Max(top, top + vh - height - 24);
        return new Point(Math.Clamp(point.X, left, maxX), Math.Clamp(point.Y, top, maxY));
    }

    private bool IsOccupied(Rect candidate)
    {
        if (_tab is null) return false;
        foreach (var item in _noteItems)
        {
            if (item.Note.TabId != _tab.Id) continue;
            if (new Rect(item.Note.CanvasX, item.Note.CanvasY, item.Note.CanvasWidth, item.Note.CanvasHeight)
                .IntersectsWith(candidate)) return true;
        }
        foreach (var item in _imageItems)
        {
            if (item.Image.TabId != _tab.Id) continue;
            if (new Rect(item.Image.X, item.Image.Y, item.Image.Width, item.Image.Height)
                .IntersectsWith(candidate)) return true;
        }
        return false;
    }

    private void ShowBlankMenu(Point point)
    {
        _blankMenuPoint = point;
        var menu = new ContextMenu();
        var add = MenuItemFor("新增便利貼", () => CreateNoteAt(_blankMenuPoint));
        menu.Items.Add(add);
        menu.Items.Add(MenuItemFor("貼上", PasteFromClipboard));
        menu.Items.Add(MenuItemFor("插入圖片…", () => AddImageFromFile(_blankMenuPoint)));
        menu.Items.Add(new Separator());
        menu.Items.Add(MenuItemFor("全選", SelectAllItems));
        menu.Items.Add(new Separator());
        menu.Items.Add(MenuItemFor("關於 上班用小工具", () => StickyTools.App.App.Instance?.ShowAbout()));
        StyleConsoleMenu(menu);
        menu.PlacementTarget = BaseCanvasControl;
        menu.Placement = PlacementMode.MousePoint;
        menu.IsOpen = true;
    }

    private void SelectAllItems()
    {
        _selection.Clear();
        foreach (var item in _noteItems) _selection.Add(item);
        foreach (var item in _imageItems) _selection.Add(item);
        UpdateSelectionVisuals();
    }

    private void RebuildTabs()
    {
        TabStrip.Children.Clear();
        foreach (var tab in _tabs)
        {
            var active = _tab is not null && tab.Id == _tab.Id;
            var border = new Border
            {
                Padding = new Thickness(13, 5, 13, 5),
                Margin = new Thickness(0, 0, 5, 0),
                CornerRadius = new CornerRadius(8),
                Background = active ? (Brush)FindResource("AccentSoftBrush") : Brushes.Transparent,
                BorderThickness = new Thickness(active ? 1 : 0),
                BorderBrush = active ? (Brush)FindResource("AccentBrush") : Brushes.Transparent,
                Cursor = Cursors.Hand,
                Tag = tab
            };
            var label = new TextBlock
            {
                Text = tab.Name,
                FontSize = 13.5,
                FontWeight = active ? FontWeights.SemiBold : FontWeights.Normal,
                Foreground = active
                    ? (Brush)FindResource("AccentDarkBrush")
                    : (Brush)FindResource("InkSecondaryBrush")
            };
            var tabTheme = ConsoleThemeSpec.Parse(tab.Theme) ?? _defaultTheme;
            var dot = new Border
            {
                Width = 7,
                Height = 7,
                CornerRadius = new CornerRadius(4),
                Background = AppTheme.ConsoleTopPreview(tabTheme),
                Margin = new Thickness(0, 0, 6, 0),
                VerticalAlignment = VerticalAlignment.Center,
            };
            border.Child = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Center,
                Children = { dot, label },
            };
            if (!active)
            {
                var hover = (Brush)FindResource("SurfaceHoverBrush");
                var normal = (Brush)FindResource("InkSecondaryBrush");
                border.MouseEnter += (_, _) => border.Background = hover;
                border.MouseLeave += (_, _) => border.Background = Brushes.Transparent;
                label.MouseEnter += (_, _) => label.Foreground = (Brush)FindResource("InkBrush");
                label.MouseLeave += (_, _) => label.Foreground = normal;
            }
            border.MouseLeftButtonDown += TabOnMouseLeftButtonDown;
            border.MouseLeftButtonUp += TabOnMouseLeftButtonUp;
            border.MouseRightButtonDown += TabOnMouseRightButtonDown;
            border.MouseMove += TabOnMouseMove;
            border.AllowDrop = true;
            border.DragOver += TabOnDragOver;
            border.Drop += TabOnDrop;
            TabStrip.Children.Add(border);
        }
        AddTabButton.Visibility = Visibility.Visible;
        QueueConsoleContrast();
    }

    private void TabOnMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is not Border border || border.Tag is not CanvasTab tab) return;
        _tabStripFocus = true;
        ClearSelection();
        var now = DateTime.UtcNow;
        var isSecondClick = tab.Id == _lastTabClickId && (now - _lastTabClickAt).TotalMilliseconds < 480;
        if (e.ClickCount == 2 || isSecondClick)
        {
            _lastTabClickId = -1;
            _skipTabSwitch = true;
            _dragTab = null;
            BeginRenameTab(tab, border);
            e.Handled = true;
            return;
        }

        // Do not switch on mouse-down: SwitchTab rebuilds TabStrip, which would
        // destroy the Border before a drag gesture can start. Switch on mouse-up
        // instead, and begin an OLE drag only after the pointer moves.
        _lastTabClickId = tab.Id;
        _lastTabClickAt = DateTime.UtcNow;
        _skipTabSwitch = false;
        _tabDragStarted = false;
        _dragTab = tab;
        _tabDragStart = e.GetPosition(TabStrip);
        _pressedTabBorder = border;
        border.CaptureMouse();
        e.Handled = true;
    }

    private void TabOnMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (sender is not Border border || border.Tag is not CanvasTab tab) return;
        if (border.IsMouseCaptured) border.ReleaseMouseCapture();
        var wasDrag = _tabDragStarted;
        var skipSwitch = _skipTabSwitch;
        var draggedTab = _dragTab;
        _tabDragStarted = false;
        _skipTabSwitch = false;
        _pressedTabBorder = null;
        _dragTab = null;

        if (wasDrag && draggedTab is not null)
        {
            var target = TabAt(e.GetPosition(TabStrip));
            if (target is not null && !ReferenceEquals(target, draggedTab))
                MoveTabTo(draggedTab, target);
            HideTabGhost();
        }
        else if (!wasDrag && !skipSwitch && e.ClickCount < 2)
        {
            SwitchTab(tab);
        }
        e.Handled = true;
    }

    private CanvasTab? TabAt(Point point)
    {
        var hit = TabStrip.InputHitTest(point) as DependencyObject;
        while (hit is not null)
        {
            if (hit is Border { Tag: CanvasTab tab }) return tab;
            hit = VisualTreeHelper.GetParent(hit);
        }
        return null;
    }

    private void MoveTabTo(CanvasTab source, CanvasTab target)
    {
        var from = _tabs.IndexOf(source);
        var to = _tabs.IndexOf(target);
        if (from < 0 || to < 0 || from == to) return;
        _tabs.Move(from, to);
        _database.UpdateTabOrder(_tabs);
        RebuildTabs();
    }

    private void TabOnMouseRightButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is not Border border || border.Tag is not CanvasTab tab) return;
        _tabStripFocus = true;
        ClearSelection();
        var menu = new ContextMenu();
        menu.Items.Add(MenuItemFor("重新命名", () => BeginRenameTab(tab, border)));
        var themeMenu = new MenuItem { Header = "分頁主題色" };
        var selectedTheme = ConsoleThemeSpec.Parse(tab.Theme) ?? _defaultTheme;
        foreach (var spec in PalettePopup.ConsoleThemes)
        {
            var item = new MenuItem
            {
                Header = $"{spec.Key}  {spec.Name}",
                IsCheckable = true,
                IsChecked = SameTheme(spec, selectedTheme),
            };
            var picked = spec;
            item.Click += (_, _) => Dispatcher.BeginInvoke(new Action(() => SetTabTheme(tab, picked)),
                DispatcherPriority.Background);
            themeMenu.Items.Add(item);
        }
        menu.Items.Add(themeMenu);
        menu.Items.Add(MenuItemFor("新增畫布", AddTab));
        menu.Items.Add(new Separator());
        menu.Items.Add(MenuItemFor("向左移動", () => MoveTab(tab, -1)));
        menu.Items.Add(MenuItemFor("向右移動", () => MoveTab(tab, 1)));
        menu.Items.Add(new Separator());
        menu.Items.Add(MenuItemFor("刪除畫布", () => DeleteTab(tab)));
        StyleConsoleMenu(menu);
        menu.PlacementTarget = border;
        menu.Placement = PlacementMode.MousePoint;
        menu.IsOpen = true;
        e.Handled = true;
    }

    private void TabOnMouseMove(object sender, MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed) return;
        if (sender is not Border border || border.Tag is not CanvasTab tab) return;
        if (_dragTab != tab || _tabDragStarted) return;
        var point = e.GetPosition(TabStrip);
        if (Math.Abs(point.X - _tabDragStart.X) < 5 && Math.Abs(point.Y - _tabDragStart.Y) < 5) return;

        _tabDragStarted = true;
        ShowTabGhost(tab, border.ActualWidth);
        UpdateTabGhost();
    }

    private void ShowTabGhost(CanvasTab tab, double width)
    {
        HideTabGhost();

        _tabGhostBorder = new Border
        {
            Width = Math.Max(64, width),
            Height = 30,
            Padding = new Thickness(10, 0, 10, 0),
            Background = (Brush)FindResource("NoteBrush"),
            BorderBrush = (Brush)FindResource("AccentBrush"),
            BorderThickness = new Thickness(1.5),
            CornerRadius = new CornerRadius(9),
            Opacity = 0.94,
            IsHitTestVisible = false,
            Child = new TextBlock
            {
                Text = tab.Name,
                FontSize = 12,
                FontWeight = FontWeights.SemiBold,
                Foreground = (Brush)FindResource("InkBrush"),
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center
            }
        };
        _tabGhost = new Popup
        {
            AllowsTransparency = true,
            StaysOpen = true,
            IsHitTestVisible = false,
            Placement = PlacementMode.Absolute,
            Child = _tabGhostBorder
        };
        _tabGhost.IsOpen = true;
        UpdateTabGhost();

        _tabGhostTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(16) };
        _tabGhostTimer.Tick += (_, _) => UpdateTabGhost();
        _tabGhostTimer.Start();
    }

    private void UpdateTabGhost()
    {
        if (_tabGhost is null) return;

        // 滑鼠已經放開卻還在跑（例如在別的視窗放開、或滑鼠擷取被搶走），
        // 這個 16ms 的計時器就會一直燒一個 CPU 核心並持續配置記憶體。
        // 拖曳分頁的 ghost 只在按住滑鼠時有意義，所以放開就自己收掉。
        if (Mouse.LeftButton != MouseButtonState.Pressed)
        {
            HideTabGhost();
            HealthMonitor.LogEvent("分頁拖曳殘留：滑鼠已放開，自動停止 ghost 計時器");
            return;
        }

        if (!GetCursorPos(out var point)) return;
        var dpi = VisualTreeHelper.GetDpi(this);
        _tabGhost.HorizontalOffset = point.X / dpi.DpiScaleX - 24;
        _tabGhost.VerticalOffset = point.Y / dpi.DpiScaleY - 16;
    }

    private void HideTabGhost()
    {
        _tabGhostTimer?.Stop();
        _tabGhostTimer = null;
        if (_tabGhost is not null)
        {
            _tabGhost.IsOpen = false;
            _tabGhost = null;
        }
        _tabGhostBorder = null;
    }

    private void TabOnDragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(typeof(CanvasTab)) ? DragDropEffects.Move : DragDropEffects.None;
        e.Handled = true;
    }

    private void TabOnDrop(object sender, DragEventArgs e)
    {
        try
        {
            if (sender is not Border border || border.Tag is not CanvasTab target) return;
            if (e.Data.GetData(typeof(CanvasTab)) is not CanvasTab source) return;
            if (ReferenceEquals(source, target)) return;
            var from = _tabs.IndexOf(source);
            var to = _tabs.IndexOf(target);
            if (from < 0 || to < 0) return;
            var before = _tabs.ToList();
            _tabs.Move(from, to);
            _database.UpdateTabOrder(_tabs);
            RebuildTabs();
            RecordTabOrderChange("移動畫布", before);
            e.Handled = true;
        }
        catch
        {
            // Ignore a broken drag.
        }
        finally
        {
            _dragTab = null;
            _tabDragStarted = false;
            _skipTabSwitch = false;
            if (_pressedTabBorder is not null && _pressedTabBorder.IsMouseCaptured)
                _pressedTabBorder.ReleaseMouseCapture();
            _pressedTabBorder = null;
        }
    }

    private void ApplyTabOrder(IReadOnlyList<CanvasTab> order)
    {
        var existing = order.Where(_tabs.Contains).ToList();
        foreach (var tab in _tabs)
            if (!existing.Contains(tab)) existing.Add(tab);
        for (var i = 0; i < existing.Count; i++)
        {
            var index = _tabs.IndexOf(existing[i]);
            if (index >= 0 && index != i) _tabs.Move(index, i);
        }
        _database.UpdateTabOrder(_tabs);
        RebuildTabs();
    }

    private void RecordTabOrderChange(string label, IReadOnlyList<CanvasTab> before)
    {
        var after = _tabs.ToList();
        if (before.SequenceEqual(after)) return;
        RecordHistory(label,
            () => ApplyTabOrder(before),
            () => ApplyTabOrder(after));
    }

    private void MoveTab(CanvasTab tab, int delta)
    {
        var from = _tabs.IndexOf(tab);
        var to = from + delta;
        if (from < 0 || to < 0 || to >= _tabs.Count) return;
        var before = _tabs.ToList();
        _tabs.Move(from, to);
        _database.UpdateTabOrder(_tabs);
        RebuildTabs();
        RecordTabOrderChange("移動畫布", before);
    }

    private void AddTab()
    {
        var name = "畫布 " + (_tabs.Count + 1);
        var n = 1;
        while (_tabs.Any(t => string.Equals(t.Name, name, StringComparison.Ordinal)))
        {
            n++;
            name = "畫布 " + n;
        }
        var tab = new CanvasTab { Name = name, SortOrder = _tabs.Count, Theme = _theme.ToStorage() };
        _database.InsertTab(tab);
        _tabs.Add(tab);
        RebuildTabs();
        SwitchTab(tab);
        var snapshot = CaptureTabSnapshot(tab);
        var current = tab;
        RecordHistory("新增畫布",
            () =>
            {
                if (_tabs.Contains(current)) RemoveTabCore(current);
            },
            () => current = RestoreTabSnapshot(snapshot));
    }

    private async void DeleteTab(CanvasTab tab)
    {
        if (_tabs.Count <= 1)
        {
            MessageBox.Show(this, "至少要保留一個畫布。", "刪除畫布", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        if (_confirmTcs is not null) return;
        var message = $"確定要刪除「{tab.Name}」以及其中的便利貼、圖片和畫筆嗎？";
        if (!await ConfirmAsync("刪除畫布", message)) return;
        DeleteTabToTrash(tab);
    }

    private CanvasTabSnapshot CaptureTabSnapshot(CanvasTab tab)
    {
        _manager.SaveAll();
        var notes = _manager.Notes
            .Where(note => note.TabId == tab.Id)
            .Select(note => TrashService.CaptureNote(note, _database.LoadNoteObjects(note.Id)))
            .ToList();
        var images = _tab?.Id == tab.Id
            ? _images.ToList()
            : _database.LoadCanvasImages(tab.Id);
        var ink = _tab?.Id == tab.Id
            ? _inkSteps.ToList()
            : _database.LoadInkSteps(tab.Id);
        return TrashService.CaptureTab(tab, notes, images, ink);
    }

    private void DeleteTabToTrash(CanvasTab tab)
    {
        var snapshot = CaptureTabSnapshot(tab);
        var trashId = _trash.MoveTab(snapshot);
        RemoveTabCore(tab);
        CanvasTab? restored = null;
        RecordHistory("刪除畫布",
            () =>
            {
                _trash.Remove(trashId);
                restored = RestoreTabSnapshot(snapshot);
            },
            () =>
            {
                if (restored is null || !_tabs.Contains(restored)) return;
                var next = CaptureTabSnapshot(restored);
                _trash.MoveTab(next);
                RemoveTabCore(restored);
                restored = null;
            });
    }

    private void RemoveTabCore(CanvasTab tab)
    {
        _suppressSync = true;
        try
        {
            _manager.DeleteTabNotes(tab.Id);
        }
        finally
        {
            _suppressSync = false;
        }
        _database.DeleteTab(tab.Id);
        _tabs.Remove(tab);
        if (_tab?.Id == tab.Id)
        {
            _tab = null;
            SwitchTab(_tabs[0]);
        }
        else
        {
            RebuildTabs();
        }
    }

    private void TrashButton_Click(object sender, RoutedEventArgs e)
    {
        var window = new TrashWindow(this) { Owner = this };
        window.ShowDialog();
    }

    public IReadOnlyList<TrashRecord> LoadTrashRecords()
    {
        _trash.PurgeExpired();
        return _trash.List();
    }

    public bool RestoreTrashEntry(long id)
    {
        var record = _trash.Get(id);
        if (record is null) return false;
        var restored = false;
        try
        {
            switch (record.Kind)
            {
                case TrashKinds.Tab:
                    var tabSnapshot = _trash.ReadPayload<CanvasTabSnapshot>(record);
                    if (tabSnapshot is not null)
                    {
                        RestoreTabSnapshot(tabSnapshot);
                        restored = true;
                    }
                    break;
                case TrashKinds.Note:
                    var noteSnapshot = _trash.ReadPayload<NoteSnapshot>(record);
                    if (noteSnapshot is not null)
                    {
                        var target = _tabs.FirstOrDefault(tab => tab.Id == record.OriginalTabId)
                                     ?? _tab ?? _tabs.FirstOrDefault();
                        if (target is null) break;
                        if (_tab?.Id != target.Id) SwitchTab(target);
                        RestoreNoteSnapshot(noteSnapshot, target.Id);
                        restored = true;
                    }
                    break;
                case TrashKinds.Image:
                    var imageSnapshot = _trash.ReadPayload<CanvasImageSnapshot>(record);
                    if (imageSnapshot is not null)
                    {
                        var target = _tabs.FirstOrDefault(tab => tab.Id == record.OriginalTabId)
                                     ?? _tab ?? _tabs.FirstOrDefault();
                        if (target is null) break;
                        if (_tab?.Id != target.Id) SwitchTab(target);
                        RestoreImageSnapshot(imageSnapshot, target.Id);
                        restored = true;
                    }
                    break;
            }
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "無法還原", MessageBoxButton.OK, MessageBoxImage.Warning);
        }

        if (restored) _trash.Remove(id);
        return restored;
    }

    public void DeleteTrashEntry(long id) => _trash.Remove(id);

    public void EmptyTrash()
    {
        foreach (var record in _trash.List()) _trash.Remove(record.Id);
    }

    private CanvasTab RestoreTabSnapshot(CanvasTabSnapshot snapshot)
    {
        var tab = new CanvasTab
        {
            Name = snapshot.Name,
            Theme = snapshot.Theme,
            SortOrder = snapshot.SortOrder,
            CanvasWidth = snapshot.CanvasWidth,
            CanvasHeight = snapshot.CanvasHeight,
            CurrentInkStep = -1,
            CreatedAt = snapshot.CreatedAt,
            UpdatedAt = snapshot.UpdatedAt
        };
        _database.InsertTab(tab);
        _tabs.Add(tab);
        var ordered = _tabs.OrderBy(item => item.SortOrder).ThenBy(item => item.Id).ToList();
        for (var i = 0; i < ordered.Count; i++)
        {
            var index = _tabs.IndexOf(ordered[i]);
            if (index != i) _tabs.Move(index, i);
        }
        _database.UpdateTabOrder(_tabs);

        foreach (var note in snapshot.Notes)
            RestoreNoteSnapshot(note, tab.Id);
        foreach (var image in snapshot.Images)
            RestoreImageSnapshot(image, tab.Id);
        foreach (var step in snapshot.InkSteps)
        {
            var next = _database.AddInkStep(tab.Id, tab.CurrentInkStep, step);
            tab.CurrentInkStep = next;
        }
        _database.UpdateTab(tab);
        SwitchTab(tab);
        return tab;
    }

    private Note RestoreNoteSnapshot(NoteSnapshot snapshot, long tabId)
    {
        var note = new Note
        {
            Title = snapshot.Title,
            PlainText = snapshot.PlainText,
            Content = snapshot.Content is { Length: > 0 } ? (byte[])snapshot.Content.Clone() : Array.Empty<byte>(),
            HasImage = snapshot.HasImage,
            ThumbnailBytes = snapshot.ThumbnailBytes is { Length: > 0 } ? (byte[])snapshot.ThumbnailBytes.Clone() : null,
            X = snapshot.X,
            Y = snapshot.Y,
            Width = snapshot.Width,
            Height = snapshot.Height,
            Opacity = snapshot.Opacity,
            Topmost = snapshot.Topmost,
            SortOrder = snapshot.SortOrder,
            IsOpen = snapshot.IsOpen,
            ToolbarHidden = snapshot.ToolbarHidden,
            Color = snapshot.Color,
            CreatedAt = snapshot.CreatedAt,
            UpdatedAt = snapshot.UpdatedAt,
            TabId = tabId,
            CanvasX = snapshot.CanvasX,
            CanvasY = snapshot.CanvasY,
            CanvasWidth = snapshot.CanvasWidth,
            CanvasHeight = snapshot.CanvasHeight,
            CanvasZ = snapshot.CanvasZ
        };
        _database.InsertNote(note);
        foreach (var objectSnapshot in snapshot.Objects)
        {
            _database.InsertNoteObject(new NoteObject
            {
                NoteId = note.Id,
                Kind = objectSnapshot.Kind,
                X = objectSnapshot.X,
                Y = objectSnapshot.Y,
                Width = objectSnapshot.Width,
                Height = objectSnapshot.Height,
                Z = objectSnapshot.Z,
                Data = objectSnapshot.Data,
                Payload = objectSnapshot.Payload
            });
        }
        _manager.Notes.Add(note);
        if (_tab?.Id == tabId) SyncCanvasItems();
        if (snapshot.IsOpen) _manager.Open(note);
        return note;
    }

    private CanvasImage RestoreImageSnapshot(CanvasImageSnapshot snapshot, long tabId)
    {
        var image = new CanvasImage
        {
            TabId = tabId,
            X = snapshot.X,
            Y = snapshot.Y,
            Width = snapshot.Width,
            Height = snapshot.Height,
            ZIndex = snapshot.ZIndex,
            CreatedAt = snapshot.CreatedAt,
            UpdatedAt = snapshot.UpdatedAt
        };
        image.SetData(snapshot.Data);
        _database.InsertCanvasImage(image);
        if (_tab?.Id == tabId)
        {
            _images.Add(image);
            SyncCanvasItems();
        }
        if (_tab?.Id == tabId)
            EnsureCanvasExtent(image.X + image.Width, image.Y + image.Height);
        return image;
    }

    private void BeginRenameTab(CanvasTab tab, FrameworkElement anchor)
    {
        var box = new TextBox
        {
            Text = tab.Name,
            MinWidth = 150,
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            FontSize = 12,
            Padding = new Thickness(2)
        };
        var popup = new Popup
        {
            PlacementTarget = anchor,
            Placement = PlacementMode.Bottom,
            StaysOpen = true,
            AllowsTransparency = true,
            PopupAnimation = PopupAnimation.Fade,
            Child = new Border
            {
                Background = (Brush)FindResource("SurfaceBrush"),
                BorderBrush = (Brush)FindResource("BorderStrongBrush"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(6, 4, 6, 4),
                Child = box
            }
        };

        var done = false;
        void Commit()
        {
            if (done) return;
            done = true;
            popup.IsOpen = false;
            var before = tab.Name;
            var after = string.IsNullOrWhiteSpace(box.Text) ? "未命名畫布" : box.Text.Trim();
            if (string.Equals(before, after, StringComparison.Ordinal)) return;
            ApplyTabName(tab, after);
            RecordHistory("重新命名畫布",
                () => ApplyTabName(tab, before),
                () => ApplyTabName(tab, after));
        }

        box.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter) { Commit(); e.Handled = true; }
            else if (e.Key == Key.Escape) { done = true; popup.IsOpen = false; e.Handled = true; }
        };
        popup.Opened += (_, _) => Dispatcher.BeginInvoke(new Action(() =>
        {
            box.Focus();
            box.SelectAll();
            // Subscribe only after the popup has taken focus; opening during a
            // double-click otherwise raises LostFocus immediately and closes it.
            box.LostFocus += (_, _) =>
            {
                if (!box.IsKeyboardFocusWithin) Commit();
            };
        }), DispatcherPriority.ApplicationIdle);
        popup.IsOpen = true;
    }

    private void ApplyTabName(CanvasTab tab, string name)
    {
        tab.Name = name;
        _database.UpdateTab(tab);
        RebuildTabs();
        if (_tab?.Id == tab.Id) SubtitleText.Text = $"自由畫布 · {tab.Name}";
    }

    private void SaveStateNow()
    {
        if (_loading || _shuttingDown) return;
        try
        {
            var bounds = _maximized ? _normalBounds : new Rect(Left, Top, Width, Height);
            _settings.SaveConsoleState(bounds.Left, bounds.Top, bounds.Width, bounds.Height,
                Opacity, Topmost);
            _stateDirty = false;
        }
        catch
        {
            // A transient window-state write must not crash the tray app.
        }
    }

    /// <summary>
    /// The periodic timer only writes when something actually changed; the old
    /// version touched the settings database on every 900 ms tick, which showed
    /// up as a stutter while a large canvas was idle. Canvas item changes that
    /// were queued during a drag are flushed here instead of being rebuilt on
    /// every collection event.
    /// </summary>
    private void FlushIfDirty()
    {
        if (_stateDirty)
            SaveStateNow();
    }

    private void ToggleMaximize()
    {
        if (_maximized)
        {
            Left = _normalBounds.Left;
            Top = _normalBounds.Top;
            Width = _normalBounds.Width;
            Height = _normalBounds.Height;
            _maximized = false;
            MaximizeGlyph.Text = "\uE922";
        }
        else
        {
            _normalBounds = new Rect(Left, Top, Width, Height);
            var area = ScreenHelper.WorkAreaFor(this);
            _maximized = true;
            MaximizeGlyph.Text = "\uE923";
            // The transparent shadow margin would otherwise leave a gap that shows
            // whatever window is underneath, and rounded corners would clip.
            RootBorder.Margin = new Thickness(0);
            RootBorder.CornerRadius = new CornerRadius(0);
            RootBorder.BorderThickness = new Thickness(0);
            Left = area.Left;
            Top = area.Top;
            Width = area.Width;
            Height = area.Height;
        }
        ApplyConsoleTheme();
        UpdateCanvasExtent();
        SaveStateNow();
    }

    private void HideToTray()
    {
        SaveStateNow();
        Hide();
        if (!_settings.TrayHintShown)
        {
            _settings.TrayHintShown = true;
            App.Instance.Tray?.ShowHint();
        }
    }

    public void ActivateConsole()
    {
        Show();
        WindowState = WindowState.Normal;
        // The console can be hidden for hours while notes are created or deleted
        // from their own windows. Rebuild the canvas on every show so a card can
        // never outlive its note in the database.
        SyncCanvasItems();
        Activate();
        Topmost = _settings.Current.ConsoleTopmost;
        if (Topmost) Topmost = true;
    }

    public void CloseForShutdown()
    {
        _shuttingDown = true;
        _stateTimer.Stop();
        SaveStateNow();
        Close();
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (!_shuttingDown)
        {
            e.Cancel = true;
            HideToTray();
            return;
        }
        base.OnClosing(e);
    }

    protected override void OnClosed(EventArgs e)
    {
        _stateTimer.Stop();
        _manager.Notes.CollectionChanged -= NotesOnCollectionChanged;
        base.OnClosed(e);
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (ConfirmLayer.Visibility == Visibility.Visible)
        {
            if (e.Key is Key.Enter or Key.Delete) { CompleteConfirm(true); e.Handled = true; return; }
            if (e.Key == Key.Escape) { CompleteConfirm(false); e.Handled = true; return; }
        }
        if (ThemeSheet.Visibility == Visibility.Visible && e.Key == Key.Escape)
        {
            CloseThemeSheet();
            e.Handled = true;
            return;
        }
        if (Keyboard.FocusedElement is TextBoxBase) return;
        var ctrl = Keyboard.Modifiers.HasFlag(ModifierKeys.Control);
        if (ctrl)
        {
            switch (e.Key)
            {
                case Key.C: CopySelected(); e.Handled = true; return;
                case Key.X: CutSelected(); e.Handled = true; return;
                case Key.V: PasteFromClipboard(); e.Handled = true; return;
                case Key.Z: UndoConsole(); e.Handled = true; return;
                case Key.Y: RedoConsole(); e.Handled = true; return;
                case Key.A: SelectAllItems(); e.Handled = true; return;
                case Key.N: CreateNoteAt(GetViewportCenter()); e.Handled = true; return;
                case Key.W: HideToTray(); e.Handled = true; return;
            }
        }
        if (e.Key == Key.Delete)
        {
            // A selected canvas item always wins. Tab deletion only happens when
            // the strip itself owns focus and no item is selected.
            if (_selection.Count > 0)
            {
                DeleteSelected();
                e.Handled = true;
                return;
            }
            if (_tabStripFocus && _tab is not null)
            {
                _tabStripFocus = false;
                DeleteTab(_tab);
                e.Handled = true;
            }
        }
        else if (e.Key == Key.Escape) { ClearSelection(); _tabStripFocus = false; e.Handled = true; }
    }

    private void TitleBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2)
        {
            ToggleMaximize();
            return;
        }
        try { DragMove(); } catch { }
    }

    private void PinButton_Checked(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        Topmost = true;
        _settings.Current.ConsoleTopmost = true;
        _stateDirty = true;
    }

    private void PinButton_Unchecked(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        Topmost = false;
        _settings.Current.ConsoleTopmost = false;
        _stateDirty = true;
    }

    private void OpacitySlider_ValueChanged(object? sender, EventArgs e)
    {
        if (OpacityText is null) return;
        Opacity = OpacitySlider.Value;
        OpacityText.Text = $"{Opacity * 100:0}%";
        if (!_loading) _stateDirty = true;
    }

    private void AddNoteButton_Click(object sender, RoutedEventArgs e)
    {
        CreateNoteAt(GetViewportCenter());
    }

    private void AccentButton_Click(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        if (ThemeSheet.Visibility == Visibility.Visible)
        {
            CloseThemeSheet();
            return;
        }

        BuildThemeSheet();
        ThemeSheet.Visibility = Visibility.Visible;
        AccentButton.IsChecked = true;
    }

    private void CloseThemeSheet()
    {
        ThemeSheet.Visibility = Visibility.Collapsed;
        AccentButton.IsChecked = false;
    }

    private void ThemeSheet_Backdrop_Click(object sender, MouseButtonEventArgs e)
    {
        CloseThemeSheet();
        e.Handled = true;
    }

    private void BuildThemeSheet()
    {
        ThemeSwatchPanel.Children.Clear();
        foreach (var theme in PalettePopup.ConsoleThemes)
        {
            var selected = SameTheme(theme, _theme);
            var swatch = new Border
            {
                Width = 44,
                Height = 44,
                Margin = new Thickness(2),
                CornerRadius = new CornerRadius(8),
                Background = AppTheme.ConsoleTopPreview(theme),
                BorderBrush = selected ? (Brush)FindResource("InkBrush") : Brushes.Transparent,
                BorderThickness = new Thickness(selected ? 2.5 : 0),
                Cursor = Cursors.Hand,
                ToolTip = $"{theme.Name}  {theme.ToDisplay()}",
            };
            var picked = theme;
            swatch.MouseLeftButtonDown += (_, _) =>
            {
                CloseThemeSheet();
                ApplyTheme(picked);
            };
            ThemeSwatchPanel.Children.Add(swatch);
        }
        ThemeHexBox.Text = _theme.ToDisplay();
    }

    private void ThemeApply_Click(object sender, RoutedEventArgs e) => ApplyThemeFromText();

    private void ThemeHexBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            ApplyThemeFromText();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            CloseThemeSheet();
            e.Handled = true;
        }
    }

    private void ApplyThemeFromText()
    {
        var text = ThemeHexBox.Text.Trim();
        if (text.Length == 0) return;
        try
        {
            // Accept "#RRGGBB / #RRGGBB" as chrome/accent, or one colour as a custom
            // theme whose chrome is darkened automatically.
            var pairText = text.Replace(" / ", "|").Replace("/", "|");
            var spec = pairText.Contains('|')
                ? ConsoleThemeSpec.Parse(pairText)
                : ConsoleThemeSpec.Custom(ConsoleThemeSpec.ParseHex(pairText));
            if (spec is null)
            {
                ThemeHexBox.BorderBrush = Brushes.IndianRed;
                return;
            }
            CloseThemeSheet();
            ApplyTheme(spec);
        }
        catch
        {
            ThemeHexBox.BorderBrush = Brushes.IndianRed;
        }
    }

    private void ApplyTheme(ConsoleThemeSpec theme)
    {
        // The top theme button changes the active tab only. The chosen colour also
        // becomes the default for tabs created from now on.
        _defaultTheme = theme;
        if (_tab is { } active)
        {
            active.Theme = theme.ToStorage();
            _database.UpdateTab(active);
        }
        _theme = theme;
        ApplyConsoleTheme();
        _database.SetSetting("console.theme", theme.ToStorage());
        SaveStateNow();
    }

    private void SetTabTheme(CanvasTab tab, ConsoleThemeSpec theme)
    {
        var beforeHex = tab.Theme;
        var beforeSpec = ConsoleThemeSpec.Parse(beforeHex) ?? _defaultTheme;
        if (_tab is null || tab.Id != _tab.Id)
            SwitchTab(tab);

        tab.Theme = theme.ToStorage();
        _database.UpdateTab(tab);
        _defaultTheme = theme;
        _theme = theme;
        ApplyConsoleTheme();
        _database.SetSetting("console.theme", theme.ToStorage());
        SaveStateNow();

        var after = theme;
        RecordHistory("變更畫布主題",
            () => SetTabTheme(tab, beforeSpec),
            () => SetTabTheme(tab, after));
    }

    private static bool SameTheme(ConsoleThemeSpec a, ConsoleThemeSpec b) =>
        a.Chrome == b.Chrome && a.Accent == b.Accent && a.Middle == b.Middle;

    /// <summary>
    /// Applies the theme colour to the whole console: dark chrome tinted by the
    /// colour, every highlight derived from it, and a pure white canvas.
    /// </summary>
    private void ApplyConsoleTheme()
    {
        AppTheme.Apply(this, AppTheme.ConsoleTheme(_theme));

        RootBorder.Margin = _maximized ? new Thickness(0) : new Thickness(10);
        RootBorder.CornerRadius = _maximized ? new CornerRadius(0) : new CornerRadius(16);
        RootBorder.BorderThickness = _maximized ? new Thickness(0) : new Thickness(1);
        WindowResizeBehavior.SetSuspended(this, _maximized);

        if (_colorChips.Count > 0) SetInkColor(_inkColor);
        OpacitySlider.Accent = (Brush)FindResource("AccentBrush");
        OpacitySlider.TrackBrush = (Brush)FindResource("TrackBrush");
        RebuildTabs();
        // Recolour the bar text immediately as well as queued: the queued pass
        // runs below render priority, so waiting for it alone would flash dark
        // ink on the dark chrome for one frame.
        ApplyConsoleContrast();
        QueueConsoleContrast();
    }

    private void ApplyConsoleContrast()
    {
        ConsoleContrastStyler.Apply(TopBar);
        ConsoleContrastStyler.Apply(PenOptionsBar);
        ConsoleContrastStyler.Apply(BottomBar);
    }

    private void QueueConsoleContrast()
    {
        if (_consoleContrastQueued) return;
        _consoleContrastQueued = true;
        Dispatcher.BeginInvoke(new Action(() =>
        {
            _consoleContrastQueued = false;
            ApplyConsoleContrast();
        }), System.Windows.Threading.DispatcherPriority.Background);
    }

    private void ConsoleWindow_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (BrandTextPanel is null) return;
        // The brand block is the first thing that has to go when the window gets
        // narrow, otherwise it overlaps the toolbar buttons.
        BrandTextPanel.Visibility = e.NewSize.Width < 700 ? Visibility.Collapsed : Visibility.Visible;
        QueueConsoleContrast();
        if (_loading) return;
        _stateDirty = true;
        Dispatcher.BeginInvoke(new Action(UpdateCanvasExtent), DispatcherPriority.Background);
    }

    private void MaximizeButton_Click(object sender, RoutedEventArgs e) => ToggleMaximize();

    private void MinimizeButton_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void CloseButton_Click(object sender, RoutedEventArgs e) => HideToTray();

    private void SelectMode_Click(object sender, RoutedEventArgs e) => SetMode(true);

    private void PenMode_Click(object sender, RoutedEventArgs e) => SetMode(false);

    private void DrawingTool_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not ToggleButton button || button.Tag is not string tool) return;
        _tool = tool;
        DrawSurface.Tool = tool;
        foreach (var candidate in new[] { PenToolButton, HighlighterToolButton, LineToolButton, RectToolButton, EllipseToolButton, EraserToolButton })
            candidate.IsChecked = ReferenceEquals(candidate, button);
        DrawSurface.Cursor = tool == "eraser" ? Cursors.No : Cursors.Cross;
    }

    private void UndoButton_Click(object sender, RoutedEventArgs e) => UndoConsole();

    private void RedoButton_Click(object sender, RoutedEventArgs e) => RedoConsole();

    private void ResetInkButton_Click(object sender, RoutedEventArgs e) => ResetInk();

    private void AddTabButton_Click(object sender, RoutedEventArgs e) => AddTab();

    private void BaseCanvas_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (!_selectionMode) return;
        _tabStripFocus = false;
        if (e.OriginalSource != BaseCanvasControl) return;
        if (!Keyboard.Modifiers.HasFlag(ModifierKeys.Control)) ClearSelection();
        _marquee = true;
        _marqueeStart = e.GetPosition(BaseCanvasControl);
        // The marquee fill used to be a fixed orange; it follows the theme accent now.
        var accent = ((SolidColorBrush)FindResource("AccentBrush")).Color;
        _marqueeRect = new Rectangle
        {
            Stroke = (Brush)FindResource("AccentBrush"),
            StrokeThickness = 1.2,
            Fill = AppTheme.Brush(AppTheme.WithAlpha(accent, 0x40)),
            IsHitTestVisible = false
        };
        Canvas.SetLeft(_marqueeRect, _marqueeStart.X);
        Canvas.SetTop(_marqueeRect, _marqueeStart.Y);
        SelectionLayer.Children.Add(_marqueeRect);
        BaseCanvasControl.CaptureMouse();
        e.Handled = true;
    }

    private void BaseCanvas_MouseMove(object sender, MouseEventArgs e)
    {
        if (!_marquee || _marqueeRect is null || e.LeftButton != MouseButtonState.Pressed) return;
        var point = e.GetPosition(BaseCanvasControl);
        var rect = new Rect(_marqueeStart, point);
        Canvas.SetLeft(_marqueeRect, rect.Left);
        Canvas.SetTop(_marqueeRect, rect.Top);
        _marqueeRect.Width = rect.Width;
        _marqueeRect.Height = rect.Height;
    }

    private void BaseCanvas_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (!_marquee) return;
        _marquee = false;
        BaseCanvasControl.ReleaseMouseCapture();
        var rect = _marqueeRect is null ? Rect.Empty : new Rect(
            Canvas.GetLeft(_marqueeRect), Canvas.GetTop(_marqueeRect),
            _marqueeRect.Width, _marqueeRect.Height);
        if (_marqueeRect is not null) SelectionLayer.Children.Remove(_marqueeRect);
        _marqueeRect = null;

        if (rect.Width > 3 && rect.Height > 3)
        {
            foreach (var item in _noteItems)
                if (BoundsOf(item).IntersectsWith(rect)) _selection.Add(item);
            foreach (var item in _imageItems)
                if (BoundsOf(item).IntersectsWith(rect)) _selection.Add(item);
            UpdateSelectionVisuals();
        }
        e.Handled = true;
    }

    private static Rect BoundsOf(FrameworkElement item)
    {
        var left = Canvas.GetLeft(item);
        var top = Canvas.GetTop(item);
        if (double.IsNaN(left)) left = 0;
        if (double.IsNaN(top)) top = 0;
        var width = item.ActualWidth > 0 ? item.ActualWidth : item.Width;
        var height = item.ActualHeight > 0 ? item.ActualHeight : item.Height;
        if (double.IsNaN(width) || width <= 0) width = 160;
        if (double.IsNaN(height) || height <= 0) height = 120;
        return new Rect(left, top, width, height);
    }

    private void BaseCanvas_MouseRightButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (!_selectionMode) return;
        if (e.OriginalSource != BaseCanvasControl) return;
        _blankMenuPoint = e.GetPosition(BaseCanvasControl);
        ShowBlankMenu(_blankMenuPoint);
        e.Handled = true;
    }

    /// <summary>
    /// Called by the shared window resize behavior while the user drags an edge or
    /// corner. Relayouting and saving settings on every mouse move makes the console
    /// stutter with a large canvas, so both are suspended until the drag ends.
    /// </summary>
    public void BeginInteraction() => _stateTimer.Stop();

    public void EndInteraction() => SaveStateNow();

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT
    {
        public int X;
        public int Y;
    }

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out POINT point);

    [DllImport("user32.dll")]
    private static extern uint GetClipboardSequenceNumber();
}
