using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using StickyTools.App.Models;

namespace StickyTools.App.Controls;

/// <summary>
/// A floating table object. It is a real grid rather than a flowed document table,
/// so cells can be merged or split, column widths and row heights can be dragged,
/// and the whole table can be moved anywhere on the note.
/// </summary>
public sealed class NoteTableObject : UserControl
{
    private const double Pad = 9;
    private const double DragBarHeight = 22;

    private readonly NoteObject _model;
    private readonly TableModel _table;
    private readonly Action<NoteObject> _selected;
    private readonly Action<NoteObject, bool> _changed;

    private readonly Grid _grid = new();
    private readonly Border _frame;
    private readonly List<TextBox> _boxes = new();
    private readonly Border _dragBar;
    private readonly Dictionary<(int Row, int Column), TextBox> _boxMap = new();

    private (int Row, int Column)? _anchor;
    private (int Row, int Column)? _focus;
    private bool _rangePending;
    private bool _rangeSelecting;
    private Point _rangeStart;

    private bool _moving;
    private Point _moveStart;
    private double _moveX;
    private double _moveY;
    private bool _moved;

    private int _resizeMode; // 0 none, 1 column, 2 row
    private int _resizeIndex;
    private double _resizeOrigin;
    private double _resizeLeft;
    private double _resizeRight;

    // Outer-frame scaling uses bit flags: 1 left, 2 right, 4 top, 8 bottom.
    private int _frameMode;
    private Point _frameStart;
    private double _frameX;
    private double _frameY;
    private double _frameWidth;
    private double _frameHeight;
    private List<double> _frameColumns = new();
    private List<double> _frameRows = new();

    public NoteTableObject(NoteObject model, Action<NoteObject> selected, Action<NoteObject, bool> changed)
    {
        _model = model;
        _selected = selected;
        _changed = changed;
        _table = TableModel.FromJson(model.Payload) ?? TableModel.Create(3, 3);
        _table.EnsureGrid(_table.Rows.Count, _table.Columns.Count);

        Focusable = true;
        Background = Brushes.Transparent;
        ClipToBounds = false;

        _frame = new Border
        {
            BorderBrush = Brushes.Black,
            BorderThickness = new Thickness(1),
            SnapsToDevicePixels = true,
            Margin = new Thickness(Pad, DragBarHeight, Pad, Pad),
            Child = _grid,
        };
        _frame.SetResourceReference(Border.BackgroundProperty, "NoteTableBrush");

        // Full-width drag bar: the old 18px grip was too easy to miss.
        // Icon only: the bar itself is the affordance; a text label made the
        // table look like a form instead of a floating object.
        var dragLabel = new TextBlock
        {
            Text = "⠿",
            FontSize = 14,
            Opacity = 0.6,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
        };
        dragLabel.SetResourceReference(TextBlock.ForegroundProperty, "NoteInkBrush");
        _dragBar = new Border
        {
            Height = DragBarHeight,
            Margin = new Thickness(Pad, 0, Pad, 0),
            VerticalAlignment = VerticalAlignment.Top,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            CornerRadius = new CornerRadius(6, 6, 0, 0),
            BorderThickness = new Thickness(1),
            BorderBrush = Brushes.Transparent,
            Cursor = Cursors.SizeAll,
            ToolTip = "按住這裡拖曳整個表格",
            Child = dragLabel,
        };
        _dragBar.SetResourceReference(Border.BackgroundProperty, "NoteTableHeaderBrush");
        _dragBar.MouseLeftButtonDown += (_, e) =>
        {
            _selected(_model);
            BeginMove(ParentPoint(e));
            e.Handled = true;
        };

        var root = new Grid();
        root.Children.Add(_frame);
        root.Children.Add(_dragBar);
        Content = root;
        Build();
        SetSelected(false);

        PreviewMouseLeftButtonDown += OnPreviewDown;
        PreviewMouseMove += OnPreviewMove;
        PreviewMouseLeftButtonUp += OnPreviewUp;
        PreviewKeyDown += OnTableKeyDown;
        ToolTip = "拖曳框選多個儲存格；Shift+點擊也可選範圍；Ctrl+C / Ctrl+X / Ctrl+V 複製、剪下、貼上";
        MouseLeave += (_, _) =>
        {
            if (!IsMouseCaptured) Mouse.OverrideCursor = null;
        };
        PreviewMouseRightButtonDown += OnRightDown;
        Canvas.SetLeft(this, model.X);
        Canvas.SetTop(this, model.Y);
    }

