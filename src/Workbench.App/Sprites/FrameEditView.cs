using System.Windows;
using System.Windows.Controls;
using Workbench.Formats;

namespace Workbench.App.Sprites;

/// <summary>選んだコマと判定の値。</summary>
public sealed class FrameEditView : ContentControl
{
    private static readonly string[] Blends = ["", "A", "A1", "S"];

    private readonly VisualContext _visual;
    private readonly NumberBox _group = Ui.Id(new NumberBox(), "FrameGroup"), _number = Ui.Id(new NumberBox(), "FrameNumber"), _x = Ui.Id(new NumberBox(), "FrameX"), _y = Ui.Id(new NumberBox(), "FrameY"),
        _time = Ui.Id(new NumberBox { Minimum = -1, Maximum = int.MaxValue }, "FrameTime");
    private readonly NumberBox[] _box = [.. Enumerable.Range(1, 4).Select(i => Ui.Id(new NumberBox { Width = 50 }, $"Box{i}"))];
    private readonly CheckBox _flipX, _flipY, _loop;
    private readonly ComboBox _blend;
    private readonly NumberBox _source = Ui.Id(new NumberBox { Width = 50, Minimum = 0, Maximum = 256, IsLive = true }, "FrameSource"), _below = Ui.Id(new NumberBox { Width = 50, Minimum = 0, Maximum = 256, IsLive = true }, "FrameBelow");
    private readonly StackPanel _mix;
    private readonly TextBlock _boxes = Ui.Plain("FrameBoxes");
    private readonly StackPanel _body;
    private readonly WrapPanel _boxTools;
    private readonly Func<bool> _hasTarget;
    private bool _isShowing;

    public FrameEditView(VisualContext visual, AnimCommands commands)
    {
        (_visual, Focusable) = (visual, false);
        BindSprite(commands, _group, _number);
        Bind(commands, _x, e => e.X, (e, v) => e with { X = v });
        Bind(commands, _y, e => e.Y, (e, v) => e with { Y = v });
        Bind(commands, _time, e => e.Time, (e, v) => e with { Time = v });
        _time.SetBinding(ToolTipProperty, Loc.Bind("Air_TimeNote"));
        for (var i = 0; i < 4; i++)
        {
            var at = i;
            _box[i].Entered += v => commands.ChangeBox(b => With(b, at, _ => v));
            _box[i].Stepped += d => commands.ChangeBox(b => With(b, at, v => v + d));
        }
        _flipX = Ui.Check("Air_FlipX", false, on => { if (!_isShowing) commands.Change(e => e with { Flip = (on ? "H" : "") + (e.FlipY ? "V" : "") }); });
        _flipY = Ui.Check("Air_FlipY", false, on => { if (!_isShowing) commands.Change(e => e with { Flip = (e.FlipX ? "H" : "") + (on ? "V" : "") }); });
        _loop = Ui.Check("Air_Loop", false, _ => { if (!_isShowing) commands.ToggleLoop(); }, "Air_LoopNote");
        _blend = Ui.Combo("FrameBlend", ["Blend_None", "Blend_Add", "Blend_Half", "Blend_Sub", "Blend_Custom"], 0, i =>
        {
            if (_isShowing) return;
            if (i < 4) commands.Change(e => e with { Blend = Blends[i] });
            else commands.Change(e => e with { Blend = $"AS{e.Mix.Source}D{e.Mix.Below}" });
        });
        BindMix(commands, _source, m => m.Source, (m, v) => (v, m.Below));
        BindMix(commands, _below, m => m.Below, (m, v) => (m.Source, v));
        _mix = new StackPanel { Orientation = Orientation.Horizontal };
        _mix.SetBinding(ToolTipProperty, Loc.Bind("Blend_Note"));
        Ui.Fill(_mix, Ui.Field("Blend_Source", _source), Ui.Field("Blend_Below", _below));
        _boxTools = Ui.Wrap(Ui.Field("Air_Box", [.. _box]), Ui.Button("Air_Grow", () => commands.Grow(1)), Ui.Button("Air_Shrink", () => commands.Grow(-1)), Ui.Button("Air_Turn", commands.Turn), Ui.Button("Box_Reshape", () => BoxShape.Show(visual, commands, this)), Ui.Button("Air_DeleteBox", commands.DeleteBox));
        var scope = Ui.Combo("BoxScope", ["Box_Picked", "Box_Frame", "Box_Frames"], 0, i => commands.Scope = (BoxScope)i);
        scope.SetBinding(ToolTipProperty, Loc.Bind("Box_ScopeNote"));
        _hasTarget = () => commands.HasTarget;
        commands.ScopeChanged += Refresh;
        _body = Ui.Stack(
            Ui.Wrap(Ui.Field("Air_Sprite", _group, _number), Ui.Field("Air_Place", _x, _y), Ui.Field("Air_Length", _time), _flipX, _flipY, _loop, Ui.Field("Air_Blend", _blend), _mix),
            Ui.Wrap(Ui.Button("Air_AddAttack", () => commands.AddBox(BoxKind.Attack)), Ui.Button("Air_AddHurt", () => commands.AddBox(BoxKind.Hurt)), Ui.Button("Air_CopyBefore", commands.CopyFromBefore), Ui.Button("Air_CopyAll", commands.CopyToAll, "Air_CopyAllNote"),
                Ui.Button("Box_Copy", commands.CopyBoxes, "Box_CopyNote"), Ui.Button("Box_Paste", () => commands.PasteBoxes(false), "Box_PasteNote"), Ui.Button("Box_PasteOver", () => commands.PasteBoxes(true), "Box_PasteOverNote")),
            Ui.Wrap(Ui.Field("Box_Scope", scope), _boxes), _boxTools);
        _body.Margin = new Thickness(10, 6, 6, 6);
        Content = Ui.Scroll(_body);
        visual.Switched += Refresh;
        visual.AnimSelected += Refresh;
        Loc.Current.PropertyChanged += (_, _) => Refresh();
        Refresh();
    }

