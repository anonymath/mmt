using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using Workbench.App.Views;
using Workbench.Formats;

namespace Workbench.App.Sprites;

/// <summary>投げる側のアニメの1コマごとに、相手の絵と位置を決めて、ステートと相手用のアニメを作る。</summary>
internal static class ThrowTool
{
    internal sealed record Victim(int Group, int Number, int X, int Y, string Flip);

    public static void Show(VisualContext visual, CodeArea view, FrameworkElement owner)
    {
        if (visual.Anims is not { } anims) return;
        anims.Refresh();
        var choices = anims.Actions.Where(a => !a.IsIgnored && a.Frames.Count > 0).ToList();
        if (choices.Count == 0) return;
        var look = new StageLook { Back = visual.Look.Back, Zoom = 2 };
        var stage = Ui.Id(new SpriteStage(look) { CanMovePicture = true }, "ThrowStage");
        var actions = Ui.Id(new ComboBox { Margin = Ui.Gap, MinWidth = 150, ItemsSource = choices.ConvertAll(a => $"{a.Number} {a.Name}".TrimEnd()) }, "ThrowAnim");
        var frames = Ui.Id(new ListBox { Width = 130, Margin = new Thickness(0, 0, 12, 0) }, "ThrowFrames");
        NumberBox Number(string id, int min = short.MinValue, int max = short.MaxValue) => Ui.Id(new NumberBox { Minimum = min, Maximum = max, Margin = new Thickness(0, 0, 4, 0) }, id);
        var (group, number, x, y) = (Number("VictimGroup"), Number("VictimNumber"), Number("VictimX"), Number("VictimY"));
        var (state, release, damage) = (Number("ThrowState", 0, 99999), Number("ThrowRelease", 1, 999), Number("ThrowDamage", 0, 9999));
        state.Show(view.Active.FreeState());
        damage.Show(80);
        List<Victim> victims = [];
        AirAction action = choices[0];
        var isShowing = false;
        CheckBox faces = null!, flipX = null!, flipY = null!;
        faces = Ui.Check("Throw_Facing", true, _ => Draw());
        flipX = Ui.Check("Air_FlipX", false, _ => SetFlip());
        flipY = Ui.Check("Air_FlipY", false, _ => SetFlip());

        int At() => Math.Max(0, frames.SelectedIndex);
        void Change(Func<Victim, Victim> change) { if (isShowing || victims.Count == 0) return; victims[At()] = change(victims[At()]); Draw(); }
        void SetFlip() => Change(v => v with { Flip = (flipX.IsChecked == true ? "H" : "") + (flipY.IsChecked == true ? "V" : "") });
        foreach (var (box, get, set) in new (NumberBox, Func<Victim, int>, Func<Victim, int, Victim>)[]
            { (group, v => v.Group, (v, n) => v with { Group = n }), (number, v => v.Number, (v, n) => v with { Number = n }), (x, v => v.X, (v, n) => v with { X = n }), (y, v => v.Y, (v, n) => v with { Y = n }) })
        {
            box.Entered += n => Change(v => set(v, n));
            box.Stepped += d => Change(v => set(v, SpriteCommands.Short(get(v) + d)));
        }

        void Choose()
        {
            action = choices[Math.Max(0, actions.SelectedIndex)];
            victims = [.. action.Frames.Select(_ => new Victim(5000, 0, 40, 0, ""))];
            release.Show(action.Frames.Count);
            isShowing = true;
            frames.ItemsSource = action.Frames.Select((f, i) => $"{i + 1}:  {f.Element.Group}, {f.Element.Number}").ToList();
            frames.SelectedIndex = 0;
            isShowing = false;
            Draw();
        }

        void Draw() => DrawAt(0, 0);
        void DrawAt(int dx, int dy)
        {
            if (victims.Count == 0) return;
            var (v, e) = (victims[At()], action.Frames[At()].Element);
            isShowing = true;
            group.Show(v.Group);
            number.Show(v.Number);
            x.Show(v.X + dx);
            y.Show(v.Y + dy);
            (flipX.IsChecked, flipY.IsChecked) = (v.Flip.Contains('H'), v.Flip.Contains('V'));
            isShowing = false;
            List<StageLayer> layers = [];
            if (visual.LayerOf(e) is { } mine) layers.Add(mine);
            // 相手の代わりに、このキャラの同じ番号の絵を出す。
            var isTurned = v.Flip.Contains('H') != (faces.IsChecked == true);
            if (visual.LayerOf(new(v.Group, v.Number, v.X + dx, v.Y + dy, 1, (isTurned ? "H" : "") + (v.Flip.Contains('V') ? "V" : ""), ""), .8) is { } other) layers.Add(other);
            stage.CanMovePicture = layers.Count > 1 || visual.LayerOf(e) is null;
            stage.Layers = layers;
            stage.InvalidateVisual();
        }

        stage.PictureMoved += (dx, dy, isLast) => { if (isLast) Change(v => v with { X = v.X + dx, Y = v.Y + dy }); else DrawAt(dx, dy); };
        stage.Nudged += (dx, dy) => Change(v => v with { X = v.X + dx, Y = v.Y + dy });
        actions.SelectionChanged += (_, _) => Choose();
        frames.SelectionChanged += (_, _) => { if (!isShowing) Draw(); };
        actions.SelectedIndex = Math.Max(0, choices.FindIndex(a => a == anims.Current));

        var top = Ui.Wrap(Ui.Field("Throw_Anim", actions), Ui.Field("Throw_State", state), Ui.Field("Throw_Release", release), Ui.Field("Throw_Damage", damage), faces);
        var victim = Ui.Wrap(Ui.Field("Throw_Victim", group, number), Ui.Field("Air_Place", x, y), flipX, flipY, Ui.Button("Throw_CopyNext", () =>
        {
            for (var i = At() + 1; i < victims.Count; i++) victims[i] = victims[At()];
            if (At() + 1 < victims.Count) frames.SelectedIndex = At() + 1;
        }, "Throw_CopyNextNote"));
        victim.Margin = new Thickness(0, 6, 0, 0);
        DockPanel.SetDock(top, Dock.Top);
        DockPanel.SetDock(victim, Dock.Bottom);
        DockPanel.SetDock(frames, Dock.Left);
        Ui.Dialog("Aid_Throw", Ui.Fill(new DockPanel { LastChildFill = true }, top, victim, frames, stage), "Throw_Make", () =>
        {
            if (visual.Code.CurrentFile is not { IsReadOnly: false } file || Path.GetExtension(file.Path).ToLowerInvariant() is ".air" or ".def" or ".cmd") { VisualContext.Say("Throw_NeedStates"); return false; }
            if (!int.TryParse(state.Text, out var first) || !int.TryParse(release.Text, out var end) || !int.TryParse(damage.Text, out var life)) return false;
            end = Math.Clamp(end, 1, action.Frames.Count);
            var used = anims.Actions.Select(a => a.Number).ToHashSet();
            var other = first + 2;
            while (used.Contains(other)) other++;
            var lines = action.Frames.Take(end).Select((f, i) => AirBlock.Format(new(victims[i].Group, victims[i].Number, 0, 0, i == end - 1 ? -1 : f.Element.Time, victims[i].Flip, ""))).ToList();
            anims.AddAll([(other, lines, null)], anims.Actions[^1].LastLine);
            view.Active.InsertBlock(States(first, used.Contains(first) ? first : action.Number, action.Number, other, victims.Take(end).ToList(), end, life, faces.IsChecked == true));
            return true;
        }, 820, 600, owner).ShowDialog();
    }

