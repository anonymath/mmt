using System.IO;
using System.Windows;
using Microsoft.Win32;
using Workbench.Formats;

namespace Workbench.App.Sprites;

/// <summary>絵の一覧への操作。メニュー、キー、ボタンのどれからも、ここを呼ぶ。</summary>
public sealed class SpriteCommands(VisualContext visual)
{
    private SpriteDocument? Doc => visual.Sprites;

    // ---- 選ぶ ----

    public void SelectAll() => Select((_, _) => true);
    public void SelectGroup() { if (Doc?.CurrentSprite is { } now) Select((s, _) => s.Group == now.Group); }
    /// <summary>同じ色を使っている、ひと続きの絵。</summary>
    public void SelectShared() { if (Doc?.CurrentSprite is { } now) Select((s, _) => ReferenceEquals(s.Palette, now.Palette)); }
    /// <summary>自分の色を持つ、次の絵。色の組の始まりへ移る時に使う。</summary>
    public void NextOwn()
    {
        if (Doc is not { Items.Count: > 0 } d) return;
        for (var k = 1; k <= d.Items.Count; k++)
            if ((d.Current + k) % d.Items.Count is var i && d.Items[i] is { IsShared: false, IsCopy: false }) { d.Select([i], i); return; }
    }
    public void SelectSame() { if (Doc?.CurrentSprite is { } now) Select((s, _) => ReferenceEquals(s.Image, now.Image)); }
    private void Select(Func<Sprite, int, bool> which) { if (Doc is { } d) d.Select(d.Items.Select((s, i) => (s, i)).Where(x => which(x.s, x.i)).Select(x => x.i), d.Current); }

