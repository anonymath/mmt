using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using Workbench.Formats;

namespace Workbench.App.Sprites;

/// <summary>色を変える欄が共有する、選んだ色、見本の絵、編集の操作。パレットの画面とスプライトの画面が、1つずつ持つ。</summary>
public sealed class PaletteSession
{
    private readonly VisualContext _visual;
    private readonly AppSettings _settings;
    private readonly Action _saveSettings;
    private SortedSet<int> _chosen = [1];
    private SpritePalette? _base;
    private readonly bool _followsSprite;
    private static (byte R, byte G, byte B)[] _clipboard = [];
    /// <summary>もう1つの画面の変更でも、続けている変更を切らない。</summary>
    private static bool _isEditing;
    private OpenCharacter? _character;
    private (int Group, int Number) _sample;
    private (SpriteImage Image, bool[] Used)? _used;

    /// <param name="followsSprite">見本の絵を、いつも編集中の絵にする。</param>
    public PaletteSession(VisualContext visual, AppSettings settings, Action saveSettings, bool followsSprite = false)
    {
        (_visual, _settings, _saveSettings, _followsSprite) = (visual, settings, saveSettings, followsSprite);
        if (followsSprite) visual.SpriteSelected += () => { if (!_isEditing) EndShift(); Changed?.Invoke(); };
        visual.Switched += () => { var isNew = FindSample(); EndShift(); Changed?.Invoke(); if (isNew && Array.IndexOf(UsedColors(), true, 1) is > 0 and var first) Choose([first]); };
        visual.SpritesChanged += () => Changed?.Invoke();
        visual.ActChanged += () => { if (!_isEditing) EndShift(); Changed?.Invoke(); };
    }

    public VisualContext Visual => _visual;
    /// <summary>変える相手のACT。null ならSFFの中の色。自分の色を持つ絵はACTの色にならないので、編集中の絵がそうなら、SFFの色を変える。</summary>
    public ActDocument? Act => _visual.Slot?.Act is { } act && (!_followsSprite || Sample is not { } s || _visual.Sprites!.ShowsAct(s)) ? act : null;
    /// <summary>読めないACTを選んでいる時は、知らずにSFFの色を変えないようにする。</summary>
    public bool CanEdit => Act is not null || Sample is { Image.IsTrueColor: false } && (_followsSprite || _visual.Slot is null);
    /// <summary>色を変えると、見た目が変わる絵の数。</summary>
    public int SharedCount => _visual.Sprites is not { } sprites ? 0 : Act is not null ? sprites.ReplacedCount : Sample is { } s ? sprites.Items.Count(x => ReferenceEquals(x.Palette, s.Palette)) : 0;
    /// <summary>見せる色。ACTがなければ、見本の絵の色。</summary>
    public SpritePalette? Colors => Act?.Colors ?? Sample?.Palette;

    /// <summary>色、見本の絵、一覧のどれかが変わった。</summary>
    public event Action? Changed;
    public event Action? SelectionChanged;
    /// <summary>まとめて調整の量が0に戻った。</summary>
    public event Action? ShiftEnded;

    // ---- 見本の絵 ----

    public Sprite? Sample => _followsSprite ? _visual.Sprites?.CurrentSprite : _visual.Sprites?.Find(_sample.Group, _sample.Number);

    /// <summary>キャラを開いた時は、立ちの絵にする。</summary>
    private bool FindSample()
    {
        if (_visual.Sprites is not { } sprites || _visual.Character == _character) return false;
        _character = _visual.Character;
        var stand = _visual.Anims?.Actions.FirstOrDefault(a => a.Number == 0)?.Frames.FirstOrDefault()?.Element;
        _sample = stand is not null && sprites.Find(stand.Group, stand.Number) is not null ? (stand.Group, stand.Number) : sprites.CurrentSprite is { } s ? (s.Group, s.Number) : default;
        return true;
    }

    public void ShowSample(int group, int number)
    {
        if (_visual.Sprites?.Find(group, number) is null) return;
        _sample = (group, number);
        Changed?.Invoke();
    }

    public void StepSample(int by)
    {
        if (_visual.Sprites is not { Items.Count: > 0 } sprites) return;
        var at = Math.Clamp(sprites.IndexOf(_sample.Group, _sample.Number) + by, 0, sprites.Items.Count - 1);
        ShowSample(sprites.Items[at].Group, sprites.Items[at].Number);
    }

