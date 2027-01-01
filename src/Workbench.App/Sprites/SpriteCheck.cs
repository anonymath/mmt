using System.Windows;
using System.Windows.Controls;
using Workbench.Formats;

namespace Workbench.App.Sprites;

/// <summary>重複と、使われていない絵の点検。</summary>
internal static class SpriteCheck
{
    /// <summary>点を1つ1バイトで広げた時の大きさ。写しは数えない。</summary>
    private static double Spread(IEnumerable<Sprite> items) => items.Where(s => !s.IsCopy).Sum(s => (s.Image.Width + 3L) / 4 * 4 * s.Image.Height) / 1e6;

    public static async void Show(VisualContext visual, FrameworkElement owner)
    {
        if (visual.Sprites is not { } doc) return;
        var body = new StackPanel();
        body.Children.Add(Ui.Text("Code_Reading"));
        var window = Ui.Dialog("Spr_Check", Ui.Scroll(body), null, null, 580, 500, owner);
        window.Show();
        void Refresh() => Fill(visual, doc, body);
        await Task.Yield();
        var isOpen = true;
        doc.Changed += Refresh;
        window.Closed += (_, _) => { isOpen = false; doc.Changed -= Refresh; };
        if (isOpen) Refresh();
    }

    private static async void Fill(VisualContext visual, SpriteDocument doc, StackPanel body)
    {
        var items = doc.Items;
        visual.Anims?.Refresh();
        var frames = visual.Anims?.Actions.SelectMany(a => a.Frames).Select(f => (f.Element.Group, f.Element.Number)).ToHashSet();
        var (sameNumbers, samePictures, unused, extra, loose, spread) = await Task.Run(() =>
        {
            var seen = new HashSet<(int, int)>();
            var numbers = items.Select((s, i) => (s, i)).Where(x => !seen.Add((x.s.Group, x.s.Number))).Select(x => x.i).ToList();
            // 顔 (9000) と色のもとになる (0,0) はMUGENが、5000番台は相手の投げ (ChangeAnim2) が使う。
            var rest = frames is null ? [] : items.Select((s, i) => (s, i)).Where(x => x.s.Group is not (9000 or >= 5000 and < 6000) && (x.s.Group, x.s.Number) != (0, 0) && !frames.Contains((x.s.Group, x.s.Number))).Select(x => x.i).ToList();
            var wasted = items.Select((s, i) => (s, i)).Where(x => x.s.Waste > 0 || x.s is { IsCopy: false, Image: { IsBroken: false, IsPacked: false } }).Select(x => x.i).ToList();
            return (numbers, SpriteEdits.SamePictures(items), rest, SpriteEdits.ExtraPalettes(items), wasted, Spread(items));
        });
        if (!ReferenceEquals(items, doc.Items)) return; // 調べている間に変わった。次の知らせで調べ直す
        body.Children.Clear();
        Add("Check_SameNumber", "Check_SameNumberNote", sameNumbers, "Check_Renumber", () =>
        {
            var next = items.ToList();
            var used = SpriteEdits.Used(next);
            foreach (var i in sameNumbers) next[i] = next[i] with { Number = SpriteEdits.FreeNumber(used, next[i].Group, next[i].Number) };
            doc.Apply(next);
        });
        Add("Check_SamePicture", "Check_SamePictureNote", samePictures.ConvertAll(p => p.Second), "Check_Merge", () => doc.Apply(SpriteEdits.Merge(items, samePictures)));
        Add("Check_Extra", "Check_ExtraNote", extra, "Check_Share", () => doc.Apply(SpriteEdits.SharePalettes(items, extra)));
        Add("Check_Loose", "Check_LooseNote", loose, "Check_Rebuild", () => doc.Apply(SpriteEdits.Rebuild(items), what: new("His_Rebuilt")));
        Add("Check_Broken", "Check_BrokenNote", [.. Enumerable.Range(0, items.Count).Where(i => items[i].Image is { IsBroken: true, IsTrueColor: false })], null, null);
        Add("Check_Unused", "Check_UnusedNote", unused, null, null);
        var size = Ui.Plain("CheckSpread");
        size.Text = Loc.Current.Format("Check_Spread", spread.ToString("0.0"));
        body.Children.Insert(0, size);

        void Add(string title, string note, List<int> found, string? fixKey, Action? fix)
        {
            var head = Ui.Section(title);
            var count = Ui.Plain(title + "Count");
            count.Text = found.Count == 0 ? Loc.Current["Check_Nothing"] : Loc.Current.Format("Check_Found", found.Count, string.Join("  ", found.Take(12).Select(i => $"{items[i].Group},{items[i].Number}")) + (found.Count > 12 ? " …" : ""));
            var buttons = Ui.Wrap();
            var show = Ui.Button("Check_Show", () => doc.Select(found, found[0]));
            show.IsEnabled = found.Count > 0;
            Ui.Id(show, title + "Show");
            buttons.Children.Add(show);
            if (fixKey is not null)
            {
                var button = Ui.Button(fixKey, fix!);
                button.IsEnabled = found.Count > 0;
                buttons.Children.Add(button);
            }
            var why = Ui.Text(note);
            why.TextWrapping = TextWrapping.Wrap;
            why.Margin = new Thickness(0, 0, 0, 6);
            Ui.Fill(body, head, why, count, buttons);
        }
    }
}

/// <summary>グループの番号を、まとめて変える。</summary>
internal static class Regroup
{
    public static void Show(VisualContext visual, FrameworkElement owner)
    {
        if (visual.Sprites is not { CurrentSprite: { } now } doc) return;
        var (from, to) = (Ui.Id(new NumberBox(), "RegroupFrom"), Ui.Id(new NumberBox(), "RegroupTo"));
        from.Show(now.Group);
        to.Show(now.Group);
        var fixAnims = Ui.Check("Regroup_Anims", visual.Anims is not null, _ => { }, "Regroup_AnimsNote");
        var count = Ui.Plain("RegroupCount");
        void Count() => count.Text = int.TryParse(from.Text, out var g) ? Loc.Current.Format("Regroup_Count", doc.Items.Count(s => s.Group == g), visual.Anims?.Actions.Sum(a => a.Frames.Count(f => f.Element.Group == g)) ?? 0) : "";
        from.TextChanged += (_, _) => Count();
        visual.Anims?.Refresh();
        Count();
        Ui.Dialog("Spr_Regroup", Ui.Stack(Ui.Wrap(Ui.Field("Regroup_From", from), Ui.Field("Regroup_To", to)), count, fixAnims), "Regroup_Do", () =>
        {
            if (!short.TryParse(from.Text, out var a) || !short.TryParse(to.Text, out var b) || a == b) return false;
            var moved = doc.Items.Where(s => s.Group == a).Select(s => s.Number).ToHashSet();
            // 移った先で番号が重なると、後ろの絵は使われなくなる。
            if (doc.Items.Any(s => s.Group == b && moved.Contains(s.Number)) && !App.Ask(new Message("Regroup_Overlap", b))) return false;
            doc.Apply(doc.Items.Select(s => s.Group == a ? s with { Group = b } : s));
            if (fixAnims.IsChecked == true) visual.Anims?.EditAll(e => e.Group == a ? e with { Group = b } : e);
            return true;
        }, 460, 230, owner).ShowDialog();
    }
}
