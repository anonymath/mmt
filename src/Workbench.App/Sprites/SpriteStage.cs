using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Workbench.Formats;

namespace Workbench.App.Sprites;

/// <param name="X">軸から見た、絵の軸の場所。</param>
public sealed record StageLayer(BitmapSource Picture, double X, double Y, int AxisX, int AxisY, bool FlipX = false, bool FlipY = false, double Opacity = 1);

/// <summary>AngleDraw で変えた見え方。ファイルには書かない。</summary>
public sealed class AngleLook
{
    public int Angle { get; private set; }
    /// <summary>百分率。</summary>
    public int ScaleX { get; private set; } = 100;
    public int ScaleY { get; private set; } = 100;
    public bool IsOn => (Angle, ScaleX, ScaleY) != (0, 100, 100);
    public event Action? Changed;

    public void Set(int angle, int scaleX, int scaleY)
    {
        if ((angle, scaleX, scaleY) == (Angle, ScaleX, ScaleY)) return;
        (Angle, ScaleX, ScaleY) = (angle, scaleX, scaleY);
        Changed?.Invoke();
    }

    public void Reset() => Set(0, 100, 100);
}

/// <summary>判定の枠の塗り方。</summary>
public enum BoxFill { Light, Solid, None }

public enum DrawStep { First, Next, Last, Cancelled }

/// <summary>置いた画像の並べ方。Center は絵の後ろの真ん中、Axis は左上を軸に合わせる。</summary>
public enum BackWay { Center, Axis, Tile }
public enum AxisLine { Solid, Dash, Floor, Mark }

/// <summary>スプライトとアニメの画面で共通の、見え方の設定。</summary>
public sealed class StageLook
{
    public Color Back { get; set; } = Color.FromRgb(0x1b, 0x5a, 0x34);
    public BitmapSource? Picture { get; set; }
    public BackWay Way { get; set; }
    public bool IsHalf { get; set; }
    /// <summary>絵の手前に出す。真っ黒な所は透ける。</summary>
    public bool IsFront { get; set; }
    public Vector PictureShift { get; set; }
    public AxisLine Line { get; set; }
    /// <summary>0番の色を、透かさずに見せる。</summary>
    public bool ShowsClear { get; set; }
    /// <summary>コマの加算や減算を、見た目に出す。</summary>
    public bool ShowsBlend { get; set; } = true;
    public bool ShowAxis { get; set; } = true;
    /// <summary>1点ごとの線。</summary>
    public bool ShowGrid { get; set; }
    /// <summary>線の濃さ。百分率。</summary>
    public int GridPercent { get; set; } = 20;
    /// <summary>これより小さいと、線で絵が埋まる。</summary>
    public const double GridZoom = 3;
    public double Zoom { get; set; } = 2;
    public Vector Shift { get; set; }
    /// <summary>軸から上にこの高さが収まる拡大率にする。利用者が拡大率か位置を変えたら null に戻す。</summary>
    public double? FitHeight { get; set; }
    public double FitLimit { get; set; } = 2;
    public event Action? Changed;
    public void Notify() => Changed?.Invoke();
}

/// <summary>絵と判定を並べて見せる作業欄。中心は軸。値は持たず、動かした量だけを知らせる。</summary>
public sealed class SpriteStage : FrameworkElement
{
    private static readonly double[] Zooms = [.25, .5, 1, 2, 3, 4, 6, 8, 12, 16, 24];
    private static readonly Pen AxisPen = Frozen(new Pen(new SolidColorBrush(Color.FromRgb(0xe8, 0xd8, 0x4a)), 1));
    private static readonly Pen DashPen = Frozen(new Pen(AxisPen.Brush, 1) { DashStyle = new DashStyle([4, 4], 0) });
    private static readonly Color[] BoxColors = [Color.FromRgb(0xff, 0x6b, 0x6b), Color.FromRgb(0x6b, 0xa8, 0xff)];
    private const double HandleSize = 8;

    private enum Drag { None, Pan, Picture, Box, Corner, Pick, Draw, NewBox, Back }

