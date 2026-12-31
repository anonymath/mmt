using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;

namespace Workbench.App.Views;

/// <summary>分け方の控え。</summary>
/// <param name="Leaf">分けていない1枚の名前。分けている所では null。</param>
/// <param name="Below">上下に分けているか。</param>
/// <param name="Share">1つ目の広さの割合。</param>
/// <param name="Fixed">窓を広げても変えない広さ。正なら1つ目、負なら2つ目の広さ。0ならどちらも割合。</param>
/// <param name="Tabs">重ねている時の、全部の名前。Leaf はその中で見せているもの。</param>
public sealed record SplitLayout(string? Leaf, bool Below = false, double Share = .5, SplitLayout? First = null, SplitLayout? Second = null, double Fixed = 0, List<string>? Tabs = null)
{
    [System.Text.Json.Serialization.JsonIgnore]
    public IEnumerable<string> Names => Tabs ?? (Leaf is not null ? [Leaf] : (First?.Names ?? []).Concat(Second?.Names ?? []));
}

/// <summary>中身を左右か上下に、いくつにも分ける欄。境目は引いて動かせる。</summary>
public sealed class Splits : Decorator
{
    public const double Gap = 6;

    private sealed class Pair : Grid
    {
        public readonly Decorator First = new(), Second = new();
        public readonly bool Below;
        private readonly DefinitionBase _a, _b;

        public Pair(bool below, double share, double fixedSize, Action resized)
        {
            Below = below;
            share = Math.Clamp(share, .02, .98);
            _a = Define(fixedSize > 0 ? new(fixedSize) : new(fixedSize < 0 ? 1 : share, GridUnitType.Star));
            Define(new(Gap));
            _b = Define(fixedSize < 0 ? new(-fixedSize) : new(fixedSize > 0 ? 1 : 1 - share, GridUnitType.Star));
            var bar = Bar(below);
            // GridSplitter は、残りを埋める側の最小を見ずに隣を広げるので、引く間だけ上限を付ける。
            bar.DragStarted += (_, _) =>
            {
                var both = Actual(_a) + Actual(_b);
                SetMax(_a, Math.Max(MinOf(_a), both - MinOf(_b)));
                SetMax(_b, Math.Max(MinOf(_b), both - MinOf(_a)));
            };
            bar.DragCompleted += (_, _) =>
            {
                UpdateLayout();
                foreach (var side in new[] { _a, _b })
                {
                    if (!SizeOf(side).IsStar) SetSize(side, new(Actual(side)));
                    SetMax(side, double.PositiveInfinity);
                }
                resized();
            };
            UIElement[] parts = [First, bar, Second];
            for (var i = 0; i < 3; i++)
            {
                if (below) SetRow(parts[i], i); else SetColumn(parts[i], i);
                Children.Add(parts[i]);
            }
        }

        private DefinitionBase Define(GridLength size)
        {
            if (Below) { RowDefinitions.Add(new RowDefinition { Height = size }); return RowDefinitions[^1]; }
            ColumnDefinitions.Add(new ColumnDefinition { Width = size });
            return ColumnDefinitions[^1];
        }

        private static double Actual(DefinitionBase at) => at is RowDefinition row ? row.ActualHeight : ((ColumnDefinition)at).ActualWidth;
        private static double MinOf(DefinitionBase at) => at is RowDefinition row ? row.MinHeight : ((ColumnDefinition)at).MinWidth;
        private static GridLength SizeOf(DefinitionBase at) => at is RowDefinition row ? row.Height : ((ColumnDefinition)at).Width;
        private static void SetSize(DefinitionBase at, GridLength size) => at.SetValue(at is RowDefinition ? RowDefinition.HeightProperty : ColumnDefinition.WidthProperty, size);
        private static void SetMax(DefinitionBase at, double max) => at.SetValue(at is RowDefinition ? RowDefinition.MaxHeightProperty : ColumnDefinition.MaxWidthProperty, max);
        private static void SetMin(DefinitionBase at, double min) => at.SetValue(at is RowDefinition ? RowDefinition.MinHeightProperty : ColumnDefinition.MinWidthProperty, min);

        public double Fixed => !SizeOf(_a).IsStar ? SizeOf(_a).Value : !SizeOf(_b).IsStar ? -SizeOf(_b).Value : 0;

        public double Share
        {
            get
            {
                // 狭くて縮めている間の、見かけの広さは使わない。
                var (a, b) = Fixed == 0 ? (SizeOf(_a).Value, SizeOf(_b).Value) : (1, 1);
                return a / (a + b);
            }
        }

        /// <summary>中身の最小を境目に伝え、全体でつぶさずに出せる最小を返す。</summary>
        public Size Measure(Size first, Size second)
        {
            double Along(Size s) => Below ? s.Height : s.Width;
            SetMin(_a, Along(first));
            SetMin(_b, Along(second));
            var along = Gap + Math.Max(Along(first), SizeOf(_a).IsStar ? 0 : SizeOf(_a).Value) + Math.Max(Along(second), SizeOf(_b).IsStar ? 0 : SizeOf(_b).Value);
            return Below ? new(Math.Max(first.Width, second.Width), along) : new(along, Math.Max(first.Height, second.Height));
        }
    }