    /// <summary>見本の絵が使っている色か。</summary>
    public bool[] UsedColors()
    {
        if (Sample is not { Image.IsBroken: false } sprite) return new bool[256];
        if (_used is { } known && ReferenceEquals(known.Image, sprite.Image)) return known.Used;
        var used = new bool[256];
        foreach (var p in sprite.Image.Pixels()) used[p] = true;
        _used = (sprite.Image, used);
        return used;
    }

    // ---- 色を選ぶ ----

    public SortedSet<int> Chosen => _chosen;
    public int Anchor { get; private set; } = 1;

    public void Choose(IEnumerable<int> colors, int? anchor = null)
    {
        var next = new SortedSet<int>(colors.Where(c => c is >= 0 and < 256));
        if (next.Count == 0) return;
        Anchor = anchor ?? next.Min;
        if (next.SetEquals(_chosen)) return;
        _chosen = next;
        EndShift();
        SelectionChanged?.Invoke();
    }

    public void ChooseTo(int color) => Choose(Enumerable.Range(Math.Min(Anchor, color), Math.Abs(color - Anchor) + 1), Anchor);
    public void Toggle(int color) => Choose(_chosen.Contains(color) ? _chosen.Where(c => c != color) : _chosen.Append(color), color);
    public void Add(int color) { if (!_chosen.Contains(color)) Choose(_chosen.Append(color), Anchor); }

    /// <summary>透明の0番は、まとめて選ぶ時には入れない。</summary>
    public void ChooseAll() => Choose(Enumerable.Range(1, 255));
    public void ChooseUsed() => Choose(UsedColors().Select((isUsed, i) => isUsed && i > 0 ? i : -1).Where(i => i > 0));

    // ---- 色を変える ----

    private void Edit(Func<SpritePalette, SpritePalette> change, string? step = null)
    {
        if (!CanEdit) return;
        if (step is null) EndShift();
        Keep(() =>
        {
            if (Act is { } act) { act.Apply(change(act.Colors), step); return; }
            var (sprites, old) = (_visual.Sprites!, Sample!.Palette);
            var next = change(old);
            if (!next.IsSame(old)) sprites.Recolor(new Dictionary<SpritePalette, SpritePalette> { [old] = old.Changed(next.Rgb) }, step: step, what: new("His_Colors", PaletteEdits.Differences(old, next)));
        });
    }

    private static void Keep(Action change)
    {
        _isEditing = true;
        try { change(); }
        finally { _isEditing = false; }
    }

    /// <summary>選んだ色を、動かし始める前の色から変える。</summary>
    public void Shift(ColorShift shift)
    {
        if (!CanEdit || Colors is not { } now) return;
        var from = _base ??= now;
        Edit(_ => PaletteEdits.Adjust(from, _chosen, shift), "shift");
    }

    /// <summary>今の色を、調整の新しい出発点にする。</summary>
    public void EndShift()
    {
        EndStep();
        if (_base is null) return;
        _base = null;
        ShiftEnded?.Invoke();
    }

    /// <summary>次の変更は、別の1回分にする。</summary>
    public void EndStep() { if (Act is { } act) act.EndStep(); else _visual.Sprites?.EndStep(); }

    public void SetColor((byte R, byte G, byte B) color)
    {
        if (_base is not null) EndShift();
        Edit(p => p.With(_chosen.Select(i => (i, color))), "color");
    }

    public void Blend() => Edit(p => PaletteEdits.Blend(p, [.. _chosen]));
    public void Reverse() => Edit(p => PaletteEdits.Reverse(p, [.. _chosen]));
    public void CopyFrom(SpritePalette other) => Edit(p => p.With(_chosen.Select(i => (i, other.ColorAt(i)))));

    public void Copy() { if (Colors is { } p) _clipboard = [.. _chosen.Select(p.ColorAt)]; }

    /// <summary>1色なら選んだ所すべてに、何色もあれば、選んだ所へ順に入れる。1か所だけ選んでいれば、そこから続けて入れる。</summary>
    public void Paste()
    {
        if (_clipboard.Length == 0 || !CanEdit) return;
        var at = _chosen.Count == 1 && _clipboard.Length > 1 ? Enumerable.Range(_chosen.Min, Math.Min(_clipboard.Length, 256 - _chosen.Min)).ToList() : [.. _chosen];
        Edit(p => p.With(at.Take(_clipboard.Length == 1 ? at.Count : _clipboard.Length).Select((c, i) => (c, _clipboard[_clipboard.Length == 1 ? 0 : i]))));
        Choose(at);
    }

    // ---- 色の場所 ----