    private readonly StageLook _look;
    private Drag _drag;
    private Point _from;
    private Vector _shiftFrom, _shiftBack;
    private AirBox? _boxFrom, _boxNow;
    private int _corner;
    private (int X, int Y) _moved;
    private (double Height, double Room) _fitted;

    public SpriteStage(StageLook look)
    {
        (_look, Focusable, ClipToBounds, FocusVisualStyle) = (look, true, true, null);
        RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.NearestNeighbor);
        look.Changed += InvalidateVisual;
        // スペースキーが、さっき押した道具や印ではなく、軸の移動に効くようにする。
        MouseEnter += (_, _) => { if (Drawn is not null && Keyboard.FocusedElement is not System.Windows.Controls.Primitives.TextBoxBase) Focus(); };
    }

    /// <summary>奥から順。</summary>
    public IReadOnlyList<StageLayer> Layers { get; set; } = [];
    /// <summary>マウスでつかむ絵。決めなければ一番手前。</summary>
    public StageLayer? Main { get; set; }
    public IReadOnlyList<(BoxKind Kind, int Index, AirBox Box)> Boxes { get; set; } = [];
    public (BoxKind Kind, int Index)? SelectedBox { get; set; }
    /// <summary>SelectedBox と一緒に動く枠。</summary>
    public Func<(BoxKind, int), bool> MovesToo { get; set; } = _ => false;
    public BoxFill Fill { get; set; }
    public bool CanMovePicture { get; set; }
    /// <summary>最後にマウスがあった所。軸から数える。</summary>
    public Point Spot { get; private set; }
    /// <summary>ルーペで見ている範囲。軸から数える。点線で囲む。</summary>
    public Rect? Marked { get; set; }
    /// <summary>描き直したか、マウスが動いた。</summary>
    public event Action? Seen;

    /// <summary>絵を引っぱった量。最後だけ true。</summary>
    public event Action<int, int, bool>? PictureMoved;
    /// <summary>押した枠と、Ctrl を押していたか。</summary>
    public event Action<(BoxKind, int)?, bool>? BoxPicked;
    /// <summary>角を引いて、選んだ枠の形を変えた。</summary>
    public event Action<AirBox>? BoxChanged;
    /// <summary>枠を引いて動かした量。</summary>
    public event Action<int, int>? BoxMoved;
    /// <summary>新しい枠を描いた。これがある時は、引くと枠になる。</summary>
    public Action<AirBox>? BoxDrawn { get; set; }
    public event Action? CopyPressed;
    public event Action? PastePressed;
    /// <summary>絵の点を押した、または押したまま通った。絵の左上から数えた場所と、押した最初か。これがある時は、絵は動かない。</summary>
    public Action<int, int, bool>? PointPicked { get; set; }
    /// <summary>描く道具で押した所と、押したまま通った所。絵の外の点も知らせる。これがある時は、絵は動かない。</summary>
    public Action<int, int, DrawStep>? Drawn { get; set; }
    /// <summary>描く道具を使っている時に、動かさずに右クリックした絵の点。</summary>
    public event Action<int, int>? RightPicked;
    /// <summary>枠の上で、動かさずに右ボタンを離した。</summary>
    public event Action<(BoxKind, int)>? BoxMenu;
    /// <summary>方向キー。</summary>
    public event Action<int, int>? Nudged;
    public event Action? DeletePressed;

    private Point Origin => new(Math.Round(ActualWidth / 2 + _look.Shift.X), Math.Round(ActualHeight * .78 + _look.Shift.Y));

    protected override Size MeasureOverride(Size available) => new(0, 0);

    protected override void OnRender(DrawingContext dc)
    {
        Fit();
        Paint(dc);
        if (Marked is { } m) dc.DrawRectangle(null, new Pen(Brushes.White, 1) { DashStyle = DashStyles.Dash }, new Rect(Origin + (Vector)m.TopLeft * _look.Zoom, Origin + (Vector)m.BottomRight * _look.Zoom));
        Seen?.Invoke();
    }

    private void Paint(DrawingContext dc)
    {
        dc.DrawRectangle(Frozen(new SolidColorBrush(_look.Back)), null, new Rect(RenderSize));
        DrawScene(dc, _look.Zoom, Origin, RenderSize);
    }

    /// <summary>同じものを、ルーペの欄に描く。</summary>
    /// <param name="middle">真ん中に出す所。軸から数える。</param>
    public void PaintLoupe(DrawingContext dc, Size room, double zoom, Point middle)
    {
        dc.DrawRectangle(Frozen(new SolidColorBrush(_look.Back)), null, new Rect(room));
        DrawScene(dc, zoom, new Point(room.Width / 2, room.Height / 2) - (Vector)middle * zoom, room);
    }

    /// <summary>今の見え方を画像にする。ルーペの範囲の線は入れない。</summary>
    public BitmapSource Snapshot()
    {
        var (w, h) = (Math.Max(1, (int)ActualWidth), Math.Max(1, (int)ActualHeight));
        var visual = new DrawingVisual { Clip = new RectangleGeometry(new Rect(0, 0, w, h)) };
        // 一番外の DrawingVisual に付けた設定は効かず、絵がぼやける。
        var scene = new DrawingGroup();
        RenderOptions.SetBitmapScalingMode(scene, BitmapScalingMode.NearestNeighbor);
        using (var dc = scene.Open()) Paint(dc);
        using (var dc = visual.RenderOpen()) dc.DrawDrawing(scene);
        var made = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
        made.Render(visual);
        return made;
    }

    private (BitmapSource From, BitmapSource Made)? _front;

    /// <summary>真っ黒な所を透かした画像。</summary>
    private BitmapSource Front(BitmapSource picture)
    {
        if (_front is { } known && ReferenceEquals(known.From, picture)) return known.Made;
        var (w, h) = (picture.PixelWidth, picture.PixelHeight);
        var bgra = new byte[w * h * 4];
        new FormatConvertedBitmap(picture, PixelFormats.Bgra32, null, 0).CopyPixels(bgra, w * 4, 0);
        for (var i = 0; i < bgra.Length; i += 4) if ((bgra[i] | bgra[i + 1] | bgra[i + 2]) == 0) bgra[i + 3] = 0;
        var made = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgra32, null, bgra, w * 4);
        _front = (picture, Frozen(made));
        return made;
    }

    private void DrawPicture(DrawingContext dc, BitmapSource picture, double zoom, Point origin, Size room)
    {
        var size = _look.IsHalf ? zoom / 2 : zoom;
        var (w, h) = (picture.PixelWidth * size, picture.PixelHeight * size);
        var at = origin + _look.PictureShift * zoom - (_look.Way == BackWay.Center ? new Vector(w / 2, h * .88) : default);
        var area = new Rect(at.X, at.Y, w, h);
        if (_look.Way != BackWay.Tile) { dc.DrawImage(picture, area); return; }
        var brush = new ImageBrush(picture) { TileMode = TileMode.Tile, ViewportUnits = BrushMappingMode.Absolute, Viewport = area };
        RenderOptions.SetBitmapScalingMode(brush, BitmapScalingMode.NearestNeighbor);
        dc.DrawRectangle(brush, null, new Rect(room));
    }

    private void DrawGrid(DrawingContext dc, double zoom, Point origin, Size room)
    {
        // 背景に沈まない方の色。
        var color = _look.Back.R * .3 + _look.Back.G * .59 + _look.Back.B * .11 > 140 ? Colors.Black : Colors.White;
        color.A = (byte)(_look.GridPercent * 255 / 100);
        // 交わる所が濃くならないよう、1つの形にして描く。
        var lines = new StreamGeometry();
        using (var to = lines.Open())
        {
            void Line(Point a, Point b) { to.BeginFigure(a, false, false); to.LineTo(b, true, false); }
            for (var x = Math.Floor(origin.X % zoom) + .5; x < room.Width; x += zoom) Line(new(x, 0), new(x, room.Height));
            for (var y = Math.Floor(origin.Y % zoom) + .5; y < room.Height; y += zoom) Line(new(0, y), new(room.Width, y));
        }
        lines.Freeze();
        dc.DrawGeometry(null, Frozen(new Pen(new SolidColorBrush(color), 1)), lines);
    }

    private void DrawScene(DrawingContext dc, double zoom, Point origin, Size room)
    {
        if (_look is { Picture: { } back, IsFront: false }) DrawPicture(dc, back, zoom, origin, room);
        foreach (var layer in Layers)
        {
            dc.PushOpacity(layer.Opacity);
            dc.PushTransform(new MatrixTransform(MatrixOf(layer, zoom, origin)));
            var area = new Rect(-layer.AxisX, -layer.AxisY, layer.Picture.PixelWidth, layer.Picture.PixelHeight);
            if (_look.ShowsClear && layer.Picture.Palette is { Colors: [var clear, ..] }) dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(clear.R, clear.G, clear.B)), null, area);
            dc.DrawImage(layer.Picture, area);
            dc.Pop();
            dc.Pop();
        }
        if (_look is { Picture: { } front, IsFront: true }) DrawPicture(dc, Front(front), zoom, origin, room);
        if (_look.ShowGrid && zoom >= StageLook.GridZoom) DrawGrid(dc, zoom, origin, room);
        if (_look.ShowAxis)
        {
            var (pen, isShort) = (_look.Line == AxisLine.Dash ? DashPen : AxisPen, _look.Line == AxisLine.Mark);
            if (_look.Line != AxisLine.Floor) dc.DrawLine(pen, new Point(origin.X + .5, isShort ? origin.Y - 10 : 0), new Point(origin.X + .5, isShort ? origin.Y + 11 : room.Height));
            dc.DrawLine(pen, new Point(isShort ? origin.X - 10 : 0, origin.Y + .5), new Point(isShort ? origin.X + 11 : room.Width, origin.Y + .5));
        }
        foreach (var (kind, index, box) in Boxes)
        {
            var isSelected = SelectedBox == (kind, index);
            var isPicked = isSelected || MovesToo((kind, index));
            var shown = isSelected && _boxNow is { } now ? now : isPicked && _drag == Drag.Box && _boxNow is not null ? box.Moved(_moved.X, _moved.Y) : box;
            var color = BoxColors[(int)kind - 1];
            var area = AreaOf(shown, zoom, origin);
            dc.DrawRectangle(new SolidColorBrush(Color.FromArgb(Fill switch { BoxFill.None => 0, BoxFill.Solid => isPicked ? (byte)190 : (byte)140, _ => isPicked ? (byte)60 : (byte)30 }, color.R, color.G, color.B)), new Pen(new SolidColorBrush(color), isPicked ? 2 : 1), area);
            if (isSelected) foreach (var c in Corners(area)) dc.DrawRectangle(Brushes.White, null, new Rect(c.X - HandleSize / 2, c.Y - HandleSize / 2, HandleSize, HandleSize));
        }
        if (_drag == Drag.NewBox && _boxNow is { } made) dc.DrawRectangle(null, new Pen(Brushes.White, 1) { DashStyle = DashStyles.Dash }, AreaOf(made, zoom, origin));
    }

    /// <summary>軸から数えた、一番近い点の境目。</summary>
    private (int X, int Y) EdgeAt(Point at) => ((int)Math.Round((at.X - Origin.X) / _look.Zoom), (int)Math.Round((at.Y - Origin.Y) / _look.Zoom));

    private static Matrix MatrixOf(StageLayer layer, double zoom, Point origin)
    {
        // MUGENは軸の点の真ん中で裏返すので、裏返した側は1点ずれる (m0/tools/survey_sprites.py flip)。
        var m = new Matrix(layer.FlipX ? -1 : 1, 0, 0, layer.FlipY ? -1 : 1, layer.FlipX ? 1 : 0, layer.FlipY ? 1 : 0);
        m.Translate(layer.X, layer.Y);
        m.Scale(zoom, zoom);
        m.Translate(origin.X, origin.Y);
        return m;
    }

    private static Rect AreaOf(AirBox b, double zoom, Point origin) => new(origin.X + b.Left * zoom, origin.Y + b.Top * zoom, (b.Right - b.Left) * zoom, (b.Bottom - b.Top) * zoom);
    private static Point[] Corners(Rect r) => [r.TopLeft, r.TopRight, r.BottomLeft, r.BottomRight];

    /// <summary>その点にある枠。重なっている時は、選んでいるもの、次に小さいもの。</summary>
    private (BoxKind Kind, int Index, AirBox Box)? HitAt(Point at)
    {
        var (zoom, origin) = (_look.Zoom, Origin);
        var hit = Boxes.Where(b => Rect.Inflate(AreaOf(b.Box, zoom, origin), 3, 3).Contains(at)).OrderBy(b => (b.Kind, b.Index) == SelectedBox ? 0 : 1).ThenBy(b => (long)(b.Box.Right - b.Box.Left) * (b.Box.Bottom - b.Box.Top)).FirstOrDefault();
        return hit.Box is null ? null : hit;
    }

    protected override void OnMouseDown(MouseButtonEventArgs e)
    {
        Focus();
        _from = e.GetPosition(this);
        _moved = default;
        if (e.ChangedButton == MouseButton.Right && Keyboard.Modifiers == ModifierKeys.Shift && _look.Picture is not null) { _shiftBack = _look.PictureShift; Start(Drag.Back); }
        else if (e.ChangedButton is MouseButton.Middle or MouseButton.Right) Start(Drag.Pan);
        else if (e.ChangedButton == MouseButton.Left)
        {
            var (zoom, origin) = (_look.Zoom, Origin);
            if (BoxDrawn is not null) { var (x, y) = EdgeAt(_from); _boxFrom = new(x, y, x, y); Start(Drag.NewBox); e.Handled = true; return; }
            var isMore = Keyboard.Modifiers == ModifierKeys.Control;
            if (!isMore && SelectedBox is { } s && Boxes.FirstOrDefault(b => (b.Kind, b.Index) == s) is { Box: { } box })
            {
                _corner = Array.FindIndex(Corners(AreaOf(box, zoom, origin)), c => Math.Abs(c.X - _from.X) <= HandleSize && Math.Abs(c.Y - _from.Y) <= HandleSize);
                if (_corner >= 0) { _boxFrom = box; Start(Drag.Corner); e.Handled = true; return; }
            }
            if (HitAt(_from) is { } hit)
            {
                BoxPicked?.Invoke((hit.Kind, hit.Index), isMore);
                if (isMore) { e.Handled = true; return; }
                _boxFrom = hit.Box;
                Start(Drag.Box);
            }
            else
            {
                if (SelectedBox is not null) BoxPicked?.Invoke(null, false);
                if (Drawn is not null && !Keyboard.IsKeyDown(Key.Space) && AnyPointAt(_from) is { } start) { Start(Drag.Draw); Drawn(start.X, start.Y, DrawStep.First); }
                else if (PointPicked is not null && PointAt(_from) is { } first) { Start(Drag.Pick); PointPicked(first.X, first.Y, true); }
                else Start(CanMovePicture && Layers.Count > 0 && IsOnPicture(_from) ? Drag.Picture : Drag.Pan);
            }
        }
        e.Handled = true;
    }

    private bool IsOnPicture(Point at) => PointAt(at) is not null;

    private (int X, int Y)? PointAt(Point at) => AnyPointAt(at) is { X: >= 0, Y: >= 0 } p && (Main ?? Layers[^1]).Picture is var picture && p.X < picture.PixelWidth && p.Y < picture.PixelHeight ? p : null;

    /// <summary>絵の左上から数えた点。絵の外なら、負か、大きさ以上になる。</summary>
    private (int X, int Y)? AnyPointAt(Point at)
    {
        if (Layers.Count == 0) return null;
        var layer = Main ?? Layers[^1];
        var m = MatrixOf(layer, _look.Zoom, Origin);
        if (!m.HasInverse) return null;
        m.Invert();
        var p = m.Transform(at);
        return ((int)Math.Floor(p.X + layer.AxisX), (int)Math.Floor(p.Y + layer.AxisY));
    }

    private void Start(Drag drag)
    {
        (_drag, _shiftFrom) = (drag, _look.Shift);
        CaptureMouse();
    }

    protected override void OnQueryCursor(QueryCursorEventArgs e)
    {
        base.OnQueryCursor(e);
        if (BoxDrawn is not null) (e.Cursor, e.Handled) = (Cursors.Cross, true);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        var at = e.GetPosition(this);
        Spot = (Point)((at - Origin) / _look.Zoom);
        Seen?.Invoke();
        if (_drag == Drag.None) return;
        var way = at - _from;
        if (_drag == Drag.Pick) { if (PointAt(at) is { } point) PointPicked?.Invoke(point.X, point.Y, false); return; }
        if (_drag == Drag.Draw) { if (AnyPointAt(at) is { } next) Drawn?.Invoke(next.X, next.Y, DrawStep.Next); return; }
        if (_drag == Drag.Back) { _look.PictureShift = _shiftBack + new Vector(Math.Round(way.X / _look.Zoom), Math.Round(way.Y / _look.Zoom)); _look.Notify(); return; }
        if (_drag == Drag.Pan) { (_look.Shift, _look.FitHeight) = (_shiftFrom + way, null); _look.Notify(); return; }
        if (_drag == Drag.NewBox) { var (x, y) = EdgeAt(at); _boxNow = _boxFrom! with { X2 = x, Y2 = y }; InvalidateVisual(); return; }
        var moved = ((int)Math.Round(way.X / _look.Zoom), (int)Math.Round(way.Y / _look.Zoom));
        if (moved == _moved) return;
        _moved = moved;
        var (dx, dy) = moved;
        if (_drag == Drag.Picture) PictureMoved?.Invoke(dx, dy, false);
        else if (_boxFrom is { } b)
        {
            _boxNow = _drag == Drag.Box ? b.Moved(dx, dy) : Stretch(b, _corner, dx, dy);
            InvalidateVisual();
        }
    }

    /// <summary>書かれた点の順を保ったまま、つかんだ角だけを動かす。</summary>
    private static AirBox Stretch(AirBox b, int corner, int dx, int dy)
    {
        var (isRight, isBottom) = (corner is 1 or 3, corner >= 2);
        var (x1, y1, x2, y2) = b;
        if (x1 <= x2 == isRight) x2 += dx; else x1 += dx;
        if (y1 <= y2 == isBottom) y2 += dy; else y1 += dy;
        return new(x1, y1, x2, y2);
    }

    protected override void OnMouseUp(MouseButtonEventArgs e)
    {
        var (drag, box) = (_drag, _boxNow);
        if (drag == Drag.None) return;
        (_drag, _boxNow, _boxFrom) = (Drag.None, null, null);
        ReleaseMouseCapture();
        var at = e.GetPosition(this);
        if (drag == Drag.Draw) Drawn?.Invoke(0, 0, DrawStep.Last);
        else if (drag == Drag.Pan && e.ChangedButton == MouseButton.Right && Drawn is not null && (at - _from).Length < 3 && PointAt(at) is { } right) RightPicked?.Invoke(right.X, right.Y);
        else if (drag == Drag.Pan && e.ChangedButton == MouseButton.Right && Drawn is null && (at - _from).Length < 3 && HitAt(at) is { } boxed) BoxMenu?.Invoke((boxed.Kind, boxed.Index));
        else if (drag == Drag.Picture && _moved != default) PictureMoved?.Invoke(_moved.X, _moved.Y, true);
        else if (drag == Drag.NewBox) { if (box is not null && box.Left < box.Right && box.Top < box.Bottom) BoxDrawn?.Invoke(new(box.Left, box.Top, box.Right, box.Bottom)); }
        else if (drag == Drag.Box) { if (_moved != default) BoxMoved?.Invoke(_moved.X, _moved.Y); }
        else if (box is not null) BoxChanged?.Invoke(box);
        InvalidateVisual();
        e.Handled = true;
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        // 途中でほかの窓に移った時は、なかったことにする。
        if (_drag == Drag.Picture) PictureMoved?.Invoke(0, 0, true);
        if (_drag == Drag.Draw) Drawn?.Invoke(0, 0, DrawStep.Cancelled);
        (_drag, _boxNow, _boxFrom) = (Drag.None, null, null);
        InvalidateVisual();
    }

    /// <summary>大きいキャラは、頭が切れないところまで縮める。</summary>
    private void Fit()
    {
        // 欄ごとに広さが違うので、欄を替えた時と広さが変わった時も合わせ直す。
        if (_look.FitHeight is not { } height || ActualHeight < 1 || _fitted == (height, ActualHeight)) return;
        _fitted = (height, ActualHeight);
        _look.Shift = default;
        _look.Zoom = Array.FindLast(Zooms, z => z <= _look.FitLimit && height * z <= Origin.Y - 4) is > 0 and var zoom ? zoom : Zooms[0];
        Dispatcher.BeginInvoke(_look.Notify); // 倍率の数字と、もう一方の画面
    }

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        ZoomBy(e.Delta > 0 ? 1 : -1, e.GetPosition(this));
        e.Handled = true;
    }

    /// <summary>今の絵の真ん中が、欄の真ん中に来るように見る。</summary>
    /// <param name="place">絵がない時に見る所。軸から数える。</param>
    public void GoTo(Point place)
    {
        var at = Main is { } m ? MatrixOf(m, _look.Zoom, Origin).Transform(new Point(m.Picture.PixelWidth / 2.0 - m.AxisX, m.Picture.PixelHeight / 2.0 - m.AxisY)) : Origin + (Vector)place * _look.Zoom;
        _look.FitHeight = null;
        _look.Shift += new Point(ActualWidth / 2, ActualHeight / 2) - at;
        _look.Notify();
    }

    public void ZoomBy(int steps, Point? around = null)
    {
        var at = Array.FindIndex(Zooms, z => z >= _look.Zoom);
        var next = Zooms[Math.Clamp(at + steps, 0, Zooms.Length - 1)];
        _look.FitHeight = null;
        // 指している点が動かないようにする。
        var point = around ?? Origin;
        var way = point - Origin;
        _look.Shift += way - way * (next / _look.Zoom);
        _look.Zoom = next;
        _look.Notify();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        var step = Keyboard.Modifiers == ModifierKeys.Shift ? 10 : 1;
        if (Keyboard.Modifiers == ModifierKeys.Control && (e.Key == Key.C ? CopyPressed : e.Key == Key.V ? PastePressed : null) is { } press) { press(); e.Handled = true; return; }
        if (Keyboard.Modifiers is not (ModifierKeys.None or ModifierKeys.Shift)) return;
        switch (e.Key)
        {
            case Key.Left: Nudged?.Invoke(-step, 0); break;
            case Key.Right: Nudged?.Invoke(step, 0); break;
            case Key.Up: Nudged?.Invoke(0, -step); break;
            case Key.Down: Nudged?.Invoke(0, step); break;
            case Key.Space when Drawn is not null: break;
            case Key.Delete: DeletePressed?.Invoke(); break;
            default: return;
        }
        e.Handled = true;
    }

    protected override System.Windows.Automation.Peers.AutomationPeer OnCreateAutomationPeer() => new Peer(this);

    private sealed class Peer(SpriteStage owner) : System.Windows.Automation.Peers.FrameworkElementAutomationPeer(owner)
    {
        protected override string GetClassNameCore() => nameof(SpriteStage);
        protected override System.Windows.Automation.Peers.AutomationControlType GetAutomationControlTypeCore() => System.Windows.Automation.Peers.AutomationControlType.Image;
        protected override bool IsControlElementCore() => true;
        protected override string GetHelpTextCore() => string.Create(CultureInfo.InvariantCulture, $"zoom {owner._look.Zoom} layers {owner.Layers.Count} boxes {owner.Boxes.Count}");
    }

    private static T Frozen<T>(T item) where T : Freezable { item.Freeze(); return item; }
}
