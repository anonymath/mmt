using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace Workbench.App.Views;

/// <summary>記録の時間軸。押すか引きずると、その時へ移る。上に命中などの目印と変数のグラフ、下に選んだキャラのステートの帯を出す。区間の帯を引くと、書き出す区間を選ぶ。拡大している間は、一番下に、全体のどこを見ているかを出す。</summary>
public sealed class TimelineView : FrameworkElement
{
    private const double GraphHeight = 40, BandHeight = 17, RangeHeight = 16, RangeTop = GraphHeight + BandHeight + 2, ViewTop = RangeTop + RangeHeight + 2, ViewHeight = 4, Total = ViewTop + ViewHeight;
    /// <summary>一番拡大した時に見えるフレームの数。</summary>
    private const int Least = 30;
    private static readonly Typeface Font = new("Consolas");
    private ReplayPlayer? _player;
    private int _playerId;

    /// <summary>見えている始まりと長さ (フレーム)。</summary>
    private double _start, _length = 1;
    private int _frame;

    /// <summary>マウスかキーボードで触っているもの。拡大と縮小のキーが効く相手。</summary>
    public static TimelineView? Near { get; set; }

    // 目印は再生中に変わらないので、位置の線とは別に描いておく。
    private DrawingGroup? _marks;
    private (double Width, double Start, double Length, int PlayerId, bool Analyzed, object? Series, WatchedValue? Watched) _drawn;

    public TimelineView()
    {
        (Height, Focusable, Cursor, ClipToBounds) = (Total, true, Cursors.Hand, true);
        FocusVisualStyle = (Style)Application.Current.Resources["Focus"];
    }

    public void Show(ReplayPlayer? player, int playerId)
    {
        if (_player != player) (_marks, _start, _length, _frame) = (null, 0, player?.Count ?? 1, -1);
        (_player, _playerId) = (player, playerId);
        // 今の位置が動いて見えなくなったら、追いかける。動いていなければ、利用者がずらした所のままにする。
        if (player is not null && player.Frame != _frame && (_frame = player.Frame) is var now && (now < _start || now >= _start + _length)) View(now - (now < _start ? .1 : player.IsPlaying ? .1 : .9) * _length, _length);
        InvalidateVisual();
    }

    private Brush Color(string name) => (Brush)FindResource(name);
    private double X(double frame) => (frame - _start) * ActualWidth / _length;

    private void View(double start, double length)
    {
        var count = Math.Max(1, _player!.Count);
        _length = Math.Clamp(length, Math.Min(Least, count), count);
        _start = Math.Clamp(start, 0, count - _length);
        InvalidateVisual();
    }

