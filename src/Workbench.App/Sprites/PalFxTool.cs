using System.Diagnostics;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Workbench.App.Views;
using Workbench.Formats;

namespace Workbench.App.Sprites;

/// <summary>色の効果を絵で確かめながら決めて、PalFX や AllPalFX などの形で書き入れる。</summary>
internal static class PalFxTool
{
    private static readonly string[] Kinds = ["PalFX", "AllPalFX", "BGPalFX", "HitDef"];

    public static void Show(VisualContext visual, CodeArea view, FrameworkElement owner)
    {
        var look = new StageLook { Back = visual.Look.Back, Zoom = 2, ShowAxis = false };
        var stage = Ui.Id(new SpriteStage(look), "PalFxStage");
        NumberBox Number(string id, int value, int min, int max)
        {
            var box = Ui.Id(new NumberBox { Minimum = min, Maximum = max, Width = 52, Margin = new Thickness(0, 0, 4, 0) }, id);
            box.Show(value);
            box.Stepped += d => { if (int.TryParse(box.Text, out var v)) box.Show(Math.Clamp(v + d, min, max)); };
            return box;
        }
        NumberBox[] Three(string id, int value, int min) => [.. "RGB".Select(c => Number(id + c, value, min, 9999))];
        var time = Number("FxTime", 20, -1, 99999);
        var (add, mul, sin) = (Three("FxAdd", 0, -9999), Three("FxMul", 256, 0), Three("FxSin", 0, -9999));
        var period = Number("FxPeriod", 10, 1, 9999);
        var color = Number("FxColor", 256, 0, 256);
        var invert = Ui.Check("Fx_Invert", false, _ => { });
        var kind = Ui.Id(new ComboBox { ItemsSource = Kinds, SelectedIndex = 0, Margin = Ui.Gap }, "FxKind");
        var text = Ui.Id(new TextBox { IsReadOnly = true, AcceptsReturn = true, Height = 150, VerticalScrollBarVisibility = ScrollBarVisibility.Auto }, "FxText");

        static int Of(NumberBox b) => int.TryParse(b.Text, out var v) ? Math.Clamp(v, b.Minimum, b.Maximum) : 0;
        static string List(IEnumerable<NumberBox> boxes) => string.Join(", ", boxes.Select(Of));
        string Write()
        {
            var isHit = kind.SelectedIndex == 3;
            var head = isHit ? "palfx." : "";
            var lines = new StringBuilder();
            if (!isHit) lines.Append($"[State {view.Active.CaretState?.Number ?? 0}, {Kinds[kind.SelectedIndex]}]\ntype = {Kinds[kind.SelectedIndex]}\ntrigger1 = Time = 0\n");
            lines.Append($"{head}time = {Of(time)}\n{head}add = {List(add)}\n{head}mul = {List(mul)}\n");
            if (sin.Any(b => Of(b) != 0)) lines.Append($"{head}sinadd = {List(sin)}, {Of(period)}\n");
            if (invert.IsChecked == true) lines.Append($"{head}invertall = 1\n");
            if (Of(color) != 256) lines.Append($"{head}color = {Of(color)}\n");
            return lines.ToString();
        }

        var clock = Stopwatch.StartNew();
        var tick = -1;
        void Draw(object? sender, EventArgs e)
        {
            var now = (int)(clock.Elapsed.TotalSeconds * 60);
            if (now == tick) return;
            tick = now;
            text.Text = Write();
            // 顔を選んだままなら、立ち絵で見せる。
            if ((visual.Sprites?.CurrentSprite is { Group: not 9000 } chosen ? chosen : visual.Sprites?.Find(0, 0) ?? visual.Sprites?.CurrentSprite) is not { } sprite) return;
            // 効果が切れたら少し元の色を見せて、くり返す。
            var length = Of(time);
            var t = length < 0 ? now : now % (length + 30);
            var isOn = length < 0 || t < length;
            var colors = isOn ? Apply(visual.ColorsOf(sprite), t, [.. add.Select(Of)], [.. mul.Select(Of)], [.. sin.Select(Of)], Of(period), invert.IsChecked == true, Of(color)) : visual.ColorsOf(sprite);
            stage.Layers = sprite.Image.IsBroken ? [] : [new(Pictures.Make(sprite.Image.Pixels(), sprite.Image.Width, sprite.Image.Height, colors), 0, 0, sprite.AxisX, sprite.AxisY)];
            stage.InvalidateVisual();
        }

        var fields = Ui.Stack(Ui.Field("Fx_Kind", kind), Ui.Field("Fx_Time", time), Ui.Field("Fx_Add", add), Ui.Field("Fx_Mul", mul), Ui.Field("Fx_Sin", [.. sin, period]), Ui.Field("Fx_Color", color), invert, text);
        fields.Width = 350;
        fields.Margin = new Thickness(0, 0, 12, 0);
        DockPanel.SetDock(fields, Dock.Left);
        var window = Ui.Dialog("Aid_PalFx", Ui.Fill(new DockPanel(), fields, stage), "Template_Insert", () => { view.Active.InsertBlock(Write()); return true; }, 800, 520, owner);
        CompositionTarget.Rendering += Draw;
        window.Closed += (_, _) => CompositionTarget.Rendering -= Draw;
        window.ShowDialog();
    }

    /// <summary>説明書どおり、color、invertall、add と sinadd、mul の順に効く。白黒の重みは画面からの実測 (m0/tools/verify_palfx.py)。</summary>
    internal static SpritePalette Apply(SpritePalette from, int t, int[] add, int[] mul, int[] sin, int period, bool invert, int color)
    {
        var rgb = new byte[SpritePalette.Size];
        var wave = Math.Sin(2 * Math.PI * t / period);
        for (var i = 0; i < 256; i++)
        {
            var gray = (from.Rgb[i * 3] * 5 + from.Rgb[i * 3 + 1] * 7 + from.Rgb[i * 3 + 2] * 4) / 16.0;
            for (var c = 0; c < 3; c++)
            {
                var v = gray + (from.Rgb[i * 3 + c] - gray) * color / 256;
                if (invert) v = 255 - v;
                rgb[i * 3 + c] = (byte)Math.Clamp((v + add[c] + sin[c] * wave) * mul[c] / 256, 0, 255);
            }
        }
        return new(rgb);
    }
}