    /// <summary>色の場所を動かす時の相手。試合で置き換わる色なら、pal1〜pal12 も同じように動かさないと、色が狂う。</summary>
    private (IReadOnlySet<SpritePalette> Colors, List<ActDocument> Acts, List<Sprite> Sprites)? Scope()
    {
        if (!CanEdit || _visual.Sprites is not { } sprites) return null;
        var isReplaced = Act is not null || sprites.IsReplaced(Sample!) || Sample!.Palette.Place is { IsPlayer: true };
        if (isReplaced && sprites.Palettes is { } table)
        {
            var players = table.Where(p => p.Place!.IsPlayer).ToHashSet();
            return (players, [], [.. sprites.Items.Where(s => players.Contains(s.Palette))]);
        }
        var colors = isReplaced ? sprites.Replaced : new HashSet<SpritePalette> { Sample!.Palette };
        return (colors, isReplaced ? [.. _visual.Character!.Palettes.Select(p => p.Act).OfType<ActDocument>().Distinct()] : [], [.. sprites.Items.Where(s => colors.Contains(s.Palette))]);
    }

    /// <summary>絵の見た目は変えずに、色を別の番号へ移す。</summary>
    private void Rearrange(byte[] map, IEnumerable<int> next)
    {
        if (Scope() is not { } scope) return;
        var images = SpriteEdits.Renumber(scope.Sprites.Select(s => s.Image), map);
        ApplyAll(scope, p => p.Moved(map), s => images.GetValueOrDefault(s.Image, s.Image), "His_ColorPlaces");
        Choose(next);
    }

    private void ApplyAll((IReadOnlySet<SpritePalette> Colors, List<ActDocument> Acts, List<Sprite> Sprites) scope, Func<SpritePalette, SpritePalette> change, Func<Sprite, SpriteImage> image, string what)
    {
        EndShift();
        var made = scope.Colors.ToDictionary(p => p, p => change(p) is var next && next.IsSame(p) ? p : next);
        Keep(() => Turns.Together(_visual.Editable, () =>
        {
            foreach (var act in scope.Acts) act.Apply(change(act.Colors), what: new(what));
            _visual.Sprites!.Recolor(made, image, what: new(what));
        }));
    }

    private int[] Movable => [.. _chosen.Where(c => c > 0)];

    public void MoveTo(int to)
    {
        if (Movable is not { Length: > 0 } chosen) return;
        var map = PaletteEdits.Moving(chosen, to);
        Rearrange(map, chosen.Select(c => (int)map[c]));
    }

    /// <returns>重なるか、はみ出すので、入れ替えられなければ false。</returns>
    public bool SwapWith(int to)
    {
        if (Movable is not { Length: > 0 } chosen || PaletteEdits.Swapping(chosen, to) is not { } map) return false;
        Rearrange(map, chosen.Select(c => (int)map[c]));
        return true;
    }

    /// <summary>同じ色の番号が2つ以上あれば、1つだけを使うようにする。pal1〜pal12 のどれかで違う色になるものは、残す。</summary>
    /// <returns>使わなくなった番号の数。</returns>
    public int MergeSame()
    {
        if (Scope() is not { } scope) return 0;
        var map = PaletteEdits.Merging([.. scope.Colors, .. scope.Acts.Select(a => a.Colors)]);
        var used = SpriteEdits.UsedColors(scope.Sprites.Select(s => s.Image));
        var count = map.Where((to, i) => used[i] && to != i).Count();
        if (count == 0) return 0;
        var images = SpriteEdits.Renumber(scope.Sprites.Select(s => s.Image), map);
        ApplyAll((scope.Colors, [], scope.Sprites), p => p, s => images.GetValueOrDefault(s.Image, s.Image), "His_ColorsMerged");
        return count;
    }

    /// <summary>どの絵も使っていない番号を、黒にする。</summary>
    /// <returns>黒にした番号の数。</returns>
    public int ClearUnused()
    {
        if (Scope() is not { } scope) return 0;
        var used = SpriteEdits.UsedColors(scope.Sprites.Select(s => s.Image));
        var all = scope.Colors.Concat(scope.Acts.Select(a => a.Colors)).ToList();
        var gone = Enumerable.Range(1, 255).Where(i => !used[i] && all.Exists(p => p.ColorAt(i) != default)).ToList();
        if (gone.Count > 0) ApplyAll(scope, p => p.With(gone.Select(i => (i, default((byte, byte, byte))))), s => s.Image, "His_ColorsCleared");
        return gone.Count;
    }

    // ---- 部分の名前 ----

    private static readonly List<PalettePart> NoParts = [];
    public IReadOnlyList<PalettePart> Parts => _visual.Character is { } c && _settings.PaletteParts.FirstOrDefault(p => CodeWorkspace.Same(p.Key, c.DefPath)).Value is { } parts ? parts : NoParts;