    /// <summary>定型文の「投げ」に、コマごとの位置を入れる。</summary>
    /// <param name="grab">掴みにいく時のアニメ。</param>
    internal static string States(int first, int grab, int hold, int other, List<Victim> victims, int release, int damage, bool isFacing)
    {
        using var reader = new StreamReader(typeof(ThrowTool).Assembly.GetManifestResourceStream("Workbench.App.Templates.txt")!);
        var all = reader.ReadToEnd().Replace("\r", "");
        var text = all.Split("## Throw\n")[1].Split("\n## ")[0].Trim('\n') + "\n";
        var binds = new StringBuilder();
        for (var i = 0; i < victims.Count;)
        {
            // 同じ位置が続く間は、1つにまとめる。
            var next = i + 1;
            while (next < victims.Count && (victims[next].X, victims[next].Y) == (victims[i].X, victims[i].Y)) next++;
            binds.Append($"[State {{n+1}}, Hold]\ntype = TargetBind\ntrigger1 = AnimElemTime({i + 1}) >= 0\n");
            // 離すコマの始まりまで持つ。
            binds.Append($"trigger1 = AnimElemTime({Math.Min(next + 1, release)}) {(next < victims.Count ? "< 0" : "<= 0")}\n");
            binds.Append($"pos = {victims[i].X}, {victims[i].Y}\n\n");
            i = next;
        }
        var from = text.IndexOf("[State {n+1}, Hold]", StringComparison.Ordinal);
        text = text[..from] + binds + text[text.IndexOf("[State {n+1}, Damage]", StringComparison.Ordinal)..];
        text = text.Replace("AnimElem = 4", $"AnimElem = {release}").Replace("value = -80", $"value = -{damage}").Replace("anim = {n}\n", $"anim = {grab}\n").Replace("anim = {n+1}", $"anim = {hold}")
            .Replace("type = ChangeAnim2\ntrigger1 = Time = 0\nvalue = {n+2}", $"type = ChangeAnim2\ntrigger1 = Time = 0\nvalue = {other}");
        if (isFacing) text = text.Replace("p2facing = 1", "p2facing = -1");
        for (var k = 0; k < 4; k++) text = text.Replace(k == 0 ? "{n}" : $"{{n+{k}}}", (first + k).ToString());
        return text;
    }
}
