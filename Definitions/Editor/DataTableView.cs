using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.VisualTree;
using SaintCoinach.Schema.Editing;
using SaintCoinach.Schema.GameData;

namespace Godbert.Definitions.Editor;

/// <summary>
/// Rows × columns view of a whole sheet, drawn directly: only the visible cells are formatted and
/// drawn, so sheets with 60k rows or 2000 columns scroll smoothly. Rows scroll by whole rows,
/// columns by pixels. The first column shows the row id and stays in place.
/// </summary>
public sealed class DataTableView : Control
{
    public static readonly StyledProperty<CellFormatter?> FormatterProperty = AvaloniaProperty.Register<
        DataTableView,
        CellFormatter?
    >(nameof(Formatter));

    /// <summary>Header text per column (our names); null entries show the column number.</summary>
    public static readonly StyledProperty<IReadOnlyList<string?>?> HeadersProperty =
        AvaloniaProperty.Register<DataTableView, IReadOnlyList<string?>?>(nameof(Headers));

    public static readonly StyledProperty<int> SelectedColumnProperty = AvaloniaProperty.Register<
        DataTableView,
        int
    >(nameof(SelectedColumn), -1, defaultBindingMode: Avalonia.Data.BindingMode.TwoWay);

    public static readonly StyledProperty<int> SelectedRowProperty = AvaloniaProperty.Register<
        DataTableView,
        int
    >(nameof(SelectedRow), -1, defaultBindingMode: Avalonia.Data.BindingMode.TwoWay);

    public static readonly StyledProperty<IBrush?> ForegroundProperty =
        TextElement.ForegroundProperty.AddOwner<DataTableView>();

    public static readonly StyledProperty<double> FontSizeProperty =
        TextElement.FontSizeProperty.AddOwner<DataTableView>();

    public static readonly StyledProperty<FontFamily> FontFamilyProperty =
        TextElement.FontFamilyProperty.AddOwner<DataTableView>();

    private const double RowHeight = 22;
    private const double HeaderHeight = 38;
    private const double IdWidth = 90;
    private const double CellPadding = 6;

    private readonly ScrollBar _vertical = new()
    {
        Orientation = Orientation.Vertical,
        AllowAutoHide = false,
    };
    private readonly ScrollBar _horizontal = new()
    {
        Orientation = Orientation.Horizontal,
        AllowAutoHide = false,
    };
    private double[] _columnX = [0];
    private int _dragFrom = -1;
    private int _dragTo = -1;

    /// <summary>A column header was dragged onto another column: (from, to).</summary>
    public event Action<int, int>? ColumnDragged;

    /// <summary>Text to start a header rename with (null: the column cannot be renamed).</summary>
    public Func<int, string?>? HeaderRenameText { get; set; }

    /// <summary>A header was renamed in place (double-click): (column, new name).</summary>
    public event Action<int, string>? HeaderRenamed;

    private readonly TextBox _headerEditor = new() { IsVisible = false, Padding = new Thickness(4, 1) };
    private int _editColumn = -1;

    static DataTableView()
    {
        AffectsRender<DataTableView>(SelectedColumnProperty, SelectedRowProperty, ForegroundProperty);
        FocusableProperty.OverrideDefaultValue<DataTableView>(true);
        ClipToBoundsProperty.OverrideDefaultValue<DataTableView>(true);
    }

    public DataTableView()
    {
        VisualChildren.Add(_vertical);
        VisualChildren.Add(_horizontal);
        LogicalChildren.Add(_vertical);
        LogicalChildren.Add(_horizontal);
        _vertical.ValueChanged += (_, _) => InvalidateVisual();
        _horizontal.ValueChanged += (_, _) =>
        {
            InvalidateVisual();
            if (_editColumn >= 0)
                InvalidateArrange();
        };
        VisualChildren.Add(_headerEditor);
        LogicalChildren.Add(_headerEditor);
        _headerEditor.KeyDown += (_, e) =>
        {
            if (e.Key is Key.Enter or Key.Escape)
            {
                EndHeaderEdit(e.Key == Key.Enter);
                e.Handled = true;
            }
        };
        _headerEditor.LostFocus += (_, _) => EndHeaderEdit(true);
        DoubleTapped += (_, e) =>
        {
            var p = e.GetPosition(this);
            if (p.Y >= HeaderHeight || p.X < IdWidth || Info is not { } info)
                return;
            var col = ColumnAt(p.X);
            if (col < 0 || col >= info.Columns || HeaderRenameText?.Invoke(col) is not { } text)
                return;
            _dragFrom = -1;
            _editColumn = col;
            _headerEditor.Text = text;
            _headerEditor.IsVisible = true;
            InvalidateArrange();
            Avalonia.Threading.Dispatcher.UIThread.Post(() =>
            {
                _headerEditor.Focus();
                _headerEditor.SelectAll();
            });
            e.Handled = true;
        };
    }

