using System.Windows;
using System.Windows.Automation;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Workbench.Debug;
using Workbench.Formats;

namespace Workbench.App;

/// <summary>キャラセレクトのマス目。値は持たず、した操作だけを知らせる。</summary>
public sealed class SelectGrid : FrameworkElement
{
    private const string Moved = "MMT select cell";
    private readonly int _columns, _rows;
    private Point? _from;
    /// <summary>右ボタンか Shift で囲み始めたマス。</summary>
    private int _anchor;
    private int? _over;
    private bool _isFraming;

    public SelectGrid(SelectScreen screen)
    {
        (_columns, _rows) = (screen.Columns, screen.Rows);
        (Focusable, AllowDrop, FocusVisualStyle) = (true, true, null);
        RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.HighQuality);
        AutomationProperties.SetAutomationId(this, "SelectGrid");
        SetBinding(AutomationProperties.NameProperty, Loc.Bind("Sel_Screen"));
    }

    public int Room => _columns * _rows;
    public IReadOnlyList<SelectCell> Cells { get; private set; } = [];
    public HashSet<int> Selected { get; private set; } = [0];
    public Func<SelectCell, BitmapSource?> Picture { get; set; } = _ => null;
    public Func<SelectCell, bool> IsMissing { get; set; } = _ => false;
    public double Size { get; private set; } = 16;

    public event Action? SelectionChanged;
    /// <summary>マスを引いて、ほかのマスに落とした。</summary>
    public event Action<int, int>? Swapped;
    /// <summary>一覧のキャラを、マスに落とした。</summary>
    public event Action<string, int>? Dropped;
    public event Action? Cleared;

    /// <summary>画面に入りきらない登録があれば、その下に続けて見せる。</summary>
    private int Lines => Math.Max(_rows, (Cells.Count + _columns - 1) / _columns);

    public void Show(IReadOnlyList<SelectCell> cells) { Cells = cells; InvalidateMeasure(); InvalidateVisual(); }
    public void Resize(double size) { Size = size; InvalidateMeasure(); InvalidateVisual(); }
    public void Choose(IEnumerable<int> cells) { Selected = [.. cells]; InvalidateVisual(); SelectionChanged?.Invoke(); }

    public Rect AreaOf(int index) => new(index % _columns * Size, index / _columns * Size, Size, Size);
    private int? IndexAt(Point at) => at.X >= 0 && at.Y >= 0 && at.X < _columns * Size && at.Y < Lines * Size ? (int)(at.Y / Size) * _columns + (int)(at.X / Size) : null;
    private SelectCell CellAt(int index) => index < Cells.Count ? Cells[index] : SelectCell.Blank;

    protected override Size MeasureOverride(Size available) => new(_columns * Size + 1, Lines * Size + 1);

    protected override void OnRender(DrawingContext dc)
    {
        var (edge, chosen, aim) = (new Pen(AppColors.Brush("Line"), 1), new Pen(AppColors.Brush("Accent"), 2), new Pen(AppColors.Brush("Fore"), 2));
        dc.DrawRectangle(AppColors.Brush("Back"), null, new Rect(RenderSize));
        for (var i = 0; i < Lines * _columns; i++)
        {
            var (area, cell) = (AreaOf(i), CellAt(i));
            if (i >= Room) dc.PushOpacity(.4);
            dc.DrawRectangle(cell.Kind == SelectKind.Blank ? null : IsMissing(cell) ? AppColors.Brush("Red") : AppColors.Brush("Raise"), edge, area);
            var inside = Rect.Inflate(area, -1, -1);
            if (cell.Kind == SelectKind.Random) Write("?");
            else if (Picture(cell) is { } picture)
            {
                var scale = Math.Min(inside.Width / picture.PixelWidth, inside.Height / picture.PixelHeight);
                var (w, h) = (picture.PixelWidth * scale, picture.PixelHeight * scale);
                dc.DrawImage(picture, new Rect(inside.X + (inside.Width - w) / 2, inside.Y + (inside.Height - h) / 2, w, h));
            }
            else if (cell.Kind != SelectKind.Blank) Write(IsMissing(cell) ? "×" : cell.Name.Split('/', '\\').LastOrDefault(""));
            if (i >= Room) dc.Pop();

            void Write(string text)
            {
                var made = new FormattedText(text, System.Globalization.CultureInfo.CurrentCulture, FlowDirection.LeftToRight, new Typeface("Segoe UI"), Math.Clamp(Size / 4, 7, 14), AppColors.Brush("Fore"), 1)
                    { MaxTextWidth = Math.Max(1, inside.Width), MaxTextHeight = Math.Max(1, inside.Height), TextAlignment = TextAlignment.Center, Trimming = TextTrimming.CharacterEllipsis };
                dc.DrawText(made, new Point(inside.X, inside.Y + (inside.Height - made.Height) / 2));
            }
        }
        foreach (var i in Selected.Where(i => i < Lines * _columns)) dc.DrawRectangle(null, chosen, AreaOf(i));
        if (_over is { } over) dc.DrawRectangle(null, aim, AreaOf(over));
    }

    private void Frame(int to)
    {
        var (left, right) = (Math.Min(_anchor % _columns, to % _columns), Math.Max(_anchor % _columns, to % _columns));
        var (top, bottom) = (Math.Min(_anchor / _columns, to / _columns), Math.Max(_anchor / _columns, to / _columns));
        HashSet<int> framed = [.. from y in Enumerable.Range(top, bottom - top + 1) from x in Enumerable.Range(left, right - left + 1) select y * _columns + x];
        if (!framed.SetEquals(Selected)) Choose(framed);
    }

    protected override void OnMouseDown(MouseButtonEventArgs e)
    {
        Focus();
        if (IndexAt(e.GetPosition(this)) is not { } at || e.ChangedButton is not (MouseButton.Left or MouseButton.Right)) return;
        e.Handled = true;
        if (e.ChangedButton == MouseButton.Right) { _isFraming = true; CaptureMouse(); }
        if (Keyboard.Modifiers == ModifierKeys.Shift) { Frame(at); return; }
        _anchor = at;
        if (e.ChangedButton == MouseButton.Left && Keyboard.Modifiers == ModifierKeys.Control) { Choose(Selected.Contains(at) ? Selected.Where(i => i != at) : Selected.Append(at)); return; }
        Choose([at]);
        if (e.ChangedButton == MouseButton.Left && CellAt(at).Kind != SelectKind.Blank) _from = e.GetPosition(this);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        var at = e.GetPosition(this);
        if (_isFraming) { if (IndexAt(at) is { } to) Frame(to); return; }
        ToolTip = IndexAt(at) is { } on && CellAt(on).Names.ToList() is { Count: > 0 } names ? string.Join("\n", names) : null;
        if (e.LeftButton != MouseButtonState.Pressed) _from = null;
        if (_from is not { } from || (at - from) is var far && Math.Abs(far.X) < SystemParameters.MinimumHorizontalDragDistance && Math.Abs(far.Y) < SystemParameters.MinimumVerticalDragDistance) return;
        _from = null;
        DragDrop.DoDragDrop(this, new DataObject(Moved, _anchor), DragDropEffects.Move);
        Aim(null);
    }

    protected override void OnMouseUp(MouseButtonEventArgs e) { _from = null; if (_isFraming) ReleaseMouseCapture(); }
    protected override void OnLostMouseCapture(MouseEventArgs e) => _isFraming = false;

    private void Aim(int? at) { if (_over != at) { _over = at; InvalidateVisual(); } }

    protected override void OnDragOver(DragEventArgs e)
    {
        var at = IndexAt(e.GetPosition(this));
        e.Effects = at is null ? DragDropEffects.None : e.Data.GetDataPresent(Moved) ? DragDropEffects.Move : e.Data.GetDataPresent(CharacterTree.Dragged) ? DragDropEffects.Copy : DragDropEffects.None;
        Aim(e.Effects == DragDropEffects.None ? null : at);
        e.Handled = true;
    }

    protected override void OnDragLeave(DragEventArgs e) => Aim(null);

    protected override void OnDrop(DragEventArgs e)
    {
        Aim(null);
        e.Handled = true;
        if (IndexAt(e.GetPosition(this)) is not { } at) return;
        if (e.Data.GetData(Moved) is int from) { if (from != at) Swapped?.Invoke(from, at); }
        else if (e.Data.GetData(CharacterTree.Dragged) is string path) Dropped?.Invoke(path, at);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        var step = e.Key switch { Key.Left => -1, Key.Right => 1, Key.Up => -_columns, Key.Down => _columns, _ => 0 };
        if (step != 0)
        {
            if (_anchor + step is var to && to >= 0 && to < Lines * _columns) { _anchor = to; Choose([to]); BringIntoView(AreaOf(to)); }
        }
        else if (e.Key == Key.Delete) Cleared?.Invoke();
        else if (e.Key == Key.A && Keyboard.Modifiers == ModifierKeys.Control) Choose(Enumerable.Range(0, Lines * _columns));
        else return;
        e.Handled = true;
    }
}