    /// <summary>拡大 (正) か縮小 (負)。at の所を動かさない。省くと、今の位置を動かさない。</summary>
    public void Zoom(double steps, double? at = null)
    {
        if (_player is null || ActualWidth < 10) return;
        var x = at ?? (X(_player.Frame + .5) is >= 0 and var now && now <= ActualWidth ? now : ActualWidth / 2);
        var (share, frame) = (x / ActualWidth, _start + x / ActualWidth * _length);
        var length = Math.Clamp(_length * Math.Pow(1.5, -steps), Math.Min(Least, _player.Count), _player.Count);
        View(frame - share * length, length);
    }

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        if (_player is null) return;
        var steps = e.Delta / 120.0;
        if (Keyboard.Modifiers == ModifierKeys.Shift) View(_start - steps * _length * .1, _length);
        else Zoom(steps, e.GetPosition(this).X);
        e.Handled = true;
    }

    protected override void OnRender(DrawingContext drawing)
    {
        drawing.DrawRectangle(Color("Back"), null, new Rect(RenderSize));
        if (_player is null || ActualWidth < 10) return;
        var wanted = (ActualWidth, _start, _length, _playerId, _player.IsAnalyzed, (object?)_player.Series, _player.Watched);
        if (_marks is null || _drawn != wanted)
        {
            _marks = new DrawingGroup();
            using (var d = _marks.Open()) DrawMarks(d, _player);
            _drawn = wanted;
        }
        drawing.DrawDrawing(_marks);
        DrawRange(drawing, _player);
        if (_length < _player.Count)
        {
            drawing.DrawRectangle(Color("PanelHead"), null, new Rect(0, ViewTop, ActualWidth, ViewHeight));
            drawing.DrawRectangle(Color("SubFore"), null, new Rect(_start / _player.Count * ActualWidth, ViewTop, Math.Max(6, _length / _player.Count * ActualWidth), ViewHeight));
        }
        var x = X(_player.Frame + .5);
        drawing.DrawRectangle(Color("Back"), null, new Rect(x - 2, 0, 4, ViewTop - 2));
        drawing.DrawRectangle(Color("Fore"), null, new Rect(x - 1, 0, 2, ViewTop - 2));
    }

    private void DrawRange(DrawingContext d, ReplayPlayer player)
    {
        d.DrawRectangle(Color("PanelHead"), null, new Rect(0, RangeTop, ActualWidth, RangeHeight));
        if (player.Range is not { } range)
        {
            var hint = Text(Loc.Current["Replay_RangeHint"], Color("PanelText"));
            d.DrawText(hint, new Point(Math.Max(4, (ActualWidth - hint.Width) / 2), RangeTop + 1));
            return;
        }
        var (from, to) = (X(range.From), Math.Max(X(range.To + 1), X(range.From) + 2));
        d.PushOpacity(.2);
        d.DrawRectangle(Color("Accent"), null, new Rect(from, 0, to - from, RangeTop));
        d.Pop();
        d.DrawRectangle(Color("Accent"), null, new Rect(from, RangeTop, to - from, RangeHeight));
        // 引いて直せる端。
        foreach (var x in new[] { from, to - 4 }) d.DrawRectangle(Color("Fore"), null, new Rect(x, RangeTop, 4, RangeHeight));
    }

    private void DrawMarks(DrawingContext d, ReplayPlayer player)
    {
        // 見えない大きさの点を打って、幅を固定する。
        d.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, ActualWidth, Total));
        foreach (var f in player.Rounds) d.DrawRectangle(Color("SubFore"), null, new Rect(X(f), 0, 1, GraphHeight));
        if (player.Series is not null) DrawGraph(d, player);
        Ticks(player.Helpers, "Green", GraphHeight - 8, 8);
        Ticks(player.Hits, "Red", 0, 12);
        Ticks(player.Problems, "Run", 0, GraphHeight);

        var states = player.StatesOf(_playerId);
        for (var i = 0; i < states.Count; i++)
        {
            if (states[i].State is not { } state) continue;
            var (from, to) = (X(states[i].Start), X(i + 1 < states.Count ? states[i + 1].Start : player.Count));
            if (to < 0 || from > ActualWidth) continue;
            // 途中から見えている時も、番号を読めるようにする。
            from = Math.Max(0, from);
            d.DrawRectangle(StateColor(state), null, new Rect(from, GraphHeight, Math.Max(1, to - from - .5), BandHeight));
            var text = Text($"{state}", Brushes.White);
            if (text.Width + 6 < to - from) d.DrawText(text, new Point(from + 3, GraphHeight + 2));
        }

        void Ticks(List<int> frames, string color, double top, double height)
        {
            // 長い記録で同じ場所に何本も重ねない。
            var last = -10.0;
            foreach (var f in frames)
            {
                var x = X(f);
                if (x - last < 1 || x < -2 || x > ActualWidth) continue;
                d.DrawRectangle(Color(color), null, new Rect(x, top, 2, height));
                last = x;
            }
        }
    }

    private void DrawGraph(DrawingContext d, ReplayPlayer player)
    {
        var series = player.Series!;
        var numbers = series.Where(v => v is { Text: null }).Select(v => v!.Value.Number).Where(double.IsFinite).ToList();
        if (numbers.Count == 0) return;
        var (min, max) = (numbers.Min(), numbers.Max());
        double Y(double value) => max == min ? GraphHeight / 2 : GraphHeight - 3 - (value - min) / (max - min) * (GraphHeight - 6);
        var line = new StreamGeometry();
        using (var g = line.Open())
        {
            var (isOpen, column, low, high) = (false, -1, 0.0, 0.0);
            for (var i = 0; i < series.Length; i++)
            {
                if (series[i] is not { Text: null } v || !double.IsFinite(v.Number)) { isOpen = false; continue; }
                var (x, y) = (X(i), Y(v.Number));
                if (x < -ActualWidth || x > ActualWidth * 2) { isOpen = false; continue; }
                if (!isOpen) { g.BeginFigure(new Point(x, y), false, false); (isOpen, column, low, high) = (true, (int)x, y, y); continue; }
                // 1ピクセルに何フレームも入る時は、上下の端が変わる分だけを描く。
                if ((int)x == column && y >= low && y <= high) continue;
                (low, high) = (int)x == column ? (Math.Min(low, y), Math.Max(high, y)) : (y, y);
                column = (int)x;
                g.LineTo(new Point(x, y), true, false);
            }
        }
        line.Freeze();
        d.DrawGeometry(null, new Pen(Color("Accent"), 1.5), line);
        static string Short(double n) => n.ToString("0.###", CultureInfo.InvariantCulture);
        d.DrawText(Text($"{player.Watched!.Name}  {Short(min)} - {Short(max)}", Color("Accent")), new Point(4, 12));
    }

    private FormattedText Text(string text, Brush color) => new(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Font, 11, color, VisualTreeHelper.GetDpi(this).PixelsPerDip);

    /// <summary>番号ごとに決まった色。隣どうしの番号も見分けられるよう、色相を大きくずらす。</summary>
    private static SolidColorBrush StateColor(int state)
    {
        if (state == 0) return new(System.Windows.Media.Color.FromRgb(0x45, 0x4b, 0x55));
        var hue = ((state * 137L % 360) + 360) % 360 / 60.0;
        var x = 1 - Math.Abs(hue % 2 - 1);
        var (r, g, b) = (int)hue switch { 0 => (1.0, x, 0.0), 1 => (x, 1.0, 0.0), 2 => (0.0, 1.0, x), 3 => (0.0, x, 1.0), 4 => (x, 0.0, 1.0), _ => (1.0, 0.0, x) };
        static byte Dim(double c) => (byte)(0x38 + c * 0x58);
        return new(System.Windows.Media.Color.FromRgb(Dim(r), Dim(g), Dim(b)));
    }

    private int FrameAt(double x) => (int)Math.Clamp(_start + x / Math.Max(1, ActualWidth) * _length, 0, _player!.Count - 1);
    private void SeekTo(MouseEventArgs e) => _player?.Seek(FrameAt(e.GetPosition(this).X));

    /// <summary>区間を選んでいる間の、動かない方の端と、押した所。</summary>
    private (int Frame, double X, bool IsEdge)? _range;

    /// <summary>区間を引き始める。今の区間の端を押したら、その端だけを動かす。</summary>
    public void BeginRange(double x)
    {
        if (_player is null) return;
        _range = _player.Range is not { } r ? (FrameAt(x), x, false)
            : Math.Abs(x - X(r.To + 1)) < 7 ? (r.From, x, true)
            : Math.Abs(x - X(r.From)) < 7 ? (r.To, x, true)
            : (FrameAt(x), x, false);
    }

    public void MoveRange(double x)
    {
        if (_player is null || _range is not { } range || Math.Abs(x - range.X) < 3) return;
        // 一度動いたら、押した所へ戻っても区間のままにする。
        _range = range with { X = double.NegativeInfinity };
        _player.SelectRange(range.Frame, FrameAt(x));
        _player.Seek(FrameAt(x));
    }

    /// <summary>引かずに放したら、区間を解く。</summary>
    public void EndRange()
    {
        if (_range is { IsEdge: false, X: not double.NegativeInfinity }) _player?.ClearRange();
        _range = null;
    }

    /// <summary>右ボタンで引いて左右に動かしている間の、押した所と、その時の始まり。</summary>
    private (double X, double Start)? _pan;

    protected override void OnMouseRightButtonDown(MouseButtonEventArgs e)
    {
        if (_player is null || IsMouseCaptured) return;
        CaptureMouse();
        BeginPan(e.GetPosition(this).X);
    }

    public void BeginPan(double x) => _pan = (x, _start);
    /// <summary>つかんだ所が、カーソルに付いてくる。</summary>
    public void MovePan(double x) { if (_pan is { } pan && _player is not null) View(pan.Start - (x - pan.X) / Math.Max(1, ActualWidth) * _length, _length); }

    protected override void OnMouseRightButtonUp(MouseButtonEventArgs e) { if (_pan is not null) ReleaseMouseCapture(); }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        if (_pan is not null) return;
        Focus();
        CaptureMouse();
        if (e.GetPosition(this) is { Y: >= RangeTop } at) BeginRange(at.X);
        else SeekTo(e);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        Cursor = _pan is not null ? Cursors.ScrollWE : _range is not null || !IsMouseCaptured && e.GetPosition(this).Y >= RangeTop ? Cursors.SizeWE : Cursors.Hand;
        if (!IsMouseCaptured) return;
        if (_pan is not null) MovePan(e.GetPosition(this).X); else if (_range is not null) MoveRange(e.GetPosition(this).X); else SeekTo(e);
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e) { if (_pan is not null) return; EndRange(); ReleaseMouseCapture(); }
    protected override void OnLostMouseCapture(MouseEventArgs e) => (_range, _pan) = (null, null);

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (_player is null) return;
        var many = Keyboard.Modifiers == ModifierKeys.Shift ? 10 : 1;
        switch (e.Key)
        {
            case Key.Left: _player.Step(-many); break;
            case Key.Right: _player.Step(many); break;
            case Key.Home: _player.Seek(0); View(0, _length); break;
            case Key.End: _player.Seek(_player.Count - 1); View(_player.Count, _length); break;
            // 区間の始まりと終わり。マウスを使わなくても選べるようにする。
            case Key.I: _player.SelectRange(_player.Frame, Math.Max(_player.Frame, _player.Range?.To ?? _player.Count - 1)); break;
            case Key.O: _player.SelectRange(Math.Min(_player.Frame, _player.Range?.From ?? 0), _player.Frame); break;
            case Key.Delete: _player.ClearRange(); break;
            case Key.Space: if (_player.IsPlaying) _player.Pause(); else _player.Play(); break;
            default: return;
        }
        e.Handled = true;
    }
}