    public CellFormatter? Formatter
    {
        get => GetValue(FormatterProperty);
        set => SetValue(FormatterProperty, value);
    }

    public IReadOnlyList<string?>? Headers
    {
        get => GetValue(HeadersProperty);
        set => SetValue(HeadersProperty, value);
    }

    public int SelectedColumn
    {
        get => GetValue(SelectedColumnProperty);
        set => SetValue(SelectedColumnProperty, value);
    }

    public int SelectedRow
    {
        get => GetValue(SelectedRowProperty);
        set => SetValue(SelectedRowProperty, value);
    }

    public IBrush? Foreground
    {
        get => GetValue(ForegroundProperty);
        set => SetValue(ForegroundProperty, value);
    }

    public double FontSize
    {
        get => GetValue(FontSizeProperty);
        set => SetValue(FontSizeProperty, value);
    }

    public FontFamily FontFamily
    {
        get => GetValue(FontFamilyProperty);
        set => SetValue(FontFamilyProperty, value);
    }

    private ExcelTableInfo? Info => Formatter is { } f ? new ExcelTableInfo(f) : null;

    private readonly record struct ExcelTableInfo(CellFormatter Formatter)
    {
        public int Rows => Formatter.Table.RowCount;
        public int Columns => Formatter.Table.ColumnCount;
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == FormatterProperty || change.Property == HeadersProperty)
        {
            // Same table, new definition (after an edit): keep the scroll position.
            var sameTable =
                change.Property == HeadersProperty
                || (change.OldValue as CellFormatter)?.Table == (change.NewValue as CellFormatter)?.Table;
            ComputeColumnWidths();
            if (!sameTable)
            {
                _vertical.Value = 0;
                _horizontal.Value = 0;
            }
            UpdateScrollBars();
            InvalidateVisual();
        }
        else if (change.Property == SelectedColumnProperty)
            ScrollColumnIntoView(SelectedColumn);
        else if (change.Property == SelectedRowProperty)
            ScrollRowIntoView(SelectedRow);
    }

    // ---------- layout ----------

    private Size ViewSize =>
        new(
            Math.Max(0, Bounds.Width - _vertical.DesiredSize.Width),
            Math.Max(0, Bounds.Height - _horizontal.DesiredSize.Height)
        );

    private int VisibleRows => Math.Max(1, (int)((ViewSize.Height - HeaderHeight) / RowHeight));

    protected override Size MeasureOverride(Size availableSize)
    {
        _vertical.Measure(availableSize);
        _horizontal.Measure(availableSize);
        return new Size(
            double.IsInfinity(availableSize.Width) ? 400 : availableSize.Width,
            double.IsInfinity(availableSize.Height) ? 300 : availableSize.Height
        );
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var vw = _vertical.DesiredSize.Width;
        var hh = _horizontal.DesiredSize.Height;
        _vertical.Arrange(new Rect(finalSize.Width - vw, 0, vw, Math.Max(0, finalSize.Height - hh)));
        _horizontal.Arrange(new Rect(0, finalSize.Height - hh, Math.Max(0, finalSize.Width - vw), hh));
        if (_editColumn >= 0 && _editColumn + 1 < _columnX.Length)
        {
            var x = IdWidth + _columnX[_editColumn] - _horizontal.Value;
            var w = Math.Max(160, _columnX[_editColumn + 1] - _columnX[_editColumn]);
            _headerEditor.Measure(new Size(w, HeaderHeight));
            _headerEditor.Arrange(new Rect(Math.Max(IdWidth, x), 2, w, 24));
        }
        else
            _headerEditor.Arrange(new Rect(0, 0, 0, 0));
        UpdateScrollBars(finalSize);
        return finalSize;
    }

    private void UpdateScrollBars(Size? size = null)
    {
        var s = size ?? Bounds.Size;
        var viewW = Math.Max(0, s.Width - _vertical.DesiredSize.Width - IdWidth);
        var viewH = Math.Max(0, s.Height - _horizontal.DesiredSize.Height - HeaderHeight);
        var rows = Info?.Rows ?? 0;
        var visibleRows = Math.Max(1, (int)(viewH / RowHeight));
        _vertical.Minimum = 0;
        _vertical.Maximum = Math.Max(0, rows - visibleRows);
        _vertical.ViewportSize = visibleRows;
        _vertical.SmallChange = 1;
        _vertical.LargeChange = visibleRows;
        var totalW = _columnX[^1];
        _horizontal.Minimum = 0;
        _horizontal.Maximum = Math.Max(0, totalW - viewW);
        _horizontal.ViewportSize = viewW;
        _horizontal.SmallChange = 40;
        _horizontal.LargeChange = Math.Max(40, viewW * 0.8);
    }

    /// <summary>Estimates column widths from the header and the first rows (CJK counts double), without measuring text.</summary>
    private void ComputeColumnWidths()
    {
        if (Info is not { } info)
        {
            _columnX = [0];
            return;
        }
        var em = FontSize;
        var x = new double[info.Columns + 1];
        var sampleRows = Math.Min(info.Rows, 40);
        for (var c = 0; c < info.Columns; c++)
        {
            var w = Estimate(HeaderName(c), em);
            for (var r = 0; r < sampleRows; r++)
                w = Math.Max(w, Estimate(info.Formatter.Format(r, c), em));
            x[c + 1] = x[c] + Math.Clamp(w + CellPadding * 2, 48, 320);
        }
        _columnX = x;
    }

    private static double Estimate(string text, double em)
    {
        double w = 0;
        foreach (var ch in text)
            w += ch >= 0x2E80 ? em : em * 0.56;
        return w;
    }

    private string HeaderName(int column)
    {
        var headers = Headers;
        return headers != null && column < headers.Count && !string.IsNullOrEmpty(headers[column])
            ? headers[column]!
            : $"Col {column}";
    }

    // ---------- drawing ----------

    public override void Render(DrawingContext context)
    {
        var view = ViewSize;
        var fg = Foreground ?? Brushes.White;
        var fgColor = fg is ISolidColorBrush sc ? sc.Color : Colors.White;
        var grid = new Pen(new SolidColorBrush(fgColor, 0.12), 1);
        var headerBg = new SolidColorBrush(fgColor, 0.08);
        var altBg = new SolidColorBrush(fgColor, 0.03);
        var selColBg = new SolidColorBrush(Color.FromArgb(0x30, 0x21, 0x96, 0xF3));
        var selRowBg = new SolidColorBrush(Color.FromArgb(0x30, 0x4C, 0xAF, 0x50));
        var dim = new SolidColorBrush(fgColor, 0.55);
        var typeface = new Typeface(FontFamily);
        var small = FontSize * 0.85;

        context.FillRectangle(Brushes.Transparent, new Rect(0, 0, view.Width, view.Height));
        if (Info is not { } info)
            return;

        var firstRow = (int)_vertical.Value;
        var rowCount = Math.Min(info.Rows - firstRow, VisibleRows + 1);
        var scrollX = _horizontal.Value;
        var dataLeft = IdWidth;
        var dataWidth = Math.Max(0, view.Width - IdWidth);

        // visible column range
        var firstCol = Math.Max(0, Array.BinarySearch(_columnX, scrollX) is var i && i >= 0 ? i : ~i - 1);
        var lastCol = firstCol;
        while (lastCol < info.Columns && _columnX[lastCol] - scrollX < dataWidth)
            lastCol++;

        // header background + row backgrounds
        context.FillRectangle(headerBg, new Rect(0, 0, view.Width, HeaderHeight));
        for (var r = 0; r < rowCount; r++)
        {
            var y = HeaderHeight + r * RowHeight;
            var row = firstRow + r;
            if (row == SelectedRow)
                context.FillRectangle(selRowBg, new Rect(0, y, view.Width, RowHeight));
            else if (row % 2 == 1)
                context.FillRectangle(altBg, new Rect(0, y, view.Width, RowHeight));
        }

        using (context.PushClip(new Rect(dataLeft, 0, dataWidth, view.Height)))
        {
            for (var c = firstCol; c < lastCol; c++)
            {
                var x = dataLeft + _columnX[c] - scrollX;
                var w = _columnX[c + 1] - _columnX[c];
                if (c == SelectedColumn)
                    context.FillRectangle(selColBg, new Rect(x, 0, w, HeaderHeight + rowCount * RowHeight));
                using (context.PushClip(new Rect(x, 0, w - 1, view.Height)))
                {
                    DrawText(
                        context,
                        HeaderName(c),
                        typeface,
                        FontSize,
                        fg,
                        x + CellPadding,
                        3,
                        FontWeight.SemiBold
                    );
                    var col = info.Formatter.Table.Header.Columns[c];
                    DrawText(
                        context,
                        $"{c} · {col.Type.ToName()} · @{col.Offset}",
                        typeface,
                        small,
                        dim,
                        x + CellPadding,
                        20
                    );
                    for (var r = 0; r < rowCount; r++)
                    {
                        var text = info.Formatter.Format(firstRow + r, c);
                        if (text.Length > 0)
                            DrawText(
                                context,
                                text,
                                typeface,
                                FontSize,
                                fg,
                                x + CellPadding,
                                HeaderHeight + r * RowHeight + 3
                            );
                    }
                }
                context.DrawLine(
                    grid,
                    new Point(x + w - 0.5, 0),
                    new Point(x + w - 0.5, HeaderHeight + rowCount * RowHeight)
                );
            }
        }

        // where a dragged header would land
        if (_dragFrom >= 0 && _dragTo >= 0 && _dragTo < info.Columns)
        {
            var edge = _dragTo < _dragFrom ? _columnX[_dragTo] : _columnX[_dragTo + 1];
            var x = dataLeft + edge - scrollX;
            context.DrawLine(
                new Pen(new SolidColorBrush(Color.FromRgb(0xFB, 0x8C, 0x00)), 3),
                new Point(x, 0),
                new Point(x, view.Height)
            );
        }

        // frozen id column
        context.FillRectangle(headerBg, new Rect(0, 0, IdWidth, HeaderHeight + rowCount * RowHeight));
        DrawText(context, "Row", typeface, FontSize, fg, CellPadding, 3, FontWeight.SemiBold);
        DrawText(context, $"{info.Rows} rows", typeface, small, dim, CellPadding, 20);
        for (var r = 0; r < rowCount; r++)
        {
            var row = firstRow + r;
            var t = info.Formatter.Table;
            var id = t.SubRowId(row) is { } sub
                ? $"{t.RowId(row)}.{sub}"
                : t.RowId(row).ToString(CultureInfo.InvariantCulture);
            DrawText(context, id, typeface, FontSize, dim, CellPadding, HeaderHeight + r * RowHeight + 3);
        }
        context.DrawLine(grid, new Point(IdWidth - 0.5, 0), new Point(IdWidth - 0.5, view.Height));
        context.DrawLine(grid, new Point(0, HeaderHeight - 0.5), new Point(view.Width, HeaderHeight - 0.5));
    }

    private static void DrawText(
        DrawingContext context,
        string text,
        Typeface typeface,
        double size,
        IBrush brush,
        double x,
        double y,
        FontWeight weight = FontWeight.Normal
    )
    {
        var tf = weight == FontWeight.Normal ? typeface : new Typeface(typeface.FontFamily, weight: weight);
        var ft = new FormattedText(
            text,
            CultureInfo.CurrentCulture,
            FlowDirection.LeftToRight,
            tf,
            size,
            brush
        )
        {
            MaxLineCount = 1,
        };
        context.DrawText(ft, new Point(x, y));
    }

    // ---------- input ----------

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        if (e.KeyModifiers.HasFlag(KeyModifiers.Shift) || e.Delta.X != 0)
        {
            var dx = e.Delta.X != 0 ? -e.Delta.X : -e.Delta.Y;
            _horizontal.Value = Math.Clamp(_horizontal.Value + dx * 80, 0, _horizontal.Maximum);
        }
        else
            _vertical.Value = Math.Clamp(_vertical.Value - e.Delta.Y * 3, 0, _vertical.Maximum);
        e.Handled = true;
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (e.Source is Visual v && (v == _headerEditor || v.FindAncestorOfType<TextBox>() == _headerEditor))
            return;
        Focus();
        if (Info is not { } info)
            return;
        var p = e.GetPosition(this);
        var view = ViewSize;
        if (p.X > view.Width || p.Y > view.Height)
            return;
        if (p.X >= IdWidth)
        {
            var col = ColumnAt(p.X);
            if (col >= 0 && col < info.Columns)
            {
                SelectedColumn = col;
                if (p.Y < HeaderHeight && e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
                {
                    _dragFrom = col;
                    _dragTo = -1;
                    e.Pointer.Capture(this);
                }
            }
        }
        if (p.Y >= HeaderHeight)
        {
            var row = (int)_vertical.Value + (int)((p.Y - HeaderHeight) / RowHeight);
            if (row < info.Rows)
                SelectedRow = row;
        }
        e.Handled = true;
    }

    internal void EndHeaderEdit(bool commit)
    {
        if (_editColumn < 0)
            return;
        var (column, text) = (_editColumn, _headerEditor.Text ?? "");
        _editColumn = -1;
        _headerEditor.IsVisible = false;
        InvalidateArrange();
        Focus();
        if (commit)
            HeaderRenamed?.Invoke(column, text);
    }

    private int ColumnAt(double viewX)
    {
        var x = viewX - IdWidth + _horizontal.Value;
        var idx = Array.BinarySearch(_columnX, x);
        return Math.Min(idx >= 0 ? idx : ~idx - 1, _columnX.Length - 2);
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (_dragFrom < 0)
            return;
        var p = e.GetPosition(this);
        var col = Math.Max(0, ColumnAt(Math.Max(IdWidth, p.X)));
        // auto-scroll near the edges
        if (p.X > ViewSize.Width - 20)
            _horizontal.Value = Math.Min(_horizontal.Maximum, _horizontal.Value + 30);
        else if (p.X < IdWidth + 20)
            _horizontal.Value = Math.Max(0, _horizontal.Value - 30);
        var to = col == _dragFrom ? -1 : col;
        if (to != _dragTo)
        {
            _dragTo = to;
            InvalidateVisual();
        }
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (_dragFrom < 0)
            return;
        var (from, to) = (_dragFrom, _dragTo);
        _dragFrom = _dragTo = -1;
        e.Pointer.Capture(null);
        InvalidateVisual();
        if (to >= 0 && to != from)
            ColumnDragged?.Invoke(from, to);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (Info is not { } info)
            return;
        var row = Math.Max(0, SelectedRow);
        var col = Math.Max(0, SelectedColumn);
        switch (e.Key)
        {
            case Key.Up:
                row--;
                break;
            case Key.Down:
                row++;
                break;
            case Key.Left:
                col--;
                break;
            case Key.Right:
                col++;
                break;
            case Key.PageUp:
                row -= VisibleRows;
                break;
            case Key.PageDown:
                row += VisibleRows;
                break;
            case Key.Home:
                if (e.KeyModifiers.HasFlag(KeyModifiers.Control))
                    row = 0;
                else
                    col = 0;
                break;
            case Key.End:
                if (e.KeyModifiers.HasFlag(KeyModifiers.Control))
                    row = info.Rows - 1;
                else
                    col = info.Columns - 1;
                break;
            default:
                return;
        }
        SelectedRow = Math.Clamp(row, 0, info.Rows - 1);
        SelectedColumn = Math.Clamp(col, 0, info.Columns - 1);
        e.Handled = true;
    }

    private void ScrollColumnIntoView(int column)
    {
        if (Info is not { } info || column < 0 || column >= info.Columns)
        {
            InvalidateVisual();
            return;
        }
        var viewW = Math.Max(0, ViewSize.Width - IdWidth);
        var left = _columnX[column];
        var right = _columnX[column + 1];
        if (left < _horizontal.Value)
            _horizontal.Value = left;
        else if (right > _horizontal.Value + viewW)
            _horizontal.Value = Math.Min(_horizontal.Maximum, right - viewW);
        InvalidateVisual();
    }

    private void ScrollRowIntoView(int row)
    {
        if (Info is not { } info || row < 0 || row >= info.Rows)
        {
            InvalidateVisual();
            return;
        }
        if (row < _vertical.Value)
            _vertical.Value = row;
        else if (row >= _vertical.Value + VisibleRows)
            _vertical.Value = Math.Min(_vertical.Maximum, row - VisibleRows + 1);
        InvalidateVisual();
    }

    /// <summary>Jumps to the row with this id (or the nearest following one).</summary>
    public void GoToRowId(uint id)
    {
        if (Formatter is not { } f)
            return;
        var t = f.Table;
        int lo = 0,
            hi = t.RowCount - 1,
            found = t.RowCount - 1;
        while (lo <= hi)
        {
            var mid = (lo + hi) / 2;
            if (t.RowId(mid) >= id)
            {
                found = mid;
                hi = mid - 1;
            }
            else
                lo = mid + 1;
        }
        SelectedRow = found;
    }
}