    /// <summary>200 か 5000,1。今より後ろを探し、なければ初めから探す。</summary>
    public bool Jump(string text)
    {
        if (Doc is not { } d) return false;
        var parts = text.Split([',', ' ', '-'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length is 0 or > 2 || !int.TryParse(parts[0], out var group)) return false;
        int? number = parts.Length == 2 && int.TryParse(parts[1], out var n) ? n : null;
        for (var k = 1; k <= d.Items.Count; k++)
        {
            var i = (d.Current + k) % d.Items.Count;
            if (d.Items[i].Group != group || (number is { } x && d.Items[i].Number != x)) continue;
            d.Select([i], i);
            return true;
        }
        return false;
    }

    // ---- 切り貼り ----

    public void Copy()
    {
        if (Doc is not { } d || d.Selected.Length == 0) return;
        visual.Clipboard.Clear();
        visual.Clipboard.AddRange(d.Selected.Select(i => d.Items[i]));
        visual.Clipboard.Capacity = visual.Clipboard.Count;
    }

    public void Cut() { Copy(); Delete(); }

    public void Delete()
    {
        if (Doc is not { } d || d.Selected.Length == 0) return;
        var chosen = d.Selected.ToHashSet();
        var next = Math.Clamp(d.Selected[0], 0, Math.Max(0, d.Items.Count - chosen.Count - 1));
        d.Apply(d.Items.Where((_, i) => !chosen.Contains(i)), [next], next);
    }

    /// <summary>選んでいる絵の下に入れる。</summary>
    public void Paste()
    {
        if (Doc is not { } d || visual.Clipboard.Count == 0) return;
        var copied = visual.Clipboard.ToList();
        Insert(d.Selected.Length == 0 ? d.Items.Count : d.Selected[^1] + 1, copied, k => d.IsReplaced(copied[k]));
    }

    /// <summary>選んでいる絵から順に置き換える。</summary>
    /// <param name="isImageOnly">グループ、番号、軸は残す。</param>
    public void PasteOver(bool isImageOnly)
    {
        if (Doc is not { } d || visual.Clipboard.Count == 0 || d.Selected.Length == 0) return;
        var items = d.Items.ToList();
        // 1枚だけ選んでいれば、そこから下へ順に。
        var targets = d.Selected.Length > 1 ? d.Selected : [.. Enumerable.Range(d.Selected[0], visual.Clipboard.Count).Where(i => i < items.Count)];
        for (var k = 0; k < targets.Length; k++)
        {
            var (old, made) = (items[targets[k]], visual.Clipboard[k % visual.Clipboard.Count]);
            items[targets[k]] = isImageOnly ? made with { Group = old.Group, Number = old.Number, AxisX = old.AxisX, AxisY = old.AxisY } : made;
        }
        if (ColorWarning.MayPlace(visual, items, targets, i => d.IsReplaced(d.Items[i]))) d.Apply(items, targets, targets[0]);
    }

    /// <summary>コピーした最初の絵の色を、選んだ絵に持たせる。点の番号は変えない。</summary>
    public void PasteColors()
    {
        if (Doc is not { Selected.Length: > 0 } d || visual.Clipboard.Count == 0 || visual.Clipboard[0].Image.IsTrueColor) return;
        var (colors, first) = (visual.Clipboard[0].Palette.Copy(), d.Selected[0]);
        var chosen = d.Selected.ToHashSet();
        d.Apply(d.Items.Select((s, i) => chosen.Contains(i) ? s with { Palette = colors, IsShared = i != first, IsCopy = false } : s));
    }

    /// <param name="follows">試合で pal1〜pal12 の色に替わるはずのもの。</param>
    /// <param name="reduced">近い色に置き換えた画像の数。</param>
    private void Insert(int at, IReadOnlyList<Sprite> added, Func<int, bool> follows, int reduced = 0)
    {
        if (Doc is not { } d) return;
        var items = d.Items.ToList();
        items.InsertRange(at, added);
        if (ColorWarning.MayPlace(visual, items, Enumerable.Range(at, added.Count), i => follows(i - at), reduced)) d.Apply(items, Enumerable.Range(at, added.Count), at);
    }

    // ---- 画像ファイル ----

    private static string[] Choose()
    {
        var dialog = new OpenFileDialog { Multiselect = true, Filter = $"{Loc.Current["Spr_Pictures"]}|{ImageFiles.Filter}" };
        return dialog.ShowDialog() == true ? [.. dialog.FileNames.Order(StringComparer.OrdinalIgnoreCase)] : [];
    }

    public void AddLast() { if (Doc is { } d) Add(Choose(), d.Items.Count); }
    public void AddHere() { if (Doc is { } d) Add(Choose(), d.Selected.Length == 0 ? d.Items.Count : d.Selected[^1] + 1); }
    public void ReplaceSelected() { if (Doc is { Selected.Length: > 0 } d) Replace(Choose(), d.Selected); }

    /// <summary>今のグループの絵を、選んだ画像で上から順に置き換える。余った画像はグループの後ろに足す。</summary>
    public void ReplaceGroup()
    {
        if (Doc?.CurrentSprite is not { } now) return;
        var targets = Doc.Items.Select((s, i) => (s, i)).Where(x => x.s.Group == now.Group).Select(x => x.i).ToArray();
        Replace(Choose(), targets, addRest: true);
    }

    private static List<(LoadedPicture Picture, string Path)> Load(IEnumerable<string> paths)
    {
        List<(LoadedPicture, string)> loaded = [];
        List<string> failed = [];
        foreach (var path in paths)
            try { loaded.AddRange(ImageFiles.Load(path).Select(p => (p, path))); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException or FileFormatException or InvalidDataException or OverflowException or ArgumentException or System.Runtime.InteropServices.COMException) { failed.Add(Path.GetFileName(path)); }
        if (failed.Count > 0) VisualContext.Say("Spr_LoadFailed", string.Join(", ", failed));
        return loaded;
    }

    /// <summary>入れる場所の前の絵と同じ色なら共有する。色数の多い絵は、前の絵のパレットに合わせる。</summary>
    private static List<(SpriteImage Image, SpritePalette Palette, bool IsShared, bool IsReduced)> Colored(List<(LoadedPicture Picture, string Path)> loaded, SpritePalette? before)
    {
        List<(SpriteImage, SpritePalette, bool, bool)> result = [];
        foreach (var (p, _) in loaded)
        {
            if (p.Colors is { } colors)
            {
                var isNew = before is null;
                before ??= p.Palette ?? ImageFiles.Reduce(loaded.Select(l => l.Picture))!;
                var indexes = ImageFiles.Fit(colors, before);
                result.Add((SpriteImage.Create(indexes, p.Width, p.Height), before, !isNew, !ImageFiles.IsSame(colors, indexes, before)));
            }
            else
            {
                var isSame = before is not null && p.Palette!.IsSame(before);
                if (!isSame) before = p.Palette!;
                result.Add((SpriteImage.Create(p.Indexes, p.Width, p.Height), before!, isSame, false));
            }
        }
        return result;
    }

    private static SpritePalette? ColorsOf(Sprite sprite) => sprite.Image.IsTrueColor ? null : sprite.Palette;

    public void Add(IReadOnlyList<string> paths, int at)
    {
        if (Doc is not { } d || paths.Count == 0) return;
        var loaded = Load(paths);
        if (loaded.Count == 0) return;
        var near = at > 0 ? d.Items[at - 1] : null;
        var used = SpriteEdits.Used(d.Items);
        var (group, next) = (near?.Group ?? 0, near is null ? 0 : near.Number + 1);
        List<Sprite> made = [];
        var colored = Colored(loaded, near is null ? null : ColorsOf(near));
        foreach (var ((image, palette, isShared, _), (_, path)) in colored.Zip(loaded))
        {
            var named = ImageFiles.NumberOf(path) is { } g && !used.Contains(g) ? g : ((int, int)?)null;
            if (named is { } chosen) used.Add(chosen);
            else { next = SpriteEdits.FreeNumber(used, group, next); chosen = (group, next); }
            made.Add(new() { Group = chosen.Item1, Number = chosen.Item2, AxisX = image.Width / 2, AxisY = image.Height, Image = image, Palette = palette, IsShared = isShared });
        }
        // 体の絵の後ろに足すものは、体と同じ色替えを受けるつもりのことが多い。
        Insert(at, made, _ => near is not null && d.IsReplaced(near), colored.Count(c => c.IsReduced));
    }

    /// <summary>番号と軸は残し、絵だけを替える。</summary>
    public void Replace(IReadOnlyList<string> paths, int[] targets, bool addRest = false)
    {
        if (Doc is not { } d || paths.Count == 0 || targets.Length == 0) return;
        var loaded = Load(paths);
        if (loaded.Count == 0) return;
        var items = d.Items.ToList();
        // SFF第2版の絵は、並びに関係なく色の番号を持つ。
        var made = Colored(loaded, d.Palettes is not null || items[targets[0]].IsShared ? ColorsOf(items[targets[0]]) : targets[0] > 0 ? items[targets[0] - 1].Palette : null);
        for (var k = 0; k < Math.Min(targets.Length, made.Count); k++)
            items[targets[k]] = items[targets[k]] with { Image = made[k].Image, Palette = made[k].Palette, IsShared = made[k].IsShared, IsCopy = false };
        var last = targets[^1];
        if (addRest && made.Count > targets.Length)
        {
            var used = SpriteEdits.Used(items);
            var (group, number) = (items[last].Group, items[last].Number);
            foreach (var (image, palette, isShared, _) in made.Skip(targets.Length))
            {
                number = SpriteEdits.FreeNumber(used, group, number);
                items.Insert(++last, new() { Group = group, Number = number, AxisX = image.Width / 2, AxisY = image.Height, Image = image, Palette = palette, IsShared = isShared });
            }
        }
        var follows = d.IsReplaced(d.Items[targets[0]]);
        var placed = targets.Take(made.Count).Concat(Enumerable.Range(targets[^1] + 1, last - targets[^1]));
        if (ColorWarning.MayPlace(visual, items, placed, i => i < d.Items.Count && targets.Contains(i) ? d.IsReplaced(d.Items[i]) : follows, made.Take(addRest ? made.Count : targets.Length).Count(m => m.IsReduced))) d.Apply(items, targets, targets[0]);
    }

    /// <param name="isSameSize">軸の場所と大きさをそろえる。</param>
    public void Export(bool isSameSize = false)
    {
        if (Doc is not { Selected.Length: > 0 } d) return;
        var chosen = d.Selected.Select(i => d.Items[i]).Where(s => !s.Image.IsBroken || !isSameSize && s.Image.Png is not null).ToList();
        if (chosen.Count == 0) { VisualContext.Say("Spr_NothingToExport"); return; }
        var colors = chosen.ConvertAll(visual.ColorsOf);
        if (isSameSize)
        {
            if (SpriteEdits.SameSize(chosen) is not { } framed) { VisualContext.Say("Spr_TooBig"); return; }
            chosen = framed;
        }
        var first = d.Items[d.Selected[0]];
        var dialog = new SaveFileDialog { FileName = $"{first.Group}-{first.Number}", Filter = "PNG|*.png|BMP|*.bmp|PCX|*.pcx|GIF|*.gif", OverwritePrompt = d.Selected.Length == 1 };
        if (d.Selected.Length > 1) dialog.Title = Loc.Current.Format("Spr_ExportMany", d.Selected.Length);
        if (dialog.ShowDialog() != true) return;
        var (folder, extension) = (Path.GetDirectoryName(dialog.FileName)!, Path.GetExtension(dialog.FileName));
        // 同じ番号の絵が2枚あっても、上書きしないようにする。
        var files = new Dictionary<string, (Sprite Sprite, SpritePalette Colors)>(StringComparer.OrdinalIgnoreCase);
        foreach (var (s, own) in chosen.Zip(colors))
        {
            var name = $"{s.Group}-{s.Number}";
            for (var k = 2; files.ContainsKey(name); k++) name = $"{s.Group}-{s.Number} ({k})";
            files[name] = (s, own);
        }
        try
        {
            if (d.Selected.Length == 1) { foreach (var (s, own) in files.Values) ImageFiles.Save(dialog.FileName, s, own); return; }
            var there = files.Keys.Count(n => File.Exists(Path.Combine(folder, n + extension)));
            if (there > 0 && !App.Ask(new Message("Spr_ExportOver", there))) return;
            foreach (var (name, (s, own)) in files) ImageFiles.Save(Path.Combine(folder, name + extension), s, own);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { VisualContext.Say("Code_SaveFailed", folder, e.Message); }
    }

    public void ExportTable()
    {
        if (Doc is not { Items.Count: > 0 } d) return;
        var dialog = new SaveFileDialog { FileName = Path.GetFileNameWithoutExtension(d.Name), Filter = "CSV|*.csv", Title = Loc.Current["Spr_ExportTableNote"] };
        if (dialog.ShowDialog() != true) return;
        var there = SpriteTable.Files(d.Items).Count(n => File.Exists(Path.Combine(Path.GetDirectoryName(dialog.FileName)!, n)));
        if (there > 0 && !App.Ask(new Message("Spr_ExportOver", there))) return;
        Slowly(() => { SpriteTable.Write(dialog.FileName, d.Items); return true; }, dialog.FileName, "Code_SaveFailed");
    }

    public void BuildFromTable()
    {
        var dialog = new OpenFileDialog { Filter = "CSV|*.csv" };
        if (dialog.ShowDialog() == true) Build(dialog.FileName);
    }

    /// <summary>今のSFFの絵を、表のとおりに並べたものへ替える。元に戻せる。</summary>
    public void Build(string path)
    {
        if (Doc is not { } d) return;
        var read = Slowly(() => SpriteTable.Read(path), path, "Code_OpenFailed");
        if (read.Sprites is null) return;
        if (read.Problem is { } problem) App.ShowProblem(problem);
        else d.Apply(d.Palettes is null ? read.Sprites : SpriteTable.Placed(read.Sprites, d), [0], 0);
    }

    private static T? Slowly<T>(Func<T> work, string path, string failed)
    {
        // shortcut: 終わるまで画面が止まる。何千枚もあるSFFで待たされるなら、裏で動かして進み具合を出す。
        System.Windows.Input.Mouse.OverrideCursor = System.Windows.Input.Cursors.Wait;
        try { return work(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { System.Windows.Input.Mouse.OverrideCursor = null; VisualContext.Say(failed, path, e.Message); return default; }
        finally { System.Windows.Input.Mouse.OverrideCursor = null; }
    }

    // ---- 絵を変える ----

    public void Rotate(bool isRight) { if (Doc is { } d) d.Edit(SpriteEdits.Rotate(isRight, SpriteEdits.HasWholeCopies(d.Items, d.Selected))); }

    /// <returns>変えたか。</returns>
    public bool Pad(int left, int top, int right, int bottom)
    {
        if (Doc is not { } d || (left | top | right | bottom) == 0) return false;
        if (!Fits(s => (s.Width + (long)left + right, s.Height + (long)top + bottom))) return false;
        d.Edit(SpriteEdits.Pad(left, top, right, bottom, SpriteEdits.HasWholeCopies(d.Items, d.Selected)));
        return true;
    }

    /// <returns>変えたか。</returns>
    public bool Resize(double across, double down)
    {
        if (Doc is not { } d || (across, down) == (1, 1) || !Fits(s => SpriteEdits.SizeOf(s, across, down))) return false;
        d.Edit(SpriteEdits.Resize(across, down, SpriteEdits.HasWholeCopies(d.Items, d.Selected)));
        return true;
    }

    private bool Fits(Func<SpriteImage, (long Width, long Height)> size)
    {
        if (Doc!.Selected.Select(i => Doc.Items[i]).FirstOrDefault(s => !s.Image.IsBroken && size(s.Image) is var (w, h) && !SpriteEdits.Fits(w, h)) is not { } big) return true;
        VisualContext.Say("Angle_TooBig", $"{big.Group}, {big.Number}");
        return false;
    }

    public void Flip(bool isVertical) { if (Doc is { } d) d.Edit(SpriteEdits.Flip(isVertical, SpriteEdits.HasWholeCopies(d.Items, d.Selected))); }
    public void Crop() { if (Doc is { } d) d.Edit(SpriteEdits.Crop(SpriteEdits.HasWholeCopies(d.Items, d.Selected))); }

    public void MoveAxis(int dx, int dy) { if (dx != 0 || dy != 0) Doc?.Edit(s => s with { AxisX = Short(s.AxisX + dx), AxisY = Short(s.AxisY + dy) }, "axis"); }

    /// <param name="across">0 左、1 中、2 右。</param>
    /// <param name="down">0 上、1 中、2 下。</param>
    public void PlaceAxis(int across, int down) => Doc?.Edit(s => s with { AxisX = s.Image.Width * across / 2, AxisY = s.Image.Height * down / 2 });

    public static int Short(int value) => Math.Clamp(value, short.MinValue, short.MaxValue);

    /// <summary>描いた絵に替える。</summary>
    /// <param name="withCopies">同じ絵を指すものも、一緒に替える。</param>
    public void Paint(byte[] pixels, bool withCopies)
    {
        if (Doc is not { CurrentSprite: { } now } d) return;
        var image = SpriteImage.Create(pixels, now.Image.Width, now.Image.Height);
        d.Apply(d.Items.Select((s, i) => i == d.Current ? s with { Image = image, IsCopy = s.IsCopy && withCopies, IsShared = s.IsShared || s.IsCopy && !withCopies }
            : withCopies && ReferenceEquals(s.Image, now.Image) ? s with { Image = image } : s));
    }

    /// <summary>AngleDraw で見えている形を、選んだ絵の1枚ずつから作る。</summary>
    /// <param name="isNew">同じグループの空いている番号に足す。違えば、今の絵を置き換える。</param>
    public void Turn(AngleLook look, bool isNew)
    {
        if (Doc is not { Selected.Length: > 0 } d || !look.IsOn) return;
        var made = new Dictionary<(SpriteImage, int, int), (SpriteImage Image, int AxisX, int AxisY)>();
        foreach (var s in d.Selected.Select(i => d.Items[i]).Where(s => !s.Image.IsBroken))
        {
            if (made.ContainsKey((s.Image, s.AxisX, s.AxisY))) continue;
            if (SpriteEdits.Turn(s, look) is not { } turned) { VisualContext.Say("Angle_TooBig", $"{s.Group}, {s.Number}"); return; }
            made[(s.Image, s.AxisX, s.AxisY)] = turned;
        }
        if (made.Count == 0) return;
        look.Reset();
        if (!isNew)
        {
            var isWhole = SpriteEdits.HasWholeCopies(d.Items, d.Selected);
            d.Edit(s => made.TryGetValue((s.Image, s.AxisX, s.AxisY), out var t) ? s with { Image = t.Image, AxisX = Short(t.AxisX), AxisY = Short(t.AxisY), IsCopy = s.IsCopy && isWhole, IsShared = s.IsShared || s.IsCopy && !isWhole } : s);
            return;
        }
        var used = SpriteEdits.Used(d.Items);
        var added = new Dictionary<int, List<Sprite>>();
        foreach (var i in d.Selected)
        {
            var s = d.Items[i];
            if (!made.TryGetValue((s.Image, s.AxisX, s.AxisY), out var t)) continue;
            // 共有の並びから外れると pal1〜pal12 の色にならないので、同じ色を持つ絵のすぐ後ろに入れる。
            var after = i;
            while (after > 0 && (d.Items[after].IsCopy || !ReferenceEquals(d.Items[after].Palette, s.Palette))) after--;
            if (!ReferenceEquals(d.Items[after].Palette, s.Palette)) after = i;
            if (!added.TryGetValue(after, out var list)) added[after] = list = [];
            list.Add(new() { Group = s.Group, Number = SpriteEdits.FreeNumber(used, s.Group, s.Number), AxisX = Short(t.AxisX), AxisY = Short(t.AxisY), Image = t.Image, Palette = s.Palette, IsShared = true });
        }
        List<Sprite> items = [];
        List<int> places = [];
        for (var i = 0; i < d.Items.Count; i++)
        {
            items.Add(d.Items[i]);
            foreach (var s in added.GetValueOrDefault(i) ?? []) { places.Add(items.Count); items.Add(s); }
        }
        d.Apply(items, places, places[0]);
    }

    // ---- 並び ----

    public void Sort() { if (Doc is { } d) { var now = d.CurrentSprite; var sorted = d.Items.OrderBy(s => s.Group).ThenBy(s => s.Number).ToList(); var at = now is null ? 0 : sorted.IndexOf(now); d.Apply(sorted, [at], at); } }

    /// <summary>選んだ絵の場所の中だけで、番号順に並べる。</summary>
    /// <param name="isNumberOnly">絵は動かさず、番号だけを並べ替える。</param>
    public void SortChosen(bool isNumberOnly)
    {
        if (Doc is not { Selected.Length: > 1 } d) return;
        var items = d.Items.ToList();
        foreach (var (at, s) in d.Selected.Zip(d.Selected.Select(i => items[i]).OrderBy(s => s.Group).ThenBy(s => s.Number).ToList())) items[at] = isNumberOnly ? items[at] with { Group = s.Group, Number = s.Number } : s;
        d.Apply(items);
    }

    /// <summary>選んだ絵の番号を、先頭の番号から順に付け直す。</summary>
    public void NumberFrom(int first)
    {
        if (Doc is not { } d) return;
        var items = d.Items.ToList();
        foreach (var i in d.Selected) items[i] = items[i] with { Number = Short(first++) };
        d.Apply(items);
    }

    // ---- 色 ----

    private SpritePalette? Before()
    {
        if (Doc is not { Selected.Length: > 0 } d) return null;
        for (var i = d.Selected[0] - 1; i >= 0; i--) if (d.Items[i] is { IsCopy: false, Image.IsTrueColor: false } s) return s.Palette;
        return null;
    }

    /// <summary>番号はそのままで、前の絵の色を使う。</summary>
    public void Share()
    {
        if (Before() is { } palette) Doc!.Edit(s => s with { Palette = palette, IsShared = true });
        else VisualContext.Say("Spr_NothingBefore");
    }

    /// <summary>見た目ができるだけ変わらないように、前の絵の色に置き換える。</summary>
    public void Unify()
    {
        if (Before() is { } palette) Doc!.Edit(SpriteEdits.Recolor(palette));
        else VisualContext.Say("Spr_NothingBefore");
    }

    /// <summary>試合の色替えを受けない、自分だけの色にする。</summary>
    public void MakeOwn()
    {
        if (Doc is not { } d) return;
        // 元が同じ色だった絵どうしは、新しい色を共有する。
        var items = d.Items.ToList();
        SpritePalette? from = null, to = null;
        foreach (var i in d.Selected)
        {
            var s = items[i];
            if (s.IsCopy) continue;
            var isNext = to is not null && ReferenceEquals(from, s.Palette);
            if (!isNext) (from, to) = (s.Palette, s.Palette.Copy());
            items[i] = s with { Palette = to!, IsShared = isNext };
        }
        d.Apply(items);
    }

    public void SaveAct()
    {
        if (Doc?.CurrentSprite is not { } now) return;
        var dialog = new SaveFileDialog { Filter = "ACT|*.act", FileName = Doc.Name[..^4] };
        if (dialog.ShowDialog() != true) return;
        try { SafeFile.Write(dialog.FileName, f => f.Write(visual.ColorsOf(now).ToAct()), visual.Code.BackupOf(visual.Character!)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { VisualContext.Say("Code_SaveFailed", dialog.FileName, e.Message); }
    }

    /// <summary>今の絵と、同じ色を共有している絵すべての色を、ACTの色に替える。</summary>
    public void LoadAct()
    {
        if (Doc?.CurrentSprite is not { Image.IsTrueColor: false } now) return;
        var dialog = new OpenFileDialog { Filter = "ACT|*.act" };
        if (dialog.ShowDialog() != true) return;
        try
        {
            var colors = SpritePalette.FromAct(File.ReadAllBytes(dialog.FileName));
            Doc.Recolor(new Dictionary<SpritePalette, SpritePalette> { [now.Palette] = now.Palette.Changed(colors.Rgb) });
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException) { VisualContext.Say("Code_OpenFailed", dialog.FileName, e.Message); }
    }

    // ---- アニメ ----

    /// <summary>選んだ絵を、今のアニメの選んだコマの下に足す。</summary>
    public void AddToAnim()
    {
        if (Doc is not { Selected.Length: > 0 } d || visual.Anims is not { Current: not null } anims) return;
        var chosen = d.Selected.Select(i => d.Items[i]).ToList();
        var count = anims.Current!.Frames.Count;
        var at = count == 0 ? 0 : anims.Selected[^1] + 1;
        var like = anims.Frame?.Element;
        anims.Edit(block =>
        {
            for (var k = 0; k < chosen.Count; k++)
                block.Insert(at + k, new(chosen[k].Group, chosen[k].Number, like?.X ?? 0, like?.Y ?? 0, like is { Time: > 0 } ? like.Time : 5, like?.Flip ?? "", like?.Blend ?? ""), at + k > 0 ? at + k - 1 : null);
        }, at, Enumerable.Range(at, chosen.Count));
    }
}
