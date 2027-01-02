using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Workbench.Formats;

namespace Workbench.App.Sprites;

/// <summary>アニメを動かして見る欄。止めている間は、位置と判定をマウスで動かせる。</summary>
public sealed class AnimCanvasView : DockPanel
{
    private readonly VisualContext _visual;
    private readonly SpriteStage _stage;
    private readonly TextBlock _time = new() { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 6), MinWidth = 120 };
    private readonly Button _play;
    private readonly Stopwatch _clock = new();
    private readonly Overlays _overlays;
    private readonly OverlayPanel? _panel;
    private bool _movesBoxes, _linksTrail, _isPlaying, _hasTrail, _showAttack = true, _showHurt = true;
    private readonly AngleLook _angle = new();
    private int _tick = -1;

    public AnimCanvasView(VisualContext visual, AnimCommands commands, Overlays overlays)
    {
        (_visual, _overlays) = (visual, overlays);
        _stage = Ui.Id(new SpriteStage(visual.Look) { CanMovePicture = true }, "AnimStage");
        _play = Ui.Lead(Ui.Button("Air_Play", Toggle));
        Ui.Id(_time, "AnimTime");
        NumberBox Look(string id, int minimum, int maximum, int unit, int step, Func<int> get, Action<int> set)
        {
            var box = Ui.Id(new NumberBox { Minimum = minimum, Maximum = maximum, Unit = unit, Width = 48 }, id);
            box.Entered += set;
            box.Stepped += d => set(Math.Clamp(get() + d * step, minimum, maximum));
            box.SetBinding(ToolTipProperty, Loc.Bind("Air_LookNote"));
            box.Show(get());
            _angle.Changed += () => box.Show(get());
            return box;
        }
        var angle = Ui.Fill(Ui.Field("Air_Angle", Look("AnimAngle", -360, 360, 1, 1, () => _angle.Angle, v => _angle.Set(v, _angle.ScaleX, _angle.ScaleY))),
            Ui.Field("Angle_X", Look("AnimScaleX", 10, 400, 100, 10, () => _angle.ScaleX, v => _angle.Set(_angle.Angle, v, _angle.ScaleY))),
            Ui.Field("Angle_Y", Look("AnimScaleY", 10, 400, 100, 10, () => _angle.ScaleY, v => _angle.Set(_angle.Angle, _angle.ScaleX, v))), Ui.Button("Angle_Reset", _angle.Reset));
        foreach (var part in angle.Children.OfType<FrameworkElement>().Skip(2)) (part.Margin, part.VerticalAlignment) = (new Thickness(12, 0, 0, 0), VerticalAlignment.Center);
        _angle.Changed += Refresh;
        var bar = Ui.Wrap(_play, _time, Ui.Check("Air_ShowAttack", true, on => { _showAttack = commands.ShowsAttack = on; Refresh(); }), Ui.Check("Air_ShowHurt", true, on => { _showHurt = commands.ShowsHurt = on; Refresh(); }),
            Ui.Check("Stage_Onion", overlays.IsOn, on => { _overlays.IsOn = on; Refresh(); }, "Over_Note"), Ui.Check("Air_Trail", false, on => { _hasTrail = on; Refresh(); }, "Air_LookNote"), angle);
        var look = SpriteCanvasView.LookBar(visual, _stage, null, TrailLink()).ToList();
        // 段が増えて絵の場所が狭くならないよう、空いている所に入れる。
        bar.Children.Insert(bar.Children.IndexOf(angle), look[^1]);
        foreach (var item in look.SkipLast(1)) bar.Children.Add(item);
        bar.Margin = new Thickness(8, 0, 2, 0);
        var tools = BoxBar(commands);
        SetDock(tools, Dock.Top);
        SetDock(bar, Dock.Top);
        _panel = new OverlayPanel(_overlays, "Over_AddFrames", Describe, () => visual.Anims is { Current: { Frames.Count: > 0 } a } anims ? anims.Selected.Select(i => (a.Number, i)) : [], Refresh);
        SetDock(_panel, Dock.Right);
        Ui.Fill(this, tools, bar, _panel, _stage);
        _stage.PictureMoved += (dx, dy, isLast) => { if (isLast) { Refresh(); commands.Move(dx, dy); } else Refresh(dx, dy); };
        _stage.BoxPicked += (box, isMore) => visual.Anims?.SelectBox(box, isMore);
        _stage.BoxMoved += commands.MoveBoxes;
        var menu = BoxMenu(commands);
        _stage.BoxMenu += box =>
        {
            // いくつも選んでいる時は、そのまとまりのまま。
            if (visual.Anims?.Picked.Contains(box) == false) visual.Anims.SelectBox(box);
            menu.IsOpen = true;
        };
        _stage.CopyPressed += commands.CopyBoxes;
        _stage.PastePressed += () => commands.PasteBoxes(false);
        _stage.MovesToo = b => !_isPlaying && visual.Anims is { Box: not null } anims && (commands.Scope != BoxScope.Picked || anims.Picked.Contains(b));
        commands.ScopeChanged += Refresh;
        commands.PlaceAsked += () => { if (visual.Anims?.Frame is { Element: var e }) _stage.GoTo(new(e.X, e.Y)); };
        _stage.BoxChanged += box => commands.ChangeBox(_ => box);
        _stage.Nudged += (dx, dy) => { if (visual.Anims?.Box is null) commands.Move(dx, dy); else commands.MoveBoxes(dx, dy); };
        _stage.DeletePressed += () => { if (visual.Anims?.Box is null) commands.DeleteFrames(); else commands.DeleteBox(); };
        visual.Switched += () => Refresh();
        visual.AnimSelected += () => Refresh();
        visual.SpritesChanged += () => Refresh();
        visual.ActChanged += () => Refresh();
        Loc.Current.PropertyChanged += (_, _) => Refresh();
        Unloaded += (_, _) => Stop();
        Refresh();
    }

    private ContextMenu BoxMenu(AnimCommands commands)
    {
        static MenuItem Title(string key) { var title = Ui.Item(key, () => { }); title.IsEnabled = false; return title; }
        var menu = new ContextMenu { PlacementTarget = _stage };
        foreach (var item in new object[]
        {
            Title("Panel_Frames"), Ui.Item("Air_AddFrame", commands.AddFrame), Ui.Item("Edit_Cut", () => { commands.CopyFrames(); commands.DeleteFrames(); }), Ui.Item("Edit_Copy", commands.CopyFrames), Ui.Item("Spr_Paste", commands.PasteFrames), Ui.Item("Air_DeleteFrame", commands.DeleteFrames),
            new Separator(), Title("Box_Title"), Ui.Item("Box_Copy", commands.CopyBoxes, "Ctrl+C"), Ui.Item("Box_Paste", () => commands.PasteBoxes(false), "Ctrl+V"), Ui.Item("Box_PasteOver", () => commands.PasteBoxes(true)), Ui.Item("Air_DeleteBox", commands.DeleteBox, "Del"),
            new Separator(), Ui.Item("Air_Grow", () => commands.Grow(1)), Ui.Item("Air_Shrink", () => commands.Grow(-1)), Ui.Item("Air_Turn", commands.Turn), Ui.Item("Box_Reshape", () => BoxShape.Show(_visual, commands, this)),
            new Separator(), Ui.Item("Air_AddAttack", () => commands.AddBox(BoxKind.Attack)), Ui.Item("Air_AddHurt", () => commands.AddBox(BoxKind.Hurt)), Ui.Item("Air_CopyBefore", commands.CopyFromBefore), Ui.Item("Air_CopyAll", commands.CopyToAll),
        }) menu.Items.Add(item);
        return menu;
    }

    private MenuItem TrailLink()
    {
        var item = Ui.Id(Ui.Item("Air_TrailLink", () => { }), "Air_TrailLink");
        item.IsCheckable = true;
        item.Click += (_, _) => { _linksTrail = item.IsChecked; Refresh(); };
        return item;
    }

    /// <summary>枠の描き足し方と、見せ方。</summary>
    private WrapPanel BoxBar(AnimCommands commands)
    {
        var bar = new WrapPanel { Margin = new Thickness(8, 6, 2, 0) };
        foreach (var (id, kind) in new (string, BoxKind?)[] { ("Box_Move", null), ("Box_DrawAttack", BoxKind.Attack), ("Box_DrawHurt", BoxKind.Hurt) })
        {
            var button = Ui.Id(new RadioButton { Style = (Style)Application.Current.Resources["ScreenButton"], GroupName = "box tool", IsChecked = kind is null, Margin = Ui.Gap }, id);
            button.SetBinding(ContentControl.ContentProperty, Loc.Bind(id));
            button.SetBinding(ToolTipProperty, Loc.Bind(kind is null ? "Box_MoveNote" : "Box_DrawNote"));
            button.Checked += (_, _) => { _stage.BoxDrawn = kind is { } k ? box => commands.AddBox(k, box) : null; _stage.Cursor = kind is null ? null : System.Windows.Input.Cursors.Cross; };
            bar.Children.Add(button);
        }
        return Ui.Fill(bar, Ui.Check("Box_WithPicture", false, on => { commands.MovesBoxes = _movesBoxes = on; }, "Box_WithPictureNote"),
            Ui.Field("Box_Fill", Ui.Combo("BoxFill", ["Box_Light", "Box_Solid", "Box_Line"], 0, i => { _stage.Fill = (BoxFill)i; _stage.InvalidateVisual(); })));
    }

    public void Toggle()
    {
        if (_isPlaying) { Stop(); return; }
        if (_visual.Anims?.Current is not { Frames.Count: > 0 }) return;
        _isPlaying = true;
        _clock.Restart();
        CompositionTarget.Rendering += OnRendering;
        _play.SetBinding(ContentControl.ContentProperty, Loc.Bind("Air_Stop"));
    }

    private void Stop()
    {
        if (!_isPlaying) return;
        (_isPlaying, _tick) = (false, -1);
        CompositionTarget.Rendering -= OnRendering;
        _play.SetBinding(ContentControl.ContentProperty, Loc.Bind("Air_Play"));
        Refresh();
    }

    private void OnRendering(object? sender, EventArgs e)
    {
        var tick = (int)(_clock.Elapsed.TotalSeconds * 60);
        if (tick == _tick) return;
        _tick = tick;
        Refresh();
    }

    private void Refresh() => Refresh(0, 0);

    private void Refresh(int dx, int dy)
    {
        List<StageLayer> layers = [];
        StageLayer? main = null;
        List<(BoxKind, int, AirBox)> boxes = [];
        _time.Text = "";
        if (_visual.Anims is { Current: { Frames.Count: > 0 } action } anims)
        {
            var index = _isPlaying ? action.FrameAt(_tick) : Math.Min(anims.FrameIndex, action.Frames.Count - 1);
            var frame = action.Frames[index];
            _time.Text = Loc.Current.Format("Air_Time", index + 1, action.Frames.Count, _isPlaying ? _tick : action.Frames.Take(index).Sum(f => Math.Max(0, f.Element.Time)));
            if (_hasTrail)
            {
                var now = _isPlaying ? _tick : action.Frames.Take(index).Sum(f => Math.Max(0, f.Element.Time));
                // つなぐ時は、始まりの残像に、終わりの方のコマを出す。
                var whole = _linksTrail && action.Length is > 0 and var length ? length : 0;
                for (var k = 5; k >= 1; k--)
                {
                    var at = now - k * 4;
                    while (at < 0 && whole > 0) at += whole;
                    if (at >= 0) Put(action.Frames[action.FrameAt(at)].Element, .5 - k * .08);
                }
            }
            var element = frame.Element with { X = frame.Element.X + dx, Y = frame.Element.Y + dy };
            foreach (var o in _overlays.ToDraw())
            {
                if (o.Kind != OverlayKind.Current) { if (FrameOf(o) is { } other) Put(other.Element, o.Percent / 100.0); }
                else if (_visual.LayerOf(element, o.Percent / 100.0, look: _angle) is { } now) layers.Add(main = now);
            }
            // 絵と一緒に動かす時は、引いている間も枠が付いてくる。
            var (bx, by) = _movesBoxes ? (dx, dy) : (0, 0);
            if (_showHurt) boxes.AddRange(frame.Hurt.Select((b, i) => (BoxKind.Hurt, i, b.Moved(bx, by))));
            if (_showAttack) boxes.AddRange(frame.Attack.Select((b, i) => (BoxKind.Attack, i, b.Moved(bx, by))));
        }
        (_stage.Layers, _stage.Main) = (layers, main);
        _stage.Boxes = boxes;
        _stage.SelectedBox = _isPlaying ? null : _visual.Anims?.Box;
        _stage.CanMovePicture = !_isPlaying;
        _stage.IsHitTestVisible = !_isPlaying;
        _stage.InvalidateVisual();
        if (!_isPlaying) _panel?.Show();

        void Put(AirElement e, double opacity) { if (_visual.LayerOf(e, opacity) is { } layer) layers.Add(layer); }
    }

    /// <summary>重ねるコマ。前後のコマは止めている間だけ出す。編集中のコマと同じものは、二重に描かないよう外す。</summary>
    private AirFrame? FrameOf(Overlay o)
    {
        if (_visual.Anims is not { Current: { } action } anims || _isPlaying && o.Kind == OverlayKind.Near) return null;
        var (from, at) = o.Kind == OverlayKind.Near ? (action, anims.FrameIndex + o.A) : (anims.Actions.Find(a => a.Number == o.A && !a.IsIgnored), o.B);
        return from is not null && at >= 0 && at < from.Frames.Count && (_isPlaying || from != action || at != anims.FrameIndex) ? from.Frames[at] : null;
    }

    private (string, bool) Describe(Overlay o)
    {
        if (o.Kind == OverlayKind.Current) return (Loc.Current["Over_CurrentFrame"], true);
        var frame = FrameOf(o);
        if (o.Kind == OverlayKind.Fixed) return (Loc.Current.Format("Over_Frame", o.A, o.B + 1), frame is not null);
        var number = frame is null ? "" : $"  {frame.Element.Group}, {frame.Element.Number}";
        return (Loc.Current.Format(o.A < 0 ? "Over_Before" : "Over_After", Math.Abs(o.A)) + number, frame is not null);
    }
}