    public NoteObject Model => _model;

    public TableModel Table => _table;

    public void SetSelected(bool selected)
    {
        _frame.BorderBrush = selected ? (Brush)FindResource("AccentBrush") : Brushes.Black;
        _dragBar.BorderBrush = selected ? (Brush)FindResource("AccentBrush") : Brushes.Transparent;
        Panel.SetZIndex(this, selected ? 1000 : Math.Clamp(_model.Z, 1, 999));
    }

    private void Build()
    {
        _grid.Children.Clear();
        _grid.RowDefinitions.Clear();
        _grid.ColumnDefinitions.Clear();
        _boxes.Clear();
        _boxMap.Clear();

        foreach (var width in _table.Columns)
            _grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(28, width)) });
        foreach (var height in _table.Rows)
            _grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(Math.Max(18, height)) });

        foreach (var cell in _table.Cells)
        {
            var box = new TextBox
            {
                Text = cell.Text,
                AcceptsReturn = true,
                TextWrapping = TextWrapping.Wrap,
                BorderThickness = new Thickness(0),
                Background = Brushes.Transparent,
                Padding = new Thickness(4, 2, 4, 2),
                FontSize = 14,
                FontFamily = (FontFamily)FindResource("AppFont"),
                VerticalContentAlignment = VerticalAlignment.Top,
                VerticalScrollBarVisibility = ScrollBarVisibility.Hidden,
            };
            box.SetResourceReference(Control.ForegroundProperty, "NoteInkBrush");
            box.SetResourceReference(TextBoxBase.CaretBrushProperty, "NoteInkBrush");
            var target = cell;
            box.TextChanged += (_, _) =>
            {
                target.Text = box.Text;
                NotifyChanged(false);
            };
            box.GotKeyboardFocus += (_, _) => SelectSingle(target.Row, target.Column);
            box.PreviewKeyDown += Box_PreviewKeyDown;

            var host = new Border
            {
                BorderBrush = Brushes.Black,
                BorderThickness = new Thickness(0.6),
                Background = Brushes.Transparent,
                Child = box,
                Tag = target,
            };
            Grid.SetRow(host, cell.Row);
            Grid.SetColumn(host, cell.Column);
            Grid.SetRowSpan(host, Math.Max(1, cell.RowSpan));
            Grid.SetColumnSpan(host, Math.Max(1, cell.ColumnSpan));
            _grid.Children.Add(host);

            _boxes.Add(box);
            _boxMap[(cell.Row, cell.Column)] = box;
        }

        var tableWidth = _table.TotalWidth() + Pad * 2 + 2;
        var tableHeight = _table.TotalHeight() + Pad * 2 + DragBarHeight + 2;
        Width = tableWidth;
        Height = tableHeight;
        // Keep the persisted object bounds in sync with the real grid. Older
        // versions left Width/Height at their initial values after columns or
        // rows changed, which made the page clip the table at the wrong place.
        _model.Width = tableWidth;
        _model.Height = tableHeight;
        ApplySelectionVisuals();
    }

    private void Box_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (sender is not TextBox box) return;
        if (e.Key == Key.Tab)
        {
            MoveFocusFrom(box, (e.KeyboardDevice.Modifiers & ModifierKeys.Shift) != 0);
            e.Handled = true;
        }
    }

    private void MoveFocusFrom(TextBox box, bool backwards)
    {
        var index = _boxes.IndexOf(box);
        if (index < 0) return;
        index += backwards ? -1 : 1;
        if (index < 0) index = _boxes.Count - 1;
        if (index >= _boxes.Count) index = 0;
        _boxes[index].Focus();
        _boxes[index].CaretIndex = _boxes[index].Text.Length;
    }

    private static void SelectSingle(int row, int column)
    {
        // Hook kept for future single-cell commands; range selection is handled by
        // the mouse handlers below.
    }

    private (int Row, int Column) CellAt(Point point)
    {
        var x = point.X - Pad - 1;
        var y = point.Y - DragBarHeight - 1;
        var column = 0;
        var accumulated = 0.0;
        for (var i = 0; i < _table.Columns.Count; i++)
        {
            accumulated += _table.Columns[i];
            if (x < accumulated) { column = i; break; }
            column = i;
        }
        var row = 0;
        accumulated = 0;
        for (var i = 0; i < _table.Rows.Count; i++)
        {
            accumulated += _table.Rows[i];
            if (y < accumulated) { row = i; break; }
            row = i;
        }
        return (row, column);
    }

    private void OnPreviewDown(object sender, MouseButtonEventArgs e)
    {
        _selected(_model);
        // Keep keyboard focus on the table when its frame is clicked. Otherwise a
        // cell text box left focused by a previous edit would swallow Backspace.
        Focus();
        var point = e.GetPosition(this);

        // The drag bar sits above the frame and handles its own mouse down.
        if (point.Y <= DragBarHeight) return;

        // Dragging the visible outer frame scales the whole table; this must run
        // before the "outside the frame means move" shortcut.
        var frame = FrameZone(point);
        if (frame != 0)
        {
            BeginFrameScale(ParentPoint(e), frame);
            e.Handled = true;
            return;
        }

        var inside = point.X >= Pad && point.Y >= DragBarHeight &&
                     point.X <= ActualWidth - Pad && point.Y <= ActualHeight - Pad;

        if (!inside)
        {
            BeginMove(ParentPoint(e));
            e.Handled = true;
            return;
        }

        if (TryBeginResize(point, ParentPoint(e)))
        {
            e.Handled = true;
            return;
        }

        var cell = CellAt(point);
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) && _anchor is not null)
        {
            _focus = cell;
            _rangePending = false;
            _rangeSelecting = false;
            ApplySelectionVisuals();
            Focus();
            e.Handled = true;
            return;
        }

        _anchor = cell;
        _focus = cell;
        _rangePending = true;
        _rangeStart = point;
        ApplySelectionVisuals();
    }

    /// <summary>0 none, 1 column boundary, 2 row boundary.</summary>
    private (int Kind, int Index) BoundaryAt(Point point)
    {
        const double tolerance = 8;

        var nearestColumn = double.MaxValue;
        var columnIndex = -1;
        var accumulated = Pad + 1;
        for (var i = 0; i < _table.Columns.Count - 1; i++)
        {
            accumulated += _table.Columns[i];
            var distance = Math.Abs(point.X - accumulated);
            if (distance >= nearestColumn) continue;
            nearestColumn = distance;
            columnIndex = i;
        }

        var nearestRow = double.MaxValue;
        var rowIndex = -1;
        accumulated = DragBarHeight + 1;
        for (var i = 0; i < _table.Rows.Count - 1; i++)
        {
            accumulated += _table.Rows[i];
            var distance = Math.Abs(point.Y - accumulated);
            if (distance >= nearestRow) continue;
            nearestRow = distance;
            rowIndex = i;
        }

        if (nearestColumn > tolerance && nearestRow > tolerance) return (0, -1);
        if (nearestColumn <= nearestRow && columnIndex >= 0) return (1, columnIndex);
        return rowIndex >= 0 ? (2, rowIndex) : (0, -1);
    }

    /// <summary>Starts a column or row resize when the pointer is near a border.</summary>
    private bool TryBeginResize(Point point, Point parentPoint)
    {
        var (kind, index) = BoundaryAt(point);
        if (kind == 1)
        {
            _resizeMode = 1;
            _resizeIndex = index;
            _resizeOrigin = parentPoint.X;
            _resizeLeft = _table.Columns[index];
            _resizeRight = _table.Columns[index + 1];
            Mouse.OverrideCursor = Cursors.SizeWE;
            CaptureMouse();
            return true;
        }

        if (kind != 2) return false;
        _resizeMode = 2;
        _resizeIndex = index;
        _resizeOrigin = parentPoint.Y;
        _resizeLeft = _table.Rows[index];
        _resizeRight = _table.Rows[index + 1];
        Mouse.OverrideCursor = Cursors.SizeNS;
        CaptureMouse();
        return true;
    }

    private int FrameZone(Point point)
    {
        const double tolerance = 7;
        var zone = 0;
        var left = point.X >= Pad - tolerance && point.X <= Pad + tolerance;
        var right = point.X >= ActualWidth - Pad - tolerance && point.X <= ActualWidth - Pad + tolerance;
        var top = point.Y >= DragBarHeight - tolerance && point.Y <= DragBarHeight + tolerance;
        var bottom = point.Y >= ActualHeight - Pad - tolerance && point.Y <= ActualHeight - Pad + tolerance;
        var withinY = point.Y >= DragBarHeight - tolerance && point.Y <= ActualHeight - Pad + tolerance;
        var withinX = point.X >= Pad - tolerance && point.X <= ActualWidth - Pad + tolerance;

        if (withinY && left) zone |= 1;
        if (withinY && right) zone |= 2;
        if (withinX && top) zone |= 4;
        if (withinX && bottom) zone |= 8;
        return zone;
    }

    private static Cursor CursorForFrame(int zone)
    {
        var left = (zone & 1) != 0;
        var right = (zone & 2) != 0;
        var top = (zone & 4) != 0;
        var bottom = (zone & 8) != 0;
        if ((left && top) || (right && bottom)) return Cursors.SizeNWSE;
        if ((right && top) || (left && bottom)) return Cursors.SizeNESW;
        if (left || right) return Cursors.SizeWE;
        return Cursors.SizeNS;
    }

    private void BeginFrameScale(Point point, int zone)
    {
        _frameMode = zone;
        // Parent coordinates stay stable while the table itself is being moved
        // or resized. Local coordinates made left/top scaling chase the pointer
        // and visibly oscillate.
        _frameStart = point;
        _frameX = _model.X;
        _frameY = _model.Y;
        _frameWidth = Math.Max(1, _table.TotalWidth());
        _frameHeight = Math.Max(1, _table.TotalHeight());
        _frameColumns = new List<double>(_table.Columns);
        _frameRows = new List<double>(_table.Rows);
        Mouse.OverrideCursor = CursorForFrame(zone);
        CaptureMouse();
    }

    private void ScaleFrame(Point point)
    {
        var dx = point.X - _frameStart.X;
        var dy = point.Y - _frameStart.Y;
        var scaleX = 1.0;
        var scaleY = 1.0;

        if ((_frameMode & 2) != 0) scaleX = (_frameWidth + dx) / _frameWidth;
        else if ((_frameMode & 1) != 0) scaleX = (_frameWidth - dx) / _frameWidth;
        if ((_frameMode & 8) != 0) scaleY = (_frameHeight + dy) / _frameHeight;
        else if ((_frameMode & 4) != 0) scaleY = (_frameHeight - dy) / _frameHeight;

        var minScaleX = _frameColumns.Count > 0 ? 28.0 / _frameColumns.Min() : 1;
        var minScaleY = _frameRows.Count > 0 ? 18.0 / _frameRows.Min() : 1;
        scaleX = Math.Max(scaleX, Math.Max(0.05, minScaleX));
        scaleY = Math.Max(scaleY, Math.Max(0.05, minScaleY));

        for (var i = 0; i < _table.Columns.Count && i < _frameColumns.Count; i++)
        {
            _table.Columns[i] = Math.Max(28, Math.Round(_frameColumns[i] * scaleX, 1));
            if (i < _grid.ColumnDefinitions.Count)
                _grid.ColumnDefinitions[i].Width = new GridLength(_table.Columns[i]);
        }
        for (var i = 0; i < _table.Rows.Count && i < _frameRows.Count; i++)
        {
            _table.Rows[i] = Math.Max(18, Math.Round(_frameRows[i] * scaleY, 1));
            if (i < _grid.RowDefinitions.Count)
                _grid.RowDefinitions[i].Height = new GridLength(_table.Rows[i]);
        }

        var newWidth = _table.TotalWidth();
        var newHeight = _table.TotalHeight();
        if ((_frameMode & 1) != 0) _model.X = Math.Max(0, _frameX + _frameWidth - newWidth);
        if ((_frameMode & 4) != 0) _model.Y = Math.Max(0, _frameY + _frameHeight - newHeight);
        Canvas.SetLeft(this, _model.X);
        Canvas.SetTop(this, _model.Y);
        Width = newWidth + Pad * 2 + 2;
        Height = newHeight + Pad * 2 + DragBarHeight + 2;
    }

    private Point ParentPoint(MouseEventArgs e) =>
        e.GetPosition(Parent as UIElement ?? this);

    private void BeginMove(Point point)
    {
        _moving = true;
        _moved = false;
        _moveStart = point;
        _moveX = Canvas.GetLeft(this);
        _moveY = Canvas.GetTop(this);
        if (double.IsNaN(_moveX)) _moveX = _model.X;
        if (double.IsNaN(_moveY)) _moveY = _model.Y;
        Cursor = Cursors.SizeAll;
        CaptureMouse();
    }

    private void OnPreviewMove(object sender, MouseEventArgs e)
    {
        var local = e.GetPosition(this);

        if (e.LeftButton == MouseButtonState.Pressed && _rangePending)
        {
            if (Math.Abs(local.X - _rangeStart.X) > 4 || Math.Abs(local.Y - _rangeStart.Y) > 4)
            {
                _rangePending = false;
                _rangeSelecting = true;
                Mouse.OverrideCursor = Cursors.Arrow;
                CaptureMouse();
            }
        }

        if (_rangeSelecting)
        {
            if (e.LeftButton != MouseButtonState.Pressed) return;
            _focus = CellAt(local);
            ApplySelectionVisuals();
            e.Handled = true;
            return;
        }

        if (e.LeftButton != MouseButtonState.Pressed)
        {
            // Hover feedback: without this the user cannot tell where the table can
            // be resized or dragged.
            if (local.Y <= DragBarHeight)
            {
                Mouse.OverrideCursor = Cursors.SizeAll;
                return;
            }
            var zone = FrameZone(local);
            Mouse.OverrideCursor = zone != 0
                ? CursorForFrame(zone)
                : CursorForBoundary(local);
            return;
        }

        var parent = ParentPoint(e);
        if (_frameMode != 0)
        {
            ScaleFrame(parent);
            e.Handled = true;
            return;
        }

        if (_moving)
        {
            var movePoint = parent;
            var dx = movePoint.X - _moveStart.X;
            var dy = movePoint.Y - _moveStart.Y;
            if (!_moved && Math.Abs(dx) < 3 && Math.Abs(dy) < 3) return;
            _moved = true;
            _model.X = Math.Max(0, _moveX + dx);
            _model.Y = Math.Max(0, _moveY + dy);
            Canvas.SetLeft(this, _model.X);
            Canvas.SetTop(this, _model.Y);
            e.Handled = true;
            return;
        }

        if (_resizeMode == 1)
        {
            var dx = parent.X - _resizeOrigin;
            var left = Math.Max(28, _resizeLeft + dx);
            var right = Math.Max(28, _resizeRight - dx);
            _table.Columns[_resizeIndex] = left;
            _table.Columns[_resizeIndex + 1] = right;
            _grid.ColumnDefinitions[_resizeIndex].Width = new GridLength(left);
            _grid.ColumnDefinitions[_resizeIndex + 1].Width = new GridLength(right);
            Width = _table.TotalWidth() + Pad * 2 + 2;
            e.Handled = true;
        }
        else if (_resizeMode == 2)
        {
            var dy = parent.Y - _resizeOrigin;
            var top = Math.Max(18, _resizeLeft + dy);
            var bottom = Math.Max(18, _resizeRight - dy);
            _table.Rows[_resizeIndex] = top;
            _table.Rows[_resizeIndex + 1] = bottom;
            _grid.RowDefinitions[_resizeIndex].Height = new GridLength(top);
            _grid.RowDefinitions[_resizeIndex + 1].Height = new GridLength(bottom);
            Height = _table.TotalHeight() + Pad * 2 + DragBarHeight + 2;
            e.Handled = true;
        }
    }

    private Cursor? CursorForBoundary(Point point)
    {
        var (kind, _) = BoundaryAt(point);
        return kind switch
        {
            1 => Cursors.SizeWE,
            2 => Cursors.SizeNS,
            _ => null,
        };
    }

    private void OnPreviewUp(object sender, MouseButtonEventArgs e)
    {
        if (_rangeSelecting)
        {
            _rangeSelecting = false;
            _rangePending = false;
            Mouse.OverrideCursor = null;
            if (IsMouseCaptured) ReleaseMouseCapture();
            Focus();
            e.Handled = true;
            return;
        }
        _rangePending = false;

        if (_frameMode != 0)
        {
            _frameMode = 0;
            Mouse.OverrideCursor = null;
            if (IsMouseCaptured) ReleaseMouseCapture();
            NotifyChanged(true);
            e.Handled = true;
            return;
        }

        if (_resizeMode != 0)
        {
            _resizeMode = 0;
            Mouse.OverrideCursor = null;
            if (IsMouseCaptured) ReleaseMouseCapture();
            NotifyChanged(true);
            e.Handled = true;
            return;
        }

        if (!_moving) return;
        _moving = false;
        Cursor = Cursors.Arrow;
        Mouse.OverrideCursor = null;
        if (IsMouseCaptured) ReleaseMouseCapture();
        if (_moved) NotifyChanged(true);
        e.Handled = true;
    }

    private void ApplySelectionVisuals()
    {
        var accentSoft = (Brush)FindResource("AccentSoftBrush");
        if (_anchor is not { } anchor || _focus is not { } focus)
        {
            foreach (var box in _boxes) box.Background = Brushes.Transparent;
            return;
        }

        var row1 = Math.Min(anchor.Row, focus.Row);
        var row2 = Math.Max(anchor.Row, focus.Row);
        var col1 = Math.Min(anchor.Column, focus.Column);
        var col2 = Math.Max(anchor.Column, focus.Column);

        foreach (var pair in _boxMap)
        {
            var inside = pair.Key.Row >= row1 && pair.Key.Row <= row2 &&
                         pair.Key.Column >= col1 && pair.Key.Column <= col2;
            pair.Value.Background = inside ? accentSoft : Brushes.Transparent;
        }
    }

    // ── table commands ────────────────────────────────────────────────

    private (int Row1, int Row2, int Column1, int Column2) SelectionRange()
    {
        var anchor = _anchor ?? (0, 0);
        var focus = _focus ?? anchor;
        return (Math.Min(anchor.Row, focus.Row), Math.Max(anchor.Row, focus.Row),
            Math.Min(anchor.Column, focus.Column), Math.Max(anchor.Column, focus.Column));
    }

    public void InsertRow(bool below)
    {
        var range = SelectionRange();
        var index = below ? range.Row2 + 1 : range.Row1;
        _table.Rows.Insert(Math.Min(index, _table.Rows.Count), 32);
        foreach (var cell in _table.Cells.Where(c => c.Row >= index)) cell.Row++;
        for (var c = 0; c < _table.Columns.Count; c++)
            if (_table.CellCovering(index, c) is null)
                _table.Cells.Add(new TableCellModel { Row = index, Column = c });
        _table.EnsureGrid(_table.Rows.Count, _table.Columns.Count);
        Build();
        NotifyChanged(true);
    }

    public void InsertColumn(bool right)
    {
        var range = SelectionRange();
        var index = right ? range.Column2 + 1 : range.Column1;
        _table.Columns.Insert(Math.Min(index, _table.Columns.Count), 96);
        foreach (var cell in _table.Cells.Where(c => c.Column >= index)) cell.Column++;
        for (var r = 0; r < _table.Rows.Count; r++)
            if (_table.CellCovering(r, index) is null)
                _table.Cells.Add(new TableCellModel { Row = r, Column = index });
        _table.EnsureGrid(_table.Rows.Count, _table.Columns.Count);
        Build();
        NotifyChanged(true);
    }

    public void DeleteRows()
    {
        if (_table.Rows.Count <= 1) return;
        var range = SelectionRange();
        for (var row = range.Row2; row >= range.Row1; row--)
        {
            if (_table.Rows.Count <= 1) break;
            _table.Rows.RemoveAt(row);
            _table.Cells.RemoveAll(c => c.Row == row);
            foreach (var cell in _table.Cells.Where(c => c.Row > row)) cell.Row--;
        }
        _table.EnsureGrid(_table.Rows.Count, _table.Columns.Count);
        Build();
        NotifyChanged(true);
    }

    public void DeleteColumns()
    {
        if (_table.Columns.Count <= 1) return;
        var range = SelectionRange();
        for (var column = range.Column2; column >= range.Column1; column--)
        {
            if (_table.Columns.Count <= 1) break;
            _table.Columns.RemoveAt(column);
            _table.Cells.RemoveAll(c => c.Column == column);
            foreach (var cell in _table.Cells.Where(c => c.Column > column)) cell.Column--;
        }
        _table.EnsureGrid(_table.Rows.Count, _table.Columns.Count);
        Build();
        NotifyChanged(true);
    }

    public void MergeCells()
    {
        var range = SelectionRange();
        if (range.Row1 == range.Row2 && range.Column1 == range.Column2) return;
        var target = _table.CellCovering(range.Row1, range.Column1) ??
                     new TableCellModel { Row = range.Row1, Column = range.Column1 };
        var parts = new List<string>();
        if (!string.IsNullOrEmpty(target.Text)) parts.Add(target.Text);

        foreach (var cell in _table.Cells.ToList())
        {
            if (ReferenceEquals(cell, target)) continue;
            var covers = cell.Row >= range.Row1 && cell.Row <= range.Row2 &&
                         cell.Column >= range.Column1 && cell.Column <= range.Column2;
            if (!covers) continue;
            if (!string.IsNullOrWhiteSpace(cell.Text)) parts.Add(cell.Text);
            _table.Cells.Remove(cell);
        }

        target.Row = range.Row1;
        target.Column = range.Column1;
        target.RowSpan = range.Row2 - range.Row1 + 1;
        target.ColumnSpan = range.Column2 - range.Column1 + 1;
        target.Text = string.Join("\n", parts);
        if (!_table.Cells.Contains(target)) _table.Cells.Add(target);

        _table.EnsureGrid(_table.Rows.Count, _table.Columns.Count);
        _anchor = (target.Row, target.Column);
        _focus = _anchor;
        Build();
        NotifyChanged(true);
    }

    public void SplitCell()
    {
        var anchor = _anchor ?? (0, 0);
        var cell = _table.CellCovering(anchor.Row, anchor.Column);
        if (cell is null || (cell.RowSpan <= 1 && cell.ColumnSpan <= 1)) return;
        var rowSpan = Math.Max(1, cell.RowSpan);
        var columnSpan = Math.Max(1, cell.ColumnSpan);
        cell.RowSpan = 1;
        cell.ColumnSpan = 1;
        for (var r = cell.Row; r < cell.Row + rowSpan; r++)
        for (var c = cell.Column; c < cell.Column + columnSpan; c++)
            if (r != cell.Row || c != cell.Column)
                _table.Cells.Add(new TableCellModel { Row = r, Column = c });
        _table.EnsureGrid(_table.Rows.Count, _table.Columns.Count);
        Build();
        NotifyChanged(true);
    }

    public void DistributeColumns()
    {
        if (_table.Columns.Count == 0) return;
        var total = _table.TotalWidth();
        var each = Math.Max(40, Math.Round(total / _table.Columns.Count));
        for (var i = 0; i < _table.Columns.Count; i++) _table.Columns[i] = each;
        Build();
        NotifyChanged(true);
    }

    public void DistributeRows()
    {
        if (_table.Rows.Count == 0) return;
        var total = _table.TotalHeight();
        var each = Math.Max(24, Math.Round(total / _table.Rows.Count));
        for (var i = 0; i < _table.Rows.Count; i++) _table.Rows[i] = each;
        Build();
        NotifyChanged(true);
    }

    private void OnTableKeyDown(object sender, KeyEventArgs e)
    {
        if ((Keyboard.Modifiers & ModifierKeys.Control) == 0) return;
        var range = SelectionRange();
        var multi = range.Row2 > range.Row1 || range.Column2 > range.Column1;
        if (!multi) return;

        if (e.Key == Key.C)
        {
            CopyRange();
            e.Handled = true;
        }
        else if (e.Key == Key.X)
        {
            CopyRange();
            ClearRange(range);
            e.Handled = true;
        }
        else if (e.Key == Key.V && Clipboard.ContainsText())
        {
            PasteRange(range);
            e.Handled = true;
        }
    }

    /// <summary>
    /// Table cells live in a private model, so the JSON seen by the database has to
    /// be refreshed before every change notification. Without this, cell text and
    /// row/column edits were reverted the next time the note opened.
    /// </summary>
    private void NotifyChanged(bool geometry)
    {
        _model.Width = Width;
        _model.Height = Height;
        _model.Payload = _table.ToJson();
        _changed(_model, geometry);
    }

    private void CopyRange()
    {
        var range = SelectionRange();
        var text = new StringBuilder();
        for (var row = range.Row1; row <= range.Row2; row++)
        {
            if (row > range.Row1) text.Append('\n');
            for (var column = range.Column1; column <= range.Column2; column++)
            {
                if (column > range.Column1) text.Append('\t');
                text.Append(_table.CellCovering(row, column)?.Text ?? string.Empty);
            }
        }
        try { Clipboard.SetText(text.ToString()); }
        catch { /* Clipboard can be unavailable while another app owns it. */ }
    }

    private void ClearRange((int Row1, int Row2, int Column1, int Column2) range)
    {
        var touched = new HashSet<TableCellModel>();
        for (var row = range.Row1; row <= range.Row2; row++)
        for (var column = range.Column1; column <= range.Column2; column++)
        {
            var cell = _table.CellCovering(row, column);
            if (cell is not null) touched.Add(cell);
        }
        foreach (var cell in touched) cell.Text = string.Empty;
        Build();
        FocusCell(range.Row1, range.Column1);
        NotifyChanged(true);
    }

    private void PasteRange((int Row1, int Row2, int Column1, int Column2) range)
    {
        string[] lines;
        try { lines = Clipboard.GetText().Replace("\r\n", "\n").Replace('\r', '\n').Split('\n'); }
        catch { return; }
        if (lines.Length == 0) return;

        var cells = lines.Select(line => line.Split('\t')).ToArray();
        var values = cells.Length == 1
            ? Enumerable.Repeat(cells[0], range.Row2 - range.Row1 + 1)
                .Select(row => Enumerable.Repeat(row[0], range.Column2 - range.Column1 + 1).ToArray())
                .ToArray()
            : cells;

        var width = values.Max(row => row.Length);
        var height = values.Length;
        while (_table.Columns.Count < range.Column1 + width) _table.Columns.Add(96);
        while (_table.Rows.Count < range.Row1 + height) _table.Rows.Add(32);
        _table.EnsureGrid(_table.Rows.Count, _table.Columns.Count);

        for (var row = 0; row < height; row++)
        for (var column = 0; column < values[row].Length; column++)
        {
            var cell = _table.CellCovering(range.Row1 + row, range.Column1 + column);
            if (cell is not null) cell.Text = values[row][column];
        }

        Build();
        FocusCell(range.Row1, range.Column1);
        NotifyChanged(true);
    }

    private void FocusCell(int row, int column)
    {
        var cell = _table.CellCovering(row, column);
        if (cell is not null && _boxMap.TryGetValue((cell.Row, cell.Column), out var box))
        {
            box.Focus();
            box.CaretIndex = box.Text.Length;
        }
    }

    private bool CellInSelection((int Row, int Column) cell)
    {
        var range = SelectionRange();
        return cell.Row >= range.Row1 && cell.Row <= range.Row2 &&
               cell.Column >= range.Column1 && cell.Column <= range.Column2;
    }

    public (int Rows, int Columns) Size => (_table.Rows.Count, _table.Columns.Count);

    private void OnRightDown(object sender, MouseButtonEventArgs e)
    {
        _selected(_model);
        var cell = CellAt(e.GetPosition(this));
        if (!CellInSelection(cell))
        {
            _anchor = cell;
            _focus = cell;
        }
        ApplySelectionVisuals();

        var menu = new ContextMenu();
        menu.Items.Add(Item("複製儲存格", CopyRange));
        menu.Items.Add(Item("剪下儲存格", () => { CopyRange(); ClearRange(SelectionRange()); }));
        menu.Items.Add(Item("貼上儲存格", () => PasteRange(SelectionRange())));
        menu.Items.Add(new Separator());
        menu.Items.Add(Item("插入列（上方）", () => InsertRow(false)));
        menu.Items.Add(Item("插入列（下方）", () => InsertRow(true)));
        menu.Items.Add(Item("刪除列", DeleteRows));
        menu.Items.Add(new Separator());
        menu.Items.Add(Item("插入欄（左側）", () => InsertColumn(false)));
        menu.Items.Add(Item("插入欄（右側）", () => InsertColumn(true)));
        menu.Items.Add(Item("刪除欄", DeleteColumns));
        menu.Items.Add(new Separator());
        menu.Items.Add(Item("合併儲存格", MergeCells));
        menu.Items.Add(Item("分割儲存格", SplitCell));
        menu.Items.Add(new Separator());
        menu.Items.Add(Item("平均分配欄寬", DistributeColumns));
        menu.Items.Add(Item("平均分配列高", DistributeRows));
        menu.Items.Add(new Separator());
        var remove = Item("刪除表格", () => _removed?.Invoke(_model));
        menu.Items.Add(remove);

        menu.PlacementTarget = this;
        menu.Placement = System.Windows.Controls.Primitives.PlacementMode.MousePoint;
        menu.IsOpen = true;
        e.Handled = true;
    }

    private Action<NoteObject>? _removed;

    public void AttachRemove(Action<NoteObject> remove) => _removed = remove;

    private static MenuItem Item(string header, Action action)
    {
        var item = new MenuItem { Header = header };
        item.Click += (_, _) => action();
        return item;
    }
}
