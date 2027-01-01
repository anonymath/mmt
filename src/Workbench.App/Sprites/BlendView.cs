using System.Windows;
using System.Windows.Controls;
using Workbench.Formats;

namespace Workbench.App.Sprites;

/// <summary>選んだコマの透過。</summary>
public sealed class BlendView : ContentControl
{
    private static readonly string[] Blends = ["", "A", "A1", "S"];
    internal static readonly string[] BlendKeys = ["Blend_None", "Blend_Add", "Blend_Half", "Blend_Sub", "Blend_Custom"];
    /// <summary>BlendKeys の何番目か。</summary>
    internal static int BlendOf(AirElement e) => Array.IndexOf(Blends, e.Blend.ToUpperInvariant()) is >= 0 and var at ? at : 4;

    private readonly VisualContext _visual;
    private readonly ComboBox _blend;
    private readonly NumberBox _source = Ui.Id(new NumberBox { Width = 50, Minimum = 0, Maximum = 256, IsLive = true }, "FrameSource"), _below = Ui.Id(new NumberBox { Width = 50, Minimum = 0, Maximum = 256, IsLive = true }, "FrameBelow");
    private readonly WrapPanel _mix;
    private readonly StackPanel _body;
    private bool _isShowing;

    public BlendView(VisualContext visual, AnimCommands commands)
    {
        (_visual, Focusable) = (visual, false);
        _blend = Ui.Combo("FrameBlend", BlendKeys, 0, i =>
        {
            if (_isShowing) return;
            if (i < 4) commands.Change(e => e with { Blend = Blends[i] });
            else commands.Change(e => e with { Blend = $"AS{e.Mix.Source}D{e.Mix.Below}" });
        });
        BindMix(commands, _source, m => m.Source, (m, v) => (v, m.Below));
        BindMix(commands, _below, m => m.Below, (m, v) => (m.Source, v));
        _mix = Ui.Wrap(Ui.Field("Blend_Source", _source), Ui.Field("Blend_Below", _below));
        _mix.SetBinding(ToolTipProperty, Loc.Bind("Blend_Note"));
        _body = Ui.Stack(Ui.Wrap(Ui.Field("Blend_Kind", _blend)), _mix);
        _body.Margin = new Thickness(10, 6, 6, 6);
        Content = Ui.Scroll(_body);
        visual.Switched += Refresh;
        visual.AnimSelected += Refresh;
        Loc.Current.PropertyChanged += (_, _) => Refresh();
        Refresh();
    }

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
        _blend.SelectedIndex = frame is null ? 0 : BlendOf(frame.Element);
        _source.Show(FrameEditView.Same(anims, e => e.Mix.Source));
        _below.Show(FrameEditView.Same(anims, e => e.Mix.Below));
        // 減算には割合がない。ほかは、打つと「割合を指定」に変わる。
        _mix.IsEnabled = frame?.Element.Mix.IsSubtract == false;
        _isShowing = false;
    }
}
