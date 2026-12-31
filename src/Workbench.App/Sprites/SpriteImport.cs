using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using Workbench.Formats;

namespace Workbench.App.Sprites;

/// <summary>ほかのキャラから、絵とアニメをグループごとに取り込む。</summary>
internal sealed class SpriteImport(VisualContext visual, FrameworkElement owner)
{
    private sealed record Row(int Group, List<Sprite> Sprites)
    {
        public string Name => Group.ToString();
        public string Count => Loc.Current.Format("Import_Count", Sprites.Count);
        public BitmapSource? Picture => Pictures.Of(Sprites[0].Image, Sprites[0].Palette);
        public override string ToString() => Name;
    }

    private enum Clash { Free, Replace, Skip }

    private SpriteFile? _file;
    private List<AirAction> _actions = [];
    private string[] _lines = [];

    public void Start()
    {
        if (visual.Sprites is not { } doc) return;
        var dialog = new OpenFileDialog { Filter = $"{Loc.Current["Code_Filter"]} (*.def)|*.def|SFF|*.sff", Title = Loc.Current["Spr_Import"] };
        if (dialog.ShowDialog() != true) return;
        try { Read(dialog.FileName); }
        catch (SpriteFileException e) { VisualContext.Say(e.Problem == SpriteFileProblem.NewVersion ? "Visual_NewVersion" : "Visual_NotSprites", Path.GetFileName(dialog.FileName)); return; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { VisualContext.Say("Code_OpenFailed", dialog.FileName, e.Message); return; }
        var list = Ui.Id(new ListBox { SelectionMode = SelectionMode.Extended }, "ImportGroups");
        list.ItemsSource = _file!.Sprites.GroupBy(s => s.Group).OrderBy(g => g.Key).Select(g => new Row(g.Key, [.. g])).ToList();
        list.ItemTemplate = Ui.Template(() =>
        {
            var row = new FrameworkElementFactory(typeof(DockPanel));
            row.AppendChild(Ui.PictureCell(nameof(Row.Picture), 44));
            row.AppendChild(Ui.TextCell(nameof(Row.Name), 70, isBold: true));
            row.AppendChild(Ui.TextCell(nameof(Row.Count), brush: "SubFore"));
            return row;
        });
        var unify = Ui.Check("Import_Unify", true, _ => { }, "Import_UnifyNote");
        var withAnims = Ui.Check("Import_Anims", false, _ => { }, "Import_AnimsNote");
        withAnims.IsEnabled = _actions.Count > 0 && visual.Anims is not null;
        var clash = Ui.Combo("ImportClash", ["Import_Free", "Import_Replace", "Import_Skip"], 0);
        var options = Ui.Stack(Ui.Section("Import_Options"), unify, withAnims, Ui.Field("Import_Clash", clash));
        options.Margin = new Thickness(14, 0, 0, 0);
        DockPanel.SetDock(options, Dock.Right);
        Ui.Dialog("Spr_Import", Ui.Fill(new DockPanel(), options, list), "Import_Do", () =>
        {
            var chosen = list.SelectedItems.Cast<Row>().OrderBy(r => r.Group).SelectMany(r => r.Sprites).ToList();
            if (chosen.Count == 0) return false;
            Import(doc, chosen, unify.IsChecked == true, withAnims.IsChecked == true, (Clash)clash.SelectedIndex);
            return true;
        }, 660, 520, owner).ShowDialog();
    }

    private void Read(string path)
    {
        if (Path.GetExtension(path).Equals(".sff", StringComparison.OrdinalIgnoreCase)) { _file = SpriteFile.Read(File.ReadAllBytes(path)); return; }
        var files = new CharacterFiles(path, visual.Code.DataFolder ?? "");
        if (files.Named("sprite") is not { } name || files.Find(name) is not { } sff) throw new FileNotFoundException(Loc.Current.Format("Visual_Missing", "sprite"));
        _file = SpriteFile.Read(File.ReadAllBytes(sff));
        if (files.Named("anim") is not { } anim || files.Find(anim) is null) return;
        _lines = files.Lines(anim);
        _actions = AirFile.Read(_lines);
    }

    private void Import(SpriteDocument doc, List<Sprite> chosen, bool unify, bool withAnims, Clash clash)
    {
        var items = doc.Items.ToList();
        var used = SpriteEdits.Used(items);
        var numbers = new Dictionary<(int, int), (int, int)>();
        var palette = items.FindLast(s => !s.IsCopy)?.Palette;
        // 今のキャラの、立ち絵の色に合わせる。
        var body = doc.Find(0, 0)?.Palette ?? palette;
        var recolor = unify && body is not null ? SpriteEdits.Recolor(body) : s => s;
        List<Sprite> added = [];
        var insert = items.Count;
        if (unify && body is not null && items.FindLastIndex(s => !s.IsCopy && ReferenceEquals(s.Palette, body)) is >= 0 and var last) insert = last + 1;
        List<(int At, Sprite Sprite)> replaced = [];
        foreach (var s in chosen.Select(recolor))
        {
            var key = (s.Group, s.Number);
            if (numbers.ContainsKey(key)) continue; // 取り込み元で重なっている番号は、先のものだけが使われている
            var target = key;
            if (used.Contains(key))
            {
                if (clash == Clash.Skip) { numbers[key] = key; continue; }
                if (clash == Clash.Replace)
                {
                    numbers[key] = key;
                    replaced.Add((items.FindIndex(x => (x.Group, x.Number) == key), s));
                    continue;
                }
                target = (s.Group, SpriteEdits.FreeNumber(used, s.Group, s.Number));
            }
            used.Add(target);
            numbers[key] = target;
            added.Add(s with { Group = target.Item1, Number = target.Item2 });
        }
        foreach (var (at, s) in replaced) items[at] = s;
        items.InsertRange(insert, added);
        var changing = SpriteFile.Replaced(_file!.Sprites).ToHashSet();
        var wanted = chosen.Where(s => changing.Contains(s.Palette)).Select(s => (s.Group, s.Image)).ToHashSet();
        var places = replaced.Select(r => r.At < insert ? r.At : r.At + added.Count).Concat(Enumerable.Range(insert, added.Count));
        if (!ColorWarning.MayPlace(visual, items, places, i => wanted.Contains((items[i].Group, items[i].Image)))) return;
        doc.Apply(items, added.Count > 0 ? Enumerable.Range(insert, added.Count) : replaced.Select(r => r.At), added.Count > 0 ? insert : replaced.Count > 0 ? replaced[0].At : null);
        var anims = withAnims ? ImportAnims(numbers, clash) : 0;
        VisualContext.Say("Import_Result", added.Count, replaced.Count, anims);
    }

    /// <summary>取り込んだ絵を使うアニメを、番号を合わせて最後に足す。</summary>
    private int ImportAnims(Dictionary<(int, int), (int, int)> numbers, Clash clash)
    {
        if (visual.Anims is not { } anims) return 0;
        anims.Refresh();
        var used = anims.Actions.Select(a => a.Number).ToHashSet();
        List<(int, IEnumerable<string>, string?)> added = [];
        foreach (var action in _actions.Where(a => !a.IsIgnored && a.Frames.Any(f => numbers.ContainsKey((f.Element.Group, f.Element.Number)))))
        {
            var number = action.Number;
            if (used.Contains(number))
            {
                if (clash == Clash.Skip) continue;
                if (clash == Clash.Replace) { if (anims.SelectNumber(number)) anims.Remove(); }
                else while (used.Contains(number)) number++;
            }
            used.Add(number);
            var block = new AirBlock(_lines[(action.Line - 1)..action.LastLine]);
            for (var i = 0; i < action.Frames.Count; i++)
                if (numbers.TryGetValue((action.Frames[i].Element.Group, action.Frames[i].Element.Number), out var to)) block.Set(i, action.Frames[i].Element with { Group = to.Item1, Number = to.Item2 });
            added.Add((number, block.Lines()[1..], action.Name));
        }
        anims.AddAll(added, anims.Actions.Count > 0 ? anims.Actions[^1].LastLine : anims.File.Document.LineCount);
        return added.Count;
    }
}