    /// <summary>引いて動かせる境目。</summary>
    private static GridSplitter Bar(bool below) => new()
    {
        Focusable = false, ResizeBehavior = GridResizeBehavior.PreviousAndNext, ResizeDirection = below ? GridResizeDirection.Rows : GridResizeDirection.Columns,
        HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Stretch,
    };

    /// <summary>利用者が境目を動かした。</summary>
    public event Action? Resized;

    /// <summary>1枚をつぶさずに出せる最小。</summary>
    public Func<FrameworkElement, Size> LeastOf { get; init; } = _ => new(100, 60);

    public IEnumerable<FrameworkElement> Leaves => Under(Child);
    private static IEnumerable<FrameworkElement> Under(UIElement? at) => at is Pair p ? Under(p.First.Child).Concat(Under(p.Second.Child)) : at is FrameworkElement leaf ? [leaf] : [];

    /// <summary>分け方が変わった時と、1枚の中身が変わった時に呼ぶ。</summary>
    public void Measure()
    {
        Size Of(UIElement? at) => at is Pair p ? p.Measure(Of(p.First.Child), Of(p.Second.Child)) : at is FrameworkElement leaf ? LeastOf(leaf) : default;
        var least = Of(Child);
        (MinWidth, MinHeight) = (least.Width, least.Height);
    }

    private Pair MakePair(bool below, double share, double fixedSize) => new(below, share, fixedSize, () => { Measure(); Resized?.Invoke(); });

    /// <param name="beside">これを2つに分ける。null なら全体の隣に足す。</param>
    /// <param name="isFirst">左か上に足す。</param>
    public void Add(UIElement added, bool below, UIElement? beside = null, bool isFirst = false, double share = .5, double fixedSize = 0)
    {
        var slot = beside is null ? this : (Decorator)((FrameworkElement)beside).Parent;
        var old = slot.Child;
        if (old is null) slot.Child = added;
        else
        {
            slot.Child = null;
            var pair = MakePair(below, share, fixedSize);
            (pair.First.Child, pair.Second.Child) = isFirst ? (added, old) : (old, added);
            slot.Child = pair;
        }
        Measure();
    }

    /// <summary>1枚を外し、隣が空いた所まで広がる。</summary>
    public void Remove(FrameworkElement leaf)
    {
        var slot = (Decorator)leaf.Parent;
        slot.Child = null;
        if (slot != this)
        {
            var pair = (Pair)slot.Parent;
            var rest = slot == pair.First ? pair.Second : pair.First;
            var (kept, outer) = (rest.Child, (Decorator)pair.Parent);
            rest.Child = null;
            outer.Child = kept;
        }
        Measure();
    }

    /// <summary>分け方を保ったまま、全部を外す。</summary>
    public UIElement? TakeAll()
    {
        var all = Child;
        Child = null;
        Measure();
        return all;
    }

    /// <summary>この何枚かを全部含む、一番小さなまとまり。</summary>
    public UIElement? Around(IReadOnlyCollection<FrameworkElement> leaves)
    {
        if (leaves.Count == 0) return null;
        UIElement? at = Child, found = null;
        while (at is not null && leaves.All(Under(at).Contains))
        {
            found = at;
            at = at is not Pair p ? null : Under(p.First.Child).Contains(leaves.First()) ? p.First.Child : p.Second.Child;
        }
        return found;
    }

    /// <param name="write">1枚の控えを作る。</param>
    public SplitLayout? Save(Func<FrameworkElement, SplitLayout> write)
    {
        SplitLayout Of(UIElement at) => at is Pair p ? new(null, p.Below, p.Share, Of(p.First.Child), Of(p.Second.Child), p.Fixed) : write((FrameworkElement)at);
        return Child is null ? null : Of(Child);
    }

    /// <param name="make">控えから1枚を作る。もうないものは null を返せば、詰めて並べる。</param>
    public void Load(SplitLayout? layout, Func<SplitLayout, FrameworkElement?> make)
    {
        FrameworkElement? Of(SplitLayout? at)
        {
            if (at is null) return null;
            if (at.Leaf is not null) return make(at);
            var (first, second) = (Of(at.First), Of(at.Second));
            if (first is null || second is null) return first ?? second;
            var pair = MakePair(at.Below, at.Share, at.Fixed);
            (pair.First.Child, pair.Second.Child) = (first, second);
            return pair;
        }
        Child = null;
        Child = Of(layout);
        Measure();
    }

    /// <summary>狭い所では、欄をつぶさずに引いて見られるようにする。</summary>
    public ScrollViewer Fit()
    {
        var holder = new Border { Child = this };
        var scroll = new ScrollViewer { HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false, Content = holder };
        void Bind(DependencyProperty to, object from, string path) => holder.SetBinding(to, new Binding(path) { Source = from, FallbackValue = 0.0, TargetNullValue = 0.0 });
        Bind(WidthProperty, scroll, "ViewportWidth");
        Bind(HeightProperty, scroll, "ViewportHeight");
        Bind(MinWidthProperty, this, "MinWidth");
        Bind(MinHeightProperty, this, "MinHeight");
        // 一覧が選んだ行を見せようとするたびに、画面ごと横へずれないようにする。
        holder.RequestBringIntoView += (_, e) => e.Handled |= !holder.IsKeyboardFocusWithin;
        return scroll;
    }
}