    private static void Bind(AnimCommands commands, NumberBox box, Func<AirElement, int> get, Func<AirElement, int, AirElement> set)
    {
        box.Entered += v => commands.Change(e => set(e, v));
        box.Stepped += d => commands.Change(e => set(e, Math.Clamp(get(e) + d, box.Minimum, box.Maximum)));
    }

    /// <summary>選んだコマの絵を、グループと番号で決める欄にする。</summary>
    internal static void BindSprite(AnimCommands commands, NumberBox group, NumberBox number)
    {
        Bind(commands, group, e => e.Group, (e, v) => e with { Group = v });
        Bind(commands, number, e => e.Number, (e, v) => e with { Number = v });
    }

    /// <summary>選んだコマで同じ値なら、その値。違えば null。</summary>
    internal static int? Same(AirDocument? anims, Func<AirElement, int> of) =>
        anims?.Frame is not null && anims.Selected.Select(i => of(anims.Current!.Frames[i].Element)).Distinct().ToList() is [var value] ? value : null;

    private static AirBox With(AirBox b, int at, Func<int, int> change) => at switch
    {
        0 => b with { X1 = change(b.X1) }, 1 => b with { Y1 = change(b.Y1) }, 2 => b with { X2 = change(b.X2) }, _ => b with { Y2 = change(b.Y2) },
    };

    private static void BindMix(AnimCommands commands, NumberBox box, Func<(int Source, int Below), int> get, Func<(int Source, int Below), int, (int Source, int Below)> set)
    {
        // 欄に入ってから出るまでの変更は、1回で元に戻せる。
        var step = new object();
        box.GotKeyboardFocus += (_, _) => step = new object();
        box.Entered += v => Change(_ => v);
        box.Stepped += d => Change(v => Math.Clamp(v + d, 0, 256));

        void Change(Func<int, int> change) => commands.Change(e =>
        {
            var now = (e.Mix.Source, e.Mix.Below);
            var (source, below) = set(now, change(get(now)));
            return e with { Blend = $"AS{source}D{below}" };
        }, step);
    }

    private void Refresh()
    {
        _isShowing = true;
        var anims = _visual.Anims;
        var frame = anims?.Frame;
        _body.IsEnabled = frame is not null && anims is { File.IsReadOnly: false };
        _group.Show(Same(anims, e => e.Group));
        _number.Show(Same(anims, e => e.Number));
        _x.Show(Same(anims, e => e.X));
        _y.Show(Same(anims, e => e.Y));
        _time.Show(Same(anims, e => e.Time));
        (_flipX.IsChecked, _flipY.IsChecked, _loop.IsChecked) = (frame?.Element.FlipX == true, frame?.Element.FlipY == true, frame?.IsLoopStart == true);
        var blend = frame?.Element.Blend.ToUpperInvariant() ?? "";
        _blend.SelectedIndex = Array.IndexOf(Blends, blend) is >= 0 and var at ? at : 4;
        _source.Show(Same(anims, e => e.Mix.Source));
        _below.Show(Same(anims, e => e.Mix.Below));
        _mix.Visibility = _blend.SelectedIndex == 4 ? Visibility.Visible : Visibility.Collapsed;
        var box = anims?.CurrentBox;
        _boxTools.IsEnabled = _hasTarget();
        foreach (var input in _box) input.IsEnabled = box is not null;
        int?[] sides = [box?.X1, box?.Y1, box?.X2, box?.Y2];
        for (var i = 0; i < 4; i++) _box[i].Show(sides[i]);
        _boxes.Text = frame is null ? "" : box is null ? Loc.Current.Format("Air_BoxCount", frame.Attack.Count, frame.Hurt.Count) : anims!.Picked.Count > 1 ? Loc.Current.Format("Box_PickedMany", anims.Picked.Count) : Loc.Current[anims.Box!.Value.Kind == BoxKind.Attack ? "Air_IsAttack" : "Air_IsHurt"];
        _isShowing = false;
    }
}