    public void NamePart(string name)
    {
        if (_visual.Character is not { } character) return;
        var parts = Parts.Where(p => p.Name != name).Append(new(name, [.. _chosen])).ToList();
        SaveParts(character, parts);
    }

    public void RemovePart(PalettePart part) { if (_visual.Character is { } character) SaveParts(character, [.. Parts.Where(p => p != part)]); }

    private void SaveParts(OpenCharacter character, List<PalettePart> parts)
    {
        var key = _settings.PaletteParts.Keys.FirstOrDefault(k => CodeWorkspace.Same(k, character.DefPath)) ?? character.DefPath;
        if (parts.Count > 0) _settings.PaletteParts[key] = parts; else _settings.PaletteParts.Remove(key);
        _saveSettings();
        Changed?.Invoke();
    }

    // ---- pal1〜pal12 とファイル ----

    /// <summary>空いている番号。</summary>
    private List<int> Free() => _visual.Character is { } c ? [.. Enumerable.Range(1, 12).Where(i => !c.Palettes.Exists(p => p.Number == i))] : [];

    /// <summary>SFF第2版は pal1〜pal12 の色を中に持ち、MUGEN 1.1 はDEFのACTを使わない。</summary>
    private SpriteDocument? Inside => _visual.Sprites is { Palettes: not null } sprites ? sprites : null;

    private void AddInside(SpriteDocument sprites, SpritePalette colors)
    {
        if (Free() is not [var number, ..]) { VisualContext.Say("Pal_Full"); return; }
        sprites.SetPlayers([(number, colors)], new("His_Added", 1, $"pal{number}"));
        _visual.UseAct($"pal{number}");
    }

    /// <summary>今の色を写した、新しいACTを作る。</summary>
    public void Duplicate(FrameworkElement owner)
    {
        if (_visual.Character is not { } character || Colors is not { } colors) return;
        if (Inside is { } sprites) { AddInside(sprites, colors); return; }
        Register(character, colors, _visual.Slot?.File ?? Path.GetFileNameWithoutExtension(_visual.Sprites?.Path ?? character.DefPath) + ".act", owner);
    }

    /// <summary>すでにあるACTを、pal の番号に加える。キャラのフォルダーの外にあれば、写しを作る。</summary>
    public void AddFile(FrameworkElement owner)
    {
        if (_visual.Character is not { } character) return;
        var free = Free();
        if (free.Count == 0) { VisualContext.Say("Pal_Full"); return; }
        var folder = Path.GetDirectoryName(character.DefPath)!;
        var dialog = new OpenFileDialog { Filter = "ACT|*.act", InitialDirectory = folder };
        if (dialog.ShowDialog() != true) return;
        if (Inside is { } sprites) { if (Read(dialog.FileName) is { } read) AddInside(sprites, read); return; }
        var inside = Path.GetRelativePath(folder, dialog.FileName);
        if (Path.IsPathRooted(inside) || inside.StartsWith(".."))
        {
            if (Read(dialog.FileName) is { } colors) Register(character, colors, Path.GetFileName(dialog.FileName), owner);
            return;
        }
        if (!CharacterFiles.IsUsableName(inside)) { VisualContext.Say("Pal_BadName"); return; }
        if (Read(dialog.FileName) is not null && _visual.Code.SetPalettes(character, [(free[0], inside.Replace('\\', '/'))])) _visual.UseAct($"pal{free[0]}");
    }

