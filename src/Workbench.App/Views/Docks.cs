using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Workbench.App.Sprites;

namespace Workbench.App.Views;

/// <summary>1画面の欄の控え。名前は欄の見出し。</summary>
public sealed class PanelLayout
{
    public HashSet<string> Hidden { get; set; } = [];
    /// <summary>null なら最初の並び。</summary>
    public SplitLayout? Tree { get; set; }
    /// <summary>β5までの控え: 変えた広さと、別の窓にした欄。読んで引き継いだら空にする。</summary>
    public Dictionary<string, double> Widths { get; set; } = [];
    public Dictionary<string, double> Heights { get; set; } = [];
    public Dictionary<string, ScreenPlace> Windows { get; set; } = [];
}

/// <summary>
/// 欄の置き場所をまとめて持つ。欄は「画面/見出し」の名前で扱い、どの画面にも、ツールの中のウインドウにも置ける。
/// ファイル1つのウインドウは「code/DEFの場所|ファイルの場所」。
/// </summary>
/// <param name="owner">ツールの窓。</param>
/// <param name="area">ツールの作業場所。</param>
/// <param name="stored">しまったウインドウのボタンを並べる所。</param>
/// <param name="create">欄の中身を作る。もう出せない欄なら null。</param>
/// <param name="canShow">控えに残っていた欄を、今も出せるか。</param>
/// <param name="show">画面を切り替える。</param>
/// <param name="made">ウインドウを作った。表示する前に呼ぶ。</param>
/// <param name="touched">その画面の欄を触った。</param>
/// <param name="changed">置き場所が変わった。</param>
public sealed class Docks(Window owner, FrameworkElement area, Panel stored, AppSettings settings, Func<string, FrameworkElement?> create, Func<string, bool> canShow, Action<string> dropped,
    Action<string> show, Action<FloatWindow> made, Action<string> touched, Action changed)
{
    private readonly Dictionary<string, Splits> _roots = [];
    private readonly Dictionary<string, FrameworkElement> _views = [];
    /// <summary>後ろにあるほど手前に出ている。</summary>
    private readonly List<FloatWindow> _floats = [];
    private bool _isReady;

    public static string IdOf(string screen, string title) => screen + "/" + title;
    public static string FileId(string def, string path) => IdOf("code", def + "|" + path);
    public static string ScreenOf(string id) => id[..id.IndexOf('/')];
    public static string TitleOf(string id) => id[(id.IndexOf('/') + 1)..];
    public static bool IsFile(string id) => id.Contains('|');
    public static string PathOf(string id) => id[(id.IndexOf('|') + 1)..];

    public IReadOnlyList<FloatWindow> Floats => _floats;
    public Splits RootOf(string screen) => _roots[screen];
    private static IEnumerable<TabPane> PanesOf(Splits splits) => splits.Leaves.OfType<TabPane>();
    private static IEnumerable<string> IdsOf(Splits splits) => PanesOf(splits).SelectMany(p => p.Ids);
    private IEnumerable<Splits> Hosts => _roots.Values.Concat(_floats.Select(f => f.Splits));
    private Splits? HostOf(string id) => Hosts.FirstOrDefault(h => IdsOf(h).Contains(id));
    private Splits HostOf(TabPane pane) => Hosts.First(h => h.Leaves.Contains(pane));
    private TabPane? PaneOf(string id) => Hosts.SelectMany(PanesOf).FirstOrDefault(p => p.Ids.Contains(id));
    private FloatWindow? FloatOf(string id) => _floats.Find(f => IdsOf(f.Splits).Contains(id));

    /// <summary>その欄が、自分の画面にあるか。</summary>
    public bool IsHome(string id) => IdsOf(_roots[ScreenOf(id)]).Contains(id) && !IsFile(id);
    public bool IsOut(string id) => !IsHome(id) && PaneOf(id) is not null;
    /// <summary>その画面の欄が、ウインドウかほかの画面にあるか。</summary>
    public bool Has(string screen) => Hosts.Any(h => h != _roots[screen] && IdsOf(h).Any(id => ScreenOf(id) == screen));
    public bool IsEmpty(string screen) => !_roots[screen].Leaves.Any();
    public bool IsIn(string screen, string other) => IdsOf(_roots[screen]).Any(id => ScreenOf(id) == other);

    private static bool IsAlone(Splits splits) => splits.Leaves.Count() == 1 && PanesOf(splits).Single().Ids.Count == 1;
    /// <summary>ウインドウの見出しが、欄の見出しを兼ねるか。</summary>
    public bool HasOwnBar(TabPane pane) => _floats.Any(f => f.Splits.Leaves.Contains(pane) && IsAlone(f.Splits));
    public bool CanFloat(TabPane pane) => !HasOwnBar(pane);

    public FrameworkElement ViewOf(string id)
    {
        if (_views.TryGetValue(id, out var view)) return view;
        if (create(id) is not { } made)
        {
            var none = Ui.Text("NotBuilt");
            none.HorizontalAlignment = HorizontalAlignment.Center;
            made = none;
        }
        return _views[id] = made;
    }

    /// <param name="at">置いてある所。自分の画面の外では、どの画面の欄かも書く。</param>
    public string NameOf(string id, TabPane at)
    {
        if (IsFile(id)) return (_views.GetValueOrDefault(id) as CodeView)?.Title ?? System.IO.Path.GetFileName(PathOf(id));
        var name = Loc.Current[TitleOf(id)];
        return _roots[ScreenOf(id)].Leaves.Contains(at) ? name : $"{name} - {Loc.Current["Screen_" + ScreenOf(id)]}";
    }

    public void Touch(string id) => touched(ScreenOf(id));

    // ---- 並び ----

    /// <summary>画面を1つ用意する。並びは Restore で入れる。</summary>
    public Splits AddRoot(ScreenDef screen)
    {
        var least = screen.Columns.SelectMany(c => c.Panels.Select(p => (Id: IdOf(screen.Id, p.Title), Size: new Size(Measure(c.Size, 100).Min, Measure(p.Size, 60).Min)))).ToDictionary(p => p.Id, p => p.Size);
        var root = new Splits
        {
            LeastOf = leaf => leaf is TabPane pane ? new(pane.Ids.Max(id => least.TryGetValue(id, out var s) ? s.Width : 100), pane.Ids.Max(id => least.TryGetValue(id, out var s) ? s.Height : 60)) : default,
        };
        root.Resized += Save;
        return _roots[screen.Id] = root;
    }

    private static (double Size, bool IsShare, double Min) Measure(string text, double least)
    {
        var parts = text.Split(':');
        var number = parts[0].TrimEnd('*');
        return (number.Length == 0 ? 1 : double.Parse(number, CultureInfo.InvariantCulture), parts[0].EndsWith('*'), parts.Length > 1 ? double.Parse(parts[1], CultureInfo.InvariantCulture) : least);
    }

    /// <summary>最初の並び。</summary>
    /// <param name="old">β5までに変えた広さがあれば、それを使う。</param>
    public static SplitLayout Default(ScreenDef screen, PanelLayout? old = null)
    {
        static (SplitLayout, double, bool) Part(SplitLayout layout, string text, double? changed)
        {
            var (size, isShare, _) = Measure(text, 0);
            return (layout, changed is { } c && double.IsFinite(c) && c > 0 ? c : size, isShare);
        }
        return Line(false, [.. screen.Columns.Select(c => Part(
            Line(true, [.. c.Panels.Select(p => Part(new(IdOf(screen.Id, p.Title)), p.Size, old?.Heights.TryGetValue(p.Title, out var h) == true ? h : null))]),
            c.Size, old?.Widths.TryGetValue(c.Panels[0].Title, out var w) == true ? w : null))]);

        // 広さの決まったものを、外側から順に分ける。
        static SplitLayout Line(bool below, List<(SplitLayout Layout, double Size, bool IsShare)> parts)
        {
            if (parts.Count == 1) return parts[0].Layout;
            if (!parts[0].IsShare) return new(null, below, First: parts[0].Layout, Second: Line(below, parts[1..]), Fixed: parts[0].Size);
            if (!parts[^1].IsShare) return new(null, below, First: Line(below, parts[..^1]), Second: parts[^1].Layout, Fixed: -parts[^1].Size);
            return new(null, below, parts[0].Size / parts.Where(p => p.IsShare).Sum(p => p.Size), parts[0].Layout, Line(below, parts[1..]));
        }
    }

    private PanelLayout LayoutOf(string screen) => settings.Panels.TryGetValue(screen, out var layout) ? layout : settings.Panels[screen] = new();

    /// <summary>今の置き場所から外す。空になったウインドウは閉じる。</summary>
    private void Take(string id)
    {
        if (PaneOf(id) is not { } pane) return;
        var host = HostOf(pane);
        if (IsHome(id)) settings.Homes[id] = Remember(id, host.Save(Write)!);
        pane.Remove(id);
        if (pane.Ids.Count > 0) { host.Measure(); return; }
        host.Remove(pane);
        if (_floats.Find(f => f.Splits == host) is { } window && !host.Leaves.Any()) CloseWindow(window);
    }

    /// <summary>
    /// 外す前の並び。先に外した欄の控えが今も使えるなら、それを一緒に使う。続けて外した欄どうしの並びも戻せる。
    /// </summary>
    private SplitLayout Remember(string id, SplitLayout now)
    {
        HashSet<string> names = [.. now.Names];
        return settings.Homes.Where(h => ScreenOf(h.Key) == ScreenOf(id)).Select(h => h.Value).FirstOrDefault(h => h.Names.Contains(id) && IsSame(Only(h, names), now)) ?? now;
    }

    /// <summary>その欄だけを残した並び。</summary>
    private static SplitLayout? Only(SplitLayout at, HashSet<string> names)
    {
        if (at.First is null || at.Second is null)
        {
            var left = at.Names.Where(names.Contains).ToList();
            return left.Count == 0 ? null : new(left[0], Tabs: left.Count > 1 ? left : null);
        }
        var (first, second) = (Only(at.First, names), Only(at.Second, names));
        return first is null || second is null ? first ?? second : at with { First = first, Second = second };
    }

    private static bool IsSame(SplitLayout? a, SplitLayout? b) => a is null || b is null ? a == b : a.First is null || b.First is null ? a.First == b.First && a.Names.SequenceEqual(b.Names)
        : a.Below == b.Below && Math.Abs(a.Fixed - b.Fixed) < 1 && (a.Fixed != 0 || Math.Abs(a.Share - b.Share) < .002) && IsSame(a.First, b.First) && IsSame(a.Second, b.Second);

    private void CloseWindow(FloatWindow window)
    {
        _floats.Remove(window);
        // 前にあるまま閉じると、Windowsがほかのアプリの窓を前に出すことがある。
        if (window.IsActive) owner.Activate();
        window.Close();
    }

    /// <summary>自分の画面へ戻す。控えた場所がもうなければ、最初の並びで近い所。</summary>
    private void PutHome(string id)
    {
        Take(id);
        if (IsFile(id)) { if (_views.Remove(id, out var view)) (view as CodeView)?.Close(); return; }
        var screen = ScreenOf(id);
        var root = _roots[screen];
        var homes = Places(id, Default(ScreenDef.All.First(s => s.Id == screen)));
        if (settings.Homes.Remove(id, out var kept) && kept.Names.Contains(id)) homes = Places(id, kept).Concat(homes);
        foreach (var home in homes)
        {
            var beside = PanesOf(root).Where(p => p.Ids.Any(home.Beside.Contains)).ToList();
            if (beside.Count == 0) continue;
            if (home.IsTab) beside[0].Add(id);
            else root.Add(new TabPane(this, [id]), home.Below, root.Around(beside), home.IsFirst, home.Share, home.Fixed);
            root.Measure();
            return;
        }
        root.Add(new TabPane(this, [id]), below: false);
    }

    /// <param name="Beside">隣にあった欄。</param>
    /// <param name="IsTab">隣ではなく、重なっていた。</param>
    private sealed record Spot(List<string> Beside, bool IsTab, bool Below = false, bool IsFirst = false, double Share = .5, double Fixed = 0);

    /// <summary>並びの中での場所を、一番近い隣から順に。</summary>
    private static IEnumerable<Spot> Places(string id, SplitLayout at)
    {
        if (at.First is null || at.Second is null) return at.Tabs is { Count: > 1 } tabs ? [new([.. tabs.Where(t => t != id)], IsTab: true)] : [];
        var isFirst = at.First.Names.Contains(id);
        return Places(id, isFirst ? at.First : at.Second).Append(new([.. (isFirst ? at.Second : at.First).Names], false, at.Below, isFirst, at.Share, at.Fixed));
    }

    // ---- 操作 ----

    /// <summary>ウインドウにする時の大きさ。</summary>
    private Size SizeFor(string id, TabPane? pane) => pane is { ActualWidth: > 0 } ? new(Math.Max(300, Math.Min(pane.ActualWidth, area.ActualWidth * .7)), Math.Max(240, Math.Min(pane.ActualHeight, area.ActualHeight * .8)))
        : IsFile(id) ? new(620, 460) : new(380, 320);

    /// <summary>ツールの中のウインドウにする。</summary>
    /// <param name="corner">作業場所の左上から数えた、左上の角。null なら今ある所の少し下。</param>
    public void Float(string id, Point? corner = null)
    {
        var pane = PaneOf(id);
        var size = SizeFor(id, pane);
        var at = corner ?? (pane is { IsVisible: true } ? area.PointFromScreen(pane.PointToScreen(new Point(24, 24))) : new(120 + 28 * _floats.Count, 60 + 28 * _floats.Count));
        settings.Panels.GetValueOrDefault(ScreenOf(id))?.Hidden.Remove(TitleOf(id));
        Take(id);
        var window = MakeWindow(new(at, size));
        window.Splits.Add(new TabPane(this, [id]), below: false);
        Open(window);
        Settle();
    }

    /// <summary>画面の欄を、並びを保ったまま1つのウインドウにする。</summary>
    public void FloatScreen(string screen)
    {
        var root = _roots[screen];
        if (IsEmpty(screen)) return;
        var tree = root.Save(Write)!;
        foreach (var id in tree.Names.Where(i => ScreenOf(i) == screen && !IsFile(i))) settings.Homes[id] = tree;
        var window = MakeWindow(new(20, 20, Math.Max(500, area.ActualWidth * .7), Math.Max(400, area.ActualHeight * .8)));
        if (root.TakeAll() is { } all) window.Splits.Add(all, below: false);
        Open(window);
        Settle();
    }

    private FloatWindow MakeWindow(Rect place)
    {
        FloatWindow window = null!;
        var splits = new Splits { Margin = new Thickness(3) };
        splits.Resized += Save;
        window = new FloatWindow(owner, area, splits, () => { window.IsPinned = !window.IsPinned; RaisePinned(); Save(); }, () => Store(window), () => { foreach (var id in IdsOf(splits).ToList()) PutHome(id); Settle(); }, Save) { Place = place };
        window.Activated += (_, _) =>
        {
            if (!_floats.Remove(window)) return;
            _floats.Add(window);
            RaisePinned();
        };
        // Alt+F4 でも、欄を元の場所に戻す。
        window.Closing += (_, e) =>
        {
            if (!_floats.Contains(window)) return;
            e.Cancel = true;
            owner.Dispatcher.BeginInvoke(() => { if (!_floats.Contains(window)) return; foreach (var id in IdsOf(splits).ToList()) PutHome(id); Settle(); });
        };
        LetDrag(window.Bar, _ => "", null, window);
        made(window);
        _floats.Add(window);
        return window;
    }

    private void Open(FloatWindow window)
    {
        ShowTitle(window);
        window.Place = window.Shown();
        window.Show();
        window.Follow();
        window.Activate();
    }

    /// <summary>ピンで固定したものを、押したウインドウより手前へ上げ直す。</summary>
    public void RaisePinned() { foreach (var window in _floats.Where(f => f.IsPinned && !f.IsStored).ToList()) window.Raise(); }

    // 動かしている途中で、押された窓が一覧の最後へ移ることがある。
    public void Follow() { foreach (var window in _floats.ToList()) window.Follow(); }

    private void Store(FloatWindow window)
    {
        window.IsStored = true;
        owner.Activate();
        window.Hide();
        Settle();
    }

    private void Bring(FloatWindow window)
    {
        if (window.IsStored)
        {
            window.IsStored = false;
            window.Show();
            window.Follow();
            Settle();
        }
        window.Activate();
    }

    /// <summary>元の場所へ戻す。ファイルのウインドウは閉じる。</summary>
    public void Back(string id) { PutHome(id); Settle(); }

    /// <summary>ウインドウとほかの画面にある欄を、全部元の場所へ戻す。</summary>
    public void BackAll()
    {
        foreach (var id in Hosts.SelectMany(IdsOf).Where(i => !IsHome(i)).ToList()) PutHome(id);
        Settle();
    }

    public void Hide(string id)
    {
        Take(id);
        LayoutOf(ScreenOf(id)).Hidden.Add(TitleOf(id));
        Settle();
    }

    /// <summary>欄を見える所に出す。</summary>
    public void Reveal(string id)
    {
        if (LayoutOf(ScreenOf(id)).Hidden.Remove(TitleOf(id)) || PaneOf(id) is null) { PutHome(id); Settle(); }
        if (PaneOf(id) is not { } pane) return;
        if (pane.Current != id) { pane.Select(id); Settle(); }
        if (FloatOf(id) is { } window) Bring(window);
        else if (_roots.First(r => r.Value.Leaves.Contains(pane)).Key is var screen && screen != ScreenOf(id)) show(screen);
    }

    /// <summary>この画面を最初の並びにする。よそにある欄は戻り、よその欄は帰る。</summary>
    public void Reset(string screen)
    {
        var all = Default(ScreenDef.All.First(s => s.Id == screen));
        foreach (var id in IdsOf(_roots[screen]).Where(i => !all.Names.Contains(i)).ToList()) PutHome(id);
        foreach (var id in all.Names.ToList()) { Take(id); settings.Homes.Remove(id); }
        LayoutOf(screen).Hidden.Clear();
        _roots[screen].Load(all, Make);
        Settle();
    }

    /// <summary>全部の画面を最初の並びにする。ファイルのウインドウは閉じる。</summary>
    public void ResetAll()
    {
        BackAll();
        foreach (var screen in ScreenDef.All) Reset(screen.Id);
    }

    private TabPane Make(SplitLayout at) => new(this, at.Tabs ?? [at.Leaf!], at.Leaf);

    /// <summary>見出しの右クリックに出す。</summary>
    public void FillMenu(ContextMenu menu, string id)
    {
        menu.Items.Clear();
        if (PaneOf(id) is not { } pane) return;
        if (CanFloat(pane)) menu.Items.Add(Ui.Id(Ui.Item("Panel_Out", () => Float(id)), "Panel_Out"));
        if (IsHome(id)) menu.Items.Add(Ui.Id(Ui.Item("Panel_Hide", () => Hide(id)), "Panel_Hide"));
        else menu.Items.Add(Ui.Id(Ui.Item(IsFile(id) ? "Panel_CloseFile" : "Panel_Back", () => Back(id)), "Panel_Back"));
    }

    // ---- 引いて動かす ----

    /// <summary>端から、欄の広さのこの割合までで、隣に置く。広い欄では Band まで。</summary>
    private const double Near = .28, Band = 110, Edge = 8;

    /// <summary>置く所。</summary>
    /// <param name="Pane">相手。null なら、画面全体の端。</param>
    /// <param name="Zone">c は重ねる、l r t b は左右上下。</param>
    private sealed record DropSpot(Splits Host, TabPane? Pane, char Zone, Rect Box);

    /// <summary>引いている間のこと。</summary>
    private sealed class Moving
    {
        public required FloatWindow Window;
        /// <summary>ウインドウの左上から、つかんだ所まで。</summary>
        public Vector Grab;
        /// <summary>一覧などから新しく出した欄。</summary>
        public string? New;
        /// <summary>左ボタンで引いている。どこにも結合しない。</summary>
        public bool IsAlone;
        /// <summary>やめた時に、元へ戻す。</summary>
        public required Action Undo;
        /// <summary>置ける所。空きを作って欄が動いても迷わないよう、引き始めの場所で決める。</summary>
        public List<(Splits Host, Rect Box, List<(TabPane Pane, Rect Box, double Head)> Panes)> Hosts = [];
        public DropSpot? Over;
    }

    private Moving? _moving;
    private DropGuide? _guide;
    /// <summary>置いた後の空き。</summary>
    private readonly Border _room = new() { CornerRadius = new CornerRadius(5), BorderThickness = new Thickness(2) };

    /// <summary>左ボタンを押し続けて、ウインドウにするまでの時間。</summary>
    private static readonly TimeSpan Hold = TimeSpan.FromSeconds(.7);

    /// <summary>
    /// 見出しや一覧の行を引いて、欄を動かせるようにする。結合するのは右ボタンだけ。
    /// 欄を左ボタンで離すのは、うっかりを避けるため、押し続けた時だけ。
    /// </summary>
    /// <param name="idOf">押した所の欄。動かせない所なら null。</param>
    /// <param name="holder">引き始めるまで、マウスを受け取るもの。</param>
    /// <param name="window">ウインドウごと動かす時の、そのウインドウ。</param>
    public void LetDrag(FrameworkElement from, Func<DependencyObject, string?> idOf, FrameworkElement? holder = null, FloatWindow? window = null)
    {
        holder ??= from;
        string? id = null;
        Point start = default;
        var by = MouseButton.Left;
        var hold = new System.Windows.Threading.DispatcherTimer { Interval = Hold };
        hold.Tick += (_, _) =>
        {
            hold.Stop();
            if (id is not null && Mouse.LeftButton == MouseButtonState.Pressed) Pull(Mouse.GetPosition(area));
        };

        from.PreviewMouseDown += (_, e) =>
        {
            if (e.ChangedButton is not (MouseButton.Left or MouseButton.Right)) return;
            hold.Stop();
            by = e.ChangedButton;
            id = window is not null && UnderButton(e.OriginalSource as DependencyObject, from) ? null : idOf((DependencyObject)e.OriginalSource);
            start = Pointer(e);
            // すばやく引くと、最初の動きでもう見出しの外にいる。中のボタンや行は、そのまま押せる。
            if (id is null) return;
            Mouse.Capture(holder, CaptureMode.SubTree);
            if (window is null && by == MouseButton.Left) hold.Start();
        };
        holder.PreviewMouseMove += (_, e) =>
        {
            if (id is null) return;
            if ((by == MouseButton.Left ? e.LeftButton : e.RightButton) != MouseButtonState.Pressed) { id = null; return; }
            var at = Pointer(e);
            if (hold.IsEnabled || (at - start).Length < 6) return;
            e.Handled = true;
            Pull(at);
        };
        holder.PreviewMouseUp += (_, e) =>
        {
            if (e.ChangedButton != by) return;
            hold.Stop();
            id = null;
            if (Mouse.Captured == holder && (by == MouseButton.Right || holder is not System.Windows.Controls.Primitives.ButtonBase)) holder.ReleaseMouseCapture();
        };

        void Pull(Point at)
        {
            var what = id!;
            id = null;
            // 見出しは切り離すと作り直されるので、動かない作業場所でマウスを受け取る。
            if (!Mouse.Capture(area)) return;
            Begin(what, window, start, by == MouseButton.Left);
            Listen(true);
            Hover(at);
        }

        static bool UnderButton(DependencyObject? at, DependencyObject top)
        {
            for (; at is not null && at != top; at = at is System.Windows.Media.Visual ? System.Windows.Media.VisualTreeHelper.GetParent(at) : null) if (at is Button) return true;
            return false;
        }
    }

    private Point Pointer(MouseEventArgs e) => e.GetPosition(area);

    private void Listen(bool on)
    {
        area.PreviewMouseMove -= OnMove;
        area.PreviewMouseUp -= OnUp;
        area.LostMouseCapture -= OnLost;
        InputManager.Current.PreProcessInput -= OnKey;
        if (!on) return;
        area.PreviewMouseMove += OnMove;
        area.PreviewMouseUp += OnUp;
        area.LostMouseCapture += OnLost;
        InputManager.Current.PreProcessInput += OnKey;
    }

    private void OnMove(object sender, MouseEventArgs e) { Hover(Pointer(e), Keyboard.Modifiers == ModifierKeys.Control); e.Handled = true; }
    private void OnUp(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true; // 右ボタンを放した時のメニューも出さない
        if (e.ChangedButton != (_moving is { IsAlone: true } ? MouseButton.Left : MouseButton.Right)) return;
        Hover(Pointer(e), Keyboard.Modifiers == ModifierKeys.Control);
        Drop();
    }

    private void OnLost(object sender, MouseEventArgs e) { if (Mouse.Captured != area) Cancel(); }

    private void OnKey(object sender, PreProcessInputEventArgs e)
    {
        if (_moving is null || e.StagingItem.Input is not KeyEventArgs { Key: Key.Escape, IsDown: true }) return;
        e.Cancel();
        Cancel();
    }

    /// <summary>引き始める。欄なら、その場で切り離してウインドウにする。</summary>
    /// <param name="at">作業場所の左上から数えた、つかんだ所。</param>
    /// <param name="isAlone">置く所を探さず、ウインドウのまま動かす。</param>
    public void Begin(string id, FloatWindow? window, Point at, bool isAlone = false)
    {
        Cancel();
        // ウインドウにしたものは、ウインドウどうしでだけ結合する。画面の欄は、画面の中だけ。
        var isFloating = window is not null || FloatOf(id) is not null;
        if (window is not null)
        {
            var place = window.Place = window.Shown();
            _moving = new() { Window = window, Grab = at - place.TopLeft, Undo = () => { window.Place = place; window.Land(); } };
        }
        else
        {
            var pane = PaneOf(id);
            var host = pane is null ? null : HostOf(pane);
            var (before, home, isHidden) = (host?.Save(Write), settings.Homes.GetValueOrDefault(id), settings.Panels.GetValueOrDefault(ScreenOf(id))?.Hidden.Contains(TitleOf(id)) == true);
            var box = pane is { IsVisible: true } ? BoundsOf(pane) : new(at.X - 60, at.Y - 14, 0, 0);
            var size = SizeFor(id, pane);
            Take(id);
            window = MakeWindow(new(new Point(box.X + Math.Min(0, at.X - box.X), box.Y), size));
            window.Splits.Add(new TabPane(this, [id]), below: false);
            _moving = new()
            {
                Window = window, New = pane is null ? id : null,
                // 広い欄の右の方をつかんでも、縮んだウインドウの見出しがカーソルの下に来るようにする。
                Grab = new(Math.Clamp(at.X - box.X, 0, size.Width - 110), Math.Clamp(at.Y - box.Y, 4, 24)),
                Undo = () =>
                {
                    if (host is null) { PutHome(id); if (isHidden) Hide(id); return; }
                    Take(id);
                    foreach (var one in PanesOf(host)) one.Empty();
                    host.Load(before, Make);
                    if (home is null) settings.Homes.Remove(id); else settings.Homes[id] = home;
                },
            };
        }
        _moving.IsAlone = isAlone;
        var moved = _moving.Window;
        moved.IsMoving = true;
        ShowTitles();
        if (!moved.IsVisible) { moved.ShowActivated = false; moved.Show(); moved.Follow(); }
        moved.Raise();
        owner.UpdateLayout();
        if (isFloating) foreach (var other in _floats.Where(f => f != moved && !f.IsStored).OrderBy(f => f.IsPinned).Reverse())
            _moving.Hosts.Add((other.Splits, new Rect(area.PointFromScreen(other.PointToScreen(new Point())), other.RenderSize), Read(other.Splits)));
        else if (_roots.Values.FirstOrDefault(r => r.IsVisible) is { } root) _moving.Hosts.Add((root, BoundsOf(root), Read(root)));

        List<(TabPane, Rect, double)> Read(Splits splits) => [.. PanesOf(splits).Where(p => p.IsVisible).Select(p => (p, BoundsOf(p), p.HeadHeight))];
    }

    private Rect BoundsOf(FrameworkElement view) => new(area.PointFromScreen(view.PointToScreen(new Point())), area.PointFromScreen(view.PointToScreen(new Point(view.ActualWidth, view.ActualHeight))));

    /// <summary>ウインドウを連れて動かし、置ける所なら、置いた後の並びを見せる。</summary>
    /// <param name="isFree">どこにも置かない。</param>
    public void Hover(Point at, bool isFree = false)
    {
        if (_moving is not { } m) return;
        m.Window.Place = new(at - m.Grab, m.Window.Place.Size);
        // 手前に固定したウインドウは、動かしたいだけのことが多い。
        var over = isFree || m.IsAlone || m.Window.IsPinned ? null : SpotAt(m, at);
        if (over == m.Over) return;
        ClearPreview(m);
        m.Over = over;
        if (over is null) return;
        if (over.Zone == 'c')
        {
            _guide = new DropGuide(owner, area, over.Box);
            m.Window.Raise();
            return;
        }
        (_room.BorderBrush, _room.Background) = (AppColors.Brush("Accent"), new System.Windows.Media.SolidColorBrush(AppColors.Of("Accent")) { Opacity = .3 });
        AddAt(over, _room, m);
    }

    private static void AddAt(DropSpot to, UIElement node, Moving m)
    {
        var (below, isFirst) = (to.Zone is 't' or 'b', to.Zone is 'l' or 't');
        // 引いてきた大きさのまま入れる。相手の半分より広くはしない。
        var share = Math.Clamp(below ? m.Window.Place.Height / to.Box.Height : m.Window.Place.Width / to.Box.Width, .1, .5);
        to.Host.Add(node, below, to.Pane, isFirst, isFirst ? share : 1 - share);
    }

    private void ClearPreview(Moving m)
    {
        if (_room.Parent is not null) m.Over!.Host.Remove(_room);
        _guide?.Close();
        _guide = null;
    }

    private DropSpot? SpotAt(Moving m, Point at)
    {
        foreach (var (host, box, panes) in m.Hosts)
        {
            if (!box.Contains(at)) continue;
            var isRoot = _roots.ContainsValue(host);
            if (isRoot && (panes.Count == 0 || panes.Count > 1 && !Rect.Inflate(box, -Edge, -Edge).Contains(at)))
                return Side(at, box, panes.Count == 0 ? double.PositiveInfinity : Edge) is { } side ? new(host, null, side, box) : null;
            foreach (var (pane, place, head) in panes)
                if (place.Contains(at)) return at.Y < place.Y + head ? new(host, pane, 'c', place)
                    : new(host, pane, Side(at, new(place.X, place.Y + head, place.Width, Math.Max(1, place.Height - head)), Band) ?? 'c', place);
            // ウインドウの見出しが、欄の見出しを兼ねている。
            return !isRoot && panes is [var (only, inside, _)] && at.Y < inside.Y ? new(host, only, 'c', inside) : null;
        }
        return null;
    }

    /// <summary>一番近い端。どの端からも遠ければ null。</summary>
    private static char? Side(Point at, Rect box, double most)
    {
        var (wide, tall) = (Math.Min(most, box.Width * Near), Math.Min(most, box.Height * Near));
        var near = new[] { ('l', (at.X - box.X) / wide), ('r', (box.Right - at.X) / wide), ('t', (at.Y - box.Y) / tall), ('b', (box.Bottom - at.Y) / tall) }.MinBy(z => z.Item2);
        return near.Item2 <= 1 ? near.Item1 : null;
    }

    private Moving? End()
    {
        if (_moving is not { } m) return null;
        Listen(false);
        ClearPreview(m);
        m.Window.IsMoving = false;
        _moving = null;
        if (Mouse.Captured == area) area.ReleaseMouseCapture();
        return m;
    }

    /// <summary>やめて、引く前に戻す。</summary>
    public void Cancel()
    {
        if (End() is not { } m) return;
        m.Undo();
        Settle();
    }

    /// <summary>見せていた所に置く。Ctrlを押している時や、作業場所の外なら、ウインドウのままにする。</summary>
    public void Drop()
    {
        if (End() is not { } m) return;
        if (m.Over is { Zone: not 'c' } side)
        {
            var ids = IdsOf(m.Window.Splits).ToList();
            var node = m.Window.Splits.TakeAll()!;
            CloseWindow(m.Window);
            AddAt(side, node, m);
            Placed(ids, ids[0]);
        }
        else if (m.Over is { Pane: { } pane }) Place("", m.Window, pane, 'c');
        else
        {
            m.Window.Land();
            foreach (var id in IdsOf(m.Window.Splits)) settings.Panels.GetValueOrDefault(ScreenOf(id))?.Hidden.Remove(TitleOf(id));
            m.Window.Activate();
            RaisePinned();
            Settle();
        }
        if (m.New is { } made) dropped(made);
    }

    /// <summary>相手に重ねるか、左右上下に並べる。</summary>
    /// <param name="window">null でなければ、id の代わりにウインドウの中身を全部。</param>
    public void Place(string id, FloatWindow? window, TabPane target, char zone)
    {
        var ids = window is null ? [id] : IdsOf(window.Splits).ToList();
        if (zone == 'c')
        {
            if (window is null && target.Ids.Contains(id)) { target.Select(id); Settle(); return; }
            foreach (var one in ids) { Take(one); target.Add(one); }
            HostOf(target).Measure();
        }
        else
        {
            UIElement? node;
            if (window is null) { Take(id); node = new TabPane(this, [id]); }
            else { node = window.Splits.TakeAll(); CloseWindow(window); }
            if (node is not null) HostOf(target).Add(node, zone is 't' or 'b', target, zone is 'l' or 't');
        }
        Placed(ids, target.Current);
    }

    private void Placed(List<string> ids, string shown)
    {
        foreach (var one in ids) settings.Panels.GetValueOrDefault(ScreenOf(one))?.Hidden.Remove(TitleOf(one));
        Settle();
        (FloatOf(shown) ?? owner).Activate();
    }

    // ---- 見出しと控え ----

    private void ShowTitle(FloatWindow window)
    {
        var screens = IdsOf(window.Splits).Select(id => IsFile(id) ? "" : ScreenOf(id)).Distinct().ToList();
        // 全部が同じ画面の欄なら、画面の名前は最後に1度だけ書く。
        window.ShowTitle(screens is [{ Length: > 0 } screen] ? $"{string.Join(" / ", IdsOf(window.Splits).Select(id => Loc.Current[TitleOf(id)]))} - {Loc.Current["Screen_" + screen]}"
            : string.Join(" / ", window.Panes.SelectMany(p => p.Ids.Select(id => NameOf(id, p)))));
    }

    public void ShowTitles()
    {
        foreach (var pane in Hosts.SelectMany(PanesOf).ToList()) pane.ShowHead();
        foreach (var window in _floats) ShowTitle(window);
        stored.Children.Clear();
        foreach (var window in _floats.Where(f => f.IsStored).OrderBy(f => f.Title))
        {
            var bring = Ui.Id(new Button { Content = "⧉ " + window.Title, MaxWidth = 320, Margin = new Thickness(0, 0, 6, 0), Padding = new Thickness(8, 1, 8, 1) }, "Stored_" + window.Panes.First().Current);
            bring.SetBinding(FrameworkElement.ToolTipProperty, Loc.Bind("Float_Bring"));
            bring.Click += (_, _) => Bring(window);
            stored.Children.Add(bring);
        }
        stored.Visibility = stored.Children.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>ファイルのウインドウの名前に、保存していない印を付け直す。</summary>
    public void ShowFileTitles() { if (Hosts.SelectMany(IdsOf).Any(IsFile)) ShowTitles(); }

    /// <summary>置き場所が変わった後に、見出しを直して控える。</summary>
    public void Settle()
    {
        ShowTitles();
        Save();
        changed();
    }

    /// <summary>控えて、設定に書く。</summary>
    public event Action? Saved;
    private void Save() { Keep(); Saved?.Invoke(); }

    public void Keep()
    {
        // 引いている間は、仮の並びなので控えない。
        if (!_isReady || _moving is not null) return;
        foreach (var (screen, root) in _roots) LayoutOf(screen).Tree = root.Save(Write) ?? new(null);
        settings.Floats = _floats.ConvertAll(f => f.Keep(f.Splits.Save(Write)!));
    }

    private static SplitLayout Write(FrameworkElement leaf) => ((TabPane)leaf).Layout;

    /// <summary>全部を外す。閉じる時と、プリセットを呼び出す前に使う。</summary>
    public void Clear()
    {
        Cancel();
        _isReady = false;
        foreach (var pane in Hosts.SelectMany(PanesOf)) pane.Empty();
        foreach (var root in _roots.Values) root.TakeAll();
        foreach (var window in _floats.ToList()) CloseWindow(window);
        foreach (var (id, view) in _views.Where(v => IsFile(v.Key)).ToList()) { _views.Remove(id); (view as CodeView)?.Close(); }
    }

    /// <summary>控えた並びに戻す。</summary>
    public void Restore()
    {
        settings.Floats ??= OldPlaces.Adopt(settings, area);
        OldPlaces.Renew(settings);
        HashSet<string> placed = [];
        bool Takes(string id) => id.IndexOf('/') > 0 && _roots.ContainsKey(ScreenOf(id)) && (IsFile(id) || ScreenDef.All.Any(s => s.Id == ScreenOf(id) && s.Columns.Any(c => c.Panels.Any(p => p.Title == TitleOf(id)))))
            && !LayoutOf(ScreenOf(id)).Hidden.Contains(TitleOf(id)) && canShow(id) && placed.Add(id);
        TabPane? Read(SplitLayout at)
        {
            var ids = at.Names.Where(Takes).ToList();
            return ids.Count == 0 ? null : new TabPane(this, ids, at.Leaf);
        }
        foreach (var place in settings.Floats)
        {
            var window = MakeWindow(new(place.X, place.Y, Math.Max(1, place.Width), Math.Max(1, place.Height)));
            window.Splits.Load(place.Layout, Read);
            if (!window.Splits.Leaves.Any()) { CloseWindow(window); continue; }
            (window.IsPinned, window.IsStored) = (place.IsPinned, place.IsStored);
            if (place.IsOutside) window.PutOutside(new(place.X, place.Y));
        }
        foreach (var screen in ScreenDef.All) _roots[screen.Id].Load(LayoutOf(screen.Id).Tree ?? Default(screen, LayoutOf(screen.Id)), Read);
        // 控えになかった欄。版が上がって増えたものなど。
        foreach (var screen in ScreenDef.All)
        {
            foreach (var id in Default(screen).Names.Where(Takes).ToList()) PutHome(id);
            var layout = LayoutOf(screen.Id);
            layout.Widths.Clear();
            layout.Heights.Clear();
            layout.Windows.Clear();
        }
        _isReady = true;
        ShowTitles();
        foreach (var window in _floats.Where(f => !f.IsStored).ToList()) { window.ShowActivated = false; window.Show(); window.Follow(); }
        RaisePinned();
        Keep();
        changed();
    }
}
