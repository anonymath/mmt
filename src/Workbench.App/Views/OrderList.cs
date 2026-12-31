using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Workbench.App.Sprites;

namespace Workbench.App.Views;

/// <summary>左ボタンで引くと並べ替え、右ボタンで引くと範囲選択、右クリックだけならメニューになる一覧。</summary>
internal sealed class OrderList : SpriteListView.Rows
{
    private Point? _from;
    /// <summary>引き始めた行。</summary>
    private object? _pressed;
    private bool _isMoving, _isSwept;
    private int _to;
    private Line? _line;
    private DispatcherTimer? _edge;

    public OrderList()
    {
        // 型が違うと、ListBox の見た目は自動では付かない。
        SetResourceReference(StyleProperty, typeof(ListBox));
        (SelectionMode, HorizontalContentAlignment) = (SelectionMode.Extended, HorizontalAlignment.Stretch);
        ScrollViewer.SetHorizontalScrollBarVisibility(this, ScrollBarVisibility.Disabled);
        VirtualizingPanel.SetScrollUnit(this, ScrollUnit.Item);
    }

    /// <summary>選んである行を、並んでいる順に。</summary>
    public List<object> Chosen => [.. Items.Cast<object>().Where(SelectedItems.Contains)];

    /// <summary>選んだ行を動かす。2つ目は、その行の前に入れる番号 (最後なら件数)。</summary>
    public event Action<List<object>, int>? Moved;
    public event Action? Removing;

    protected override MouseButton Sweep => MouseButton.Right;
    protected override void OnSwept() => _isSwept = true;

    protected override void OnPreviewMouseDown(MouseButtonEventArgs e)
    {
        base.OnPreviewMouseDown(e);
        _isSwept = false;
        Quit();
        if (e.ChangedButton != MouseButton.Left || e.ClickCount > 1 || Keyboard.Modifiers != ModifierKeys.None || e.OriginalSource is not DependencyObject at || ContainerFromElement(at) is not ListBoxItem row) return;
        (_from, _pressed) = (e.GetPosition(this), row.Content);
        // まとめて選んであるものを引く時は、ここで1つに選び直させない。
        if (!row.IsSelected || SelectedItems.Count < 2) return;
        row.Focus();
        e.Handled = true;
    }

    protected override void OnPreviewMouseMove(MouseEventArgs e)
    {
        base.OnPreviewMouseMove(e);
        if (_from is not { } from) return;
        if (e.LeftButton != MouseButtonState.Pressed) { Quit(); return; }
        // 一覧が元から持つ、引いた行を次々に選ぶ動きを止める。
        e.Handled = true;
        var now = e.GetPosition(this);
        if (!_isMoving)
        {
            if (Math.Abs(now.Y - from.Y) < SystemParameters.MinimumVerticalDragDistance && Math.Abs(now.X - from.X) < SystemParameters.MinimumHorizontalDragDistance) return;
            if (!Mouse.Capture((IInputElement)VisualTreeHelper.GetChild(this, 0), CaptureMode.SubTree)) { Quit(); return; }
            _isMoving = true;
            if (AdornerLayer.GetAdornerLayer(this) is { } layer) layer.Add(_line = new Line(this));
            _edge = new DispatcherTimer(TimeSpan.FromMilliseconds(60), DispatcherPriority.Input, (_, _) => Roll(), Dispatcher);
        }
        Aim(now);
    }

    protected override void OnPreviewMouseUp(MouseButtonEventArgs e)
    {
        base.OnPreviewMouseUp(e);
        if (e.ChangedButton != MouseButton.Left || _from is null) return;
        var (isMoving, pressed, to) = (_isMoving, _pressed, _to);
        Quit();
        if (isMoving) Moved?.Invoke(Chosen, to);
        else if (pressed is not null && SelectedItems.Count > 1) Choose([pressed]);
    }

    protected override void OnLostMouseCapture(MouseEventArgs e) { base.OnLostMouseCapture(e); if (_isMoving && !IsMouseCaptureWithin) Quit(); }

    protected override void OnContextMenuOpening(ContextMenuEventArgs e)
    {
        // 引いて選んだ直後は、メニューを出さない。
        if (_isSwept) e.Handled = true;
        _isSwept = false;
        base.OnContextMenuOpening(e);
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        base.OnPreviewKeyDown(e);
        if (_isMoving && e.Key == Key.Escape) { Quit(); e.Handled = true; }
        else if (e.Key == Key.Delete && SelectedItems.Count > 0) { Removing?.Invoke(); e.Handled = true; }
        // 引けない時のための、Alt+↑ と Alt+↓。
        else if (Keyboard.Modifiers == ModifierKeys.Alt && e.SystemKey is Key.Up or Key.Down && Chosen is { Count: > 0 } chosen)
        {
            Moved?.Invoke(chosen, e.SystemKey == Key.Up ? Math.Max(0, Items.IndexOf(chosen[0]) - 1) : Math.Min(Items.Count, Items.IndexOf(chosen[^1]) + 2));
            e.Handled = true;
        }
    }

    private void Quit()
    {
        var isMoving = _isMoving;
        (_from, _pressed, _isMoving) = (null, null, false);
        _edge?.Stop();
        if (_line is not null) AdornerLayer.GetAdornerLayer(this)?.Remove(_line);
        _line = null;
        if (isMoving && IsMouseCaptureWithin) Mouse.Capture(null);
    }

    /// <summary>一覧の上か下まで引いている間は、その向きへ送る。</summary>
    private void Roll()
    {
        var at = Mouse.GetPosition(this);
        if (at.Y > 4 && at.Y < ActualHeight - 4 || Items.Count == 0) return;
        ScrollIntoView(Items[Math.Clamp(_to + (at.Y <= 4 ? -1 : 0), 0, Items.Count - 1)]);
        UpdateLayout();
        Aim(at);
    }

    /// <summary>行の上半分ならその前、下半分ならその後ろに入れる。</summary>
    private void Aim(Point at)
    {
        var row = IndexAt(at);
        if (row < 0 || ItemContainerGenerator.ContainerFromIndex(row) is not ListBoxItem shown) return;
        var top = shown.TranslatePoint(default, this).Y;
        var isAfter = at.Y > top + shown.ActualHeight / 2;
        _to = row + (isAfter ? 1 : 0);
        _line?.Show(Math.Clamp(top + (isAfter ? shown.ActualHeight : 0), 1, ActualHeight - 1));
    }

    /// <summary>並べ替えたあとの一覧。</summary>
    /// <param name="before">この番号の行の前に入れる。</param>
    public static List<T> Rearrange<T>(IReadOnlyList<T> all, IReadOnlyCollection<T> moved, int before) where T : notnull
        => [.. all.Take(before).Where(x => !moved.Contains(x)), .. moved, .. all.Skip(before).Where(x => !moved.Contains(x))];

    private sealed class Line : Adorner
    {
        private double _y;
        public Line(UIElement list) : base(list) => IsHitTestVisible = false;
        public void Show(double y) { _y = y; InvalidateVisual(); }
        protected override void OnRender(DrawingContext drawing) => drawing.DrawRectangle((Brush)Application.Current.Resources["Accent"], null, new Rect(2, _y - 1, Math.Max(0, AdornedElement.RenderSize.Width - 4), 2));
    }
}