    private void Register(OpenCharacter character, SpritePalette colors, string like, FrameworkElement owner)
    {
        var free = Free();
        if (free.Count == 0) { VisualContext.Say("Pal_Full"); return; }
        var folder = Path.GetDirectoryName(character.DefPath)!;
        bool IsTaken(string file) => File.Exists(CharacterFiles.PathIn(folder, file)) || character.Palettes.Exists(p => CodeWorkspace.Same(p.File.Replace('/', '\\'), file.Replace('/', '\\')));
        string NameFor(int number)
        {
            var stem = Path.GetFileNameWithoutExtension(like).TrimEnd("0123456789".ToCharArray());
            for (var n = number; ; n++) if (Path.Combine(Path.GetDirectoryName(like) ?? "", $"{stem}{n}.act") is var file && !IsTaken(file)) return file;
        }
        var name = Ui.Id(new TextBox { Width = 230, Text = NameFor(free[0]) }, "PalFileName");
        var slot = Ui.Id(new ComboBox { ItemsSource = free.ConvertAll(i => $"pal{i}"), SelectedIndex = 0, Margin = Ui.Gap }, "PalNumber");
        var auto = name.Text;
        slot.SelectionChanged += (_, _) => { if (name.Text == auto) name.Text = auto = NameFor(free[slot.SelectedIndex]); };
        var note = Ui.Text("Pal_NewNote");
        note.TextWrapping = TextWrapping.Wrap;
        Ui.Dialog("Pal_New", Ui.Stack(Ui.Field("Pal_Number", slot), Ui.Field("Pal_FileName", name), note), "Pal_Make", () =>
        {
            var file = name.Text.Trim();
            if (file.Length > 0 && !file.EndsWith(".act", StringComparison.OrdinalIgnoreCase)) file += ".act";
            if (!CharacterFiles.IsUsableName(file) || CharacterFiles.PathIn(folder, file).Length == 0) { VisualContext.Say("Pal_BadName"); return false; }
            if (IsTaken(file)) { VisualContext.Say("Pal_NameTaken", file); return false; }
            var path = Path.GetFullPath(Path.Combine(folder, file));
            if (!Directory.Exists(Path.GetDirectoryName(path))) { VisualContext.Say("Pal_BadName"); return false; }
            var number = free[slot.SelectedIndex];
            if (!_visual.Code.SetPalettes(character, [(number, file)], ActDocument.Create(path, colors))) return false;
            _visual.UseAct($"pal{number}");
            return true;
        }, 440, 230, owner).ShowDialog();
    }

    /// <summary>DEFから外すだけで、ファイルは残す。</summary>
    public void Remove()
    {
        if (Inside is { } sprites) { if (_visual.Slot is { Number: > 1 and var number }) sprites.SetPlayers([(number, null)], new("His_Removed", 1, $"pal{number}")); }
        else if (_visual.Character is { } character && _visual.Slot is { } slot) _visual.Code.SetPalettes(character, [(slot.Number, null)]);
    }

    /// <summary>隣の番号と入れ替える。隣が空いていれば、そこへ移る。</summary>
    public void Move(int by)
    {
        if (_visual.Character is not { } character || _visual.Slot is not { } slot || slot.Number + by is < 1 or > 12) return;
        var to = slot.Number + by;
        if (Inside is { } sprites)
        {
            // 元の色の1番は、なくせない。
            if (slot.Act is not { } act || sprites.Player(to) is var other && other is null && slot.Number == 1) return;
            sprites.SetPlayers([(to, act.Colors), (slot.Number, other)], new("His_Changed", 1, $"pal{to}"));
            _visual.UseAct($"pal{to}");
            return;
        }
        if (_visual.Code.SetPalettes(character, [(to, slot.File), (slot.Number, character.Palettes.Find(p => p.Number == to)?.File)])) _visual.UseAct($"pal{to}");
    }

    private static SpritePalette? Read(string path)
    {
        try
        {
            if (Path.GetExtension(path).Equals(".act", StringComparison.OrdinalIgnoreCase)) return SpritePalette.FromAct(File.ReadAllBytes(path));
            // 色が256を超える画像には、パレットがない。
            if (ImageFiles.Load(path)[0].Palette is { } palette) return palette;
            VisualContext.Say("Pal_NoColors", Path.GetFileName(path));
        }
        catch (InvalidDataException) { VisualContext.Say("Pal_BadFile", Path.GetFileName(path)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException or FileFormatException) { VisualContext.Say("Code_OpenFailed", path, e.Message); }
        return null;
    }

    /// <summary>ACTか画像の色を、今のパレットに読み込む。</summary>
    public void Import()
    {
        if (!CanEdit) return;
        var dialog = new OpenFileDialog { Filter = $"{Loc.Current["Pal_ColorFiles"]}|*.act;*.pcx;*.png;*.bmp;*.gif" };
        if (dialog.ShowDialog() == true && Read(dialog.FileName) is { } colors) Edit(_ => colors);
    }

    public void Export()
    {
        if (Colors is not { } colors || _visual.Character is not { } character) return;
        var dialog = new SaveFileDialog { Filter = "ACT|*.act", FileName = Act is { Inside: null } file ? file.Name : character.Title + ".act" };
        if (dialog.ShowDialog() != true) return;
        // 開いているACTに重ねて書くと、編集中のものと食い違う。
        if (character.Acts.Exists(a => CodeWorkspace.Same(a.Path, Path.GetFullPath(dialog.FileName)))) { VisualContext.Say("Pal_IsOpen", Path.GetFileName(dialog.FileName)); return; }
        try { SafeFile.Write(dialog.FileName, f => f.Write(colors.ToAct()), _visual.Code.BackupOf(character)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { VisualContext.Say("Code_SaveFailed", dialog.FileName, e.Message); }
    }
}
