using System.IO;
using Workbench.Formats;

namespace Workbench.App.Sprites;

/// <summary>編集中のSFF。並びは変わるたびに新しく作り、前のものを取っておく。絵の中身は同じ実体を指すので、場所は取らない。</summary>
public sealed class SpriteDocument : IHistoried, ITurned
{
    private const int MaxSteps = 1000;
    private sealed record State(SpriteFile File, SpriteList Items, int[] Selected, int Current, long Turn = 0);

    private readonly List<State> _undo = [], _redo = [];
    private SpriteFile _file;
    private SpriteList _items, _saved;
    private HashSet<SpritePalette>? _replaced;
    private string? _lastStep;
    private (DateTime, long) _stamp;

    private SpriteDocument(string path, SpriteFile file)
    {
        (Path, _file, _stamp) = (path, file, SafeFile.Stamp(path));
        _items = _saved = file.Sprites;
        Current = _items.Count > 0 ? 0 : -1;
        Selected = Current < 0 ? [] : [0];
        History = new(_items);
    }

    public WorkHistory History { get; }
    public void ReturnTo(HistoryEntry entry) => Return(null, entry.Load() is var made && made is SpriteList list ? list : new((List<Sprite>)made, null), new("His_Returned", entry.TimeText));
    public void ReturnToFile(FileCopy copy)
    {
        var file = SpriteFile.Read(copy.Read());
        Return(file, file.Sprites, new("His_Returned", $"{copy.Time:MM/dd HH:mm}"));
    }

    /// <param name="file">中身と一緒に読んだファイル。null なら、形式の版だけを中身に合わせる。</param>
    private void Return(SpriteFile? file, SpriteList items, Message what)
    {
        if (ReferenceEquals(items, _items)) return;
        file ??= _file.IsNew == items.Palettes is not null ? _file : SpriteFile.Empty(items.Palettes is not null);
        _undo.Add(new(_file, _items, Selected, Current, Turns.Next()));
        _redo.Clear();
        Show(new(file, items, Selected, Current), what);
    }

    private static Message Describe(IReadOnlyList<Sprite> before, IReadOnlyList<Sprite> after) => ListChange.Describe(before, after, s => $"{s.Group},{s.Number}", (a, b) =>
        (a.Group, a.Number) != (b.Group, b.Number) ? "His_Renumbered" : !ReferenceEquals(a.Image, b.Image) ? "His_Image" : (a.AxisX, a.AxisY) != (b.AxisX, b.AxisY) ? "His_Axis" : !a.Palette.IsSame(b.Palette) ? "His_Palette" : "His_Changed");

    /// <summary>大きなファイルもあるので、裏のスレッドから呼ぶ。</summary>
    public static SpriteDocument Load(string path) => new(path, SpriteFile.Read(File.ReadAllBytes(path)));

    public string Path { get; }
    public string Name => System.IO.Path.GetFileName(Path);
    public IReadOnlyList<Sprite> Items => _items;
    /// <summary>SFF第2版の色の表。第1版なら null。</summary>
    public IReadOnlyList<SpritePalette>? Palettes => _items.Palettes;
    /// <summary>SFF第2版の中の、pal1〜pal12 の色。</summary>
    public SpritePalette? Player(int number) => _items.Player(number);
    /// <summary>保存できる形にした並び。</summary>
    public SpriteList Arrange(IReadOnlyList<Sprite> items) => _file.Arrange(items, (items as SpriteList)?.Palettes ?? Palettes);
    /// <summary>作業欄に出している絵。なければ -1。</summary>
    public int Current { get; private set; }
    public Sprite? CurrentSprite => Current >= 0 && Current < _items.Count ? _items[Current] : null;
    /// <summary>編集の相手。小さい順。</summary>
    public int[] Selected { get; private set; }
    public bool IsChanged => !ReferenceEquals(_items, _saved);
    public bool CanUndo => _undo.Count > 0;
    public bool CanRedo => _redo.Count > 0;
    public long? UndoTurn => CanUndo ? _undo[^1].Turn : null;
    public long? RedoTurn => CanRedo ? _redo[^1].Turn : null;
    public bool WillUndo(long turn) => _undo.Exists(s => s.Turn == turn);
    public bool WillRedo(long turn) => _redo.Exists(s => s.Turn == turn);

    /// <summary>並びや値が変わった。</summary>
    public event Action? Changed;
    public event Action? SelectionChanged;
    /// <summary>保存していない変更の有無が変わったかもしれない。</summary>
    public event Action? MarkChanged;

    /// <summary>試合で pal1〜pal12 の色に置き換わる絵か。</summary>
    public bool IsReplaced(Sprite sprite) => Replaced.Contains(sprite.Palette);
    /// <summary>試合で pal1〜pal12 に置き換わる、SFFの中の色。</summary>
    public IReadOnlySet<SpritePalette> Replaced => _replaced ??= [.. SpriteFile.Replaced(_items)];
    /// <summary>pal1〜pal12 の色で見せる絵か。大きい顔は、体の絵に色を貸していても、MUGENはキャラセレクトとVS画面で自分の色で出す (実測)。</summary>
    public bool ShowsAct(Sprite sprite) => (sprite.Group, sprite.Number) != (9000, 1) && IsReplaced(sprite);
    public int ReplacedCount => _items.Count(ShowsAct);

    /// <param name="act">選んでいる pal1〜pal12。null ならSFFの中の色。</param>
    public SpritePalette ColorsOf(Sprite sprite, SpritePalette? act) => act is not null && ShowsAct(sprite) ? act : sprite.Palette;

    public Sprite? Find(int group, int number) => _items.Find(s => s.Group == group && s.Number == number);
    public int IndexOf(int group, int number) => _items.FindIndex(s => s.Group == group && s.Number == number);

    public void Select(IEnumerable<int> selected, int current)
    {
        var next = selected.Where(i => i >= 0 && i < _items.Count).Distinct().Order().ToArray();
        if (current < 0 || current >= _items.Count) current = next.Length > 0 ? next[^1] : _items.Count > 0 ? 0 : -1;
        if (next.Length == 0 && current >= 0) next = [current];
        if (current == Current && next.AsSpan().SequenceEqual(Selected)) return;
        (Selected, Current, _lastStep) = (next, current, null);
        SelectionChanged?.Invoke();
    }

    /// <param name="step">続けて起きた同じ種類の変更 (軸を1ずつ動かすなど) を、1回分としてまとめるための名前。</param>
    public void Apply(IEnumerable<Sprite> items, IEnumerable<int>? selected = null, int? current = null, string? step = null, Message? what = null)
    {
        var list = items as IReadOnlyList<Sprite> ?? items.ToList();
        if (!_file.IsNew && list.Any(s => s.Image.IsTrueColor)) { VisualContext.Say("Spr_TrueColorOld"); return; }
        var next = Arrange(list);
        if (next.Count == _items.Count && next.SequenceEqual(_items, ReferenceEqualityComparer.Instance) && (next.Palettes ?? []).SequenceEqual(Palettes ?? [])) return;
        if (step is null || step != _lastStep)
        {
            _undo.Add(new(_file, _items, Selected, Current, Turns.Next()));
            if (_undo.Count > MaxSteps) _undo.RemoveAt(0);
        }
        _redo.Clear();
        // 続けた変更は1件にまとめ、始める前からの違いを書く。
        Show(new(_file, next, selected?.ToArray() ?? Selected, current ?? Current), what ?? Describe(_undo[^1].Items, next), step is null ? null : $"{step} {_undo.Count}");
        _lastStep = step;
    }

    /// <summary>色を替える。その色を使う絵は、みな一緒に変わる。</summary>
    /// <param name="image">色と一緒に替える絵。</param>
    public void Recolor(IReadOnlyDictionary<SpritePalette, SpritePalette> made, Func<Sprite, SpriteImage>? image = null, string? step = null, Message? what = null) => Apply(new SpriteList(_items.Select(s =>
    {
        if (!made.TryGetValue(s.Palette, out var colors)) return s;
        var drawn = image?.Invoke(s) ?? s.Image;
        return ReferenceEquals(colors, s.Palette) && ReferenceEquals(drawn, s.Image) ? s : s with { Palette = colors, Image = drawn };
    }), Palettes?.Select(p => made.GetValueOrDefault(p, p)).ToList()), step: step, what: what);

    /// <summary>SFF第2版の中の pal1〜pal12 を変える。</summary>
    /// <param name="colors">null なら表から消す。</param>
    public void SetPlayers(IEnumerable<(int Number, SpritePalette? Colors)> colors, Message what, string? step = null)
    {
        var (table, made) = (Palettes!.ToList(), new Dictionary<SpritePalette, SpritePalette>());
        foreach (var (number, next) in colors)
        {
            var old = Player(number);
            if (old is null) { if (next is not null) table.Insert(table.FindLastIndex(p => p.Place!.IsPlayer) + 1, new(next.Rgb, new(PalettePlace.PlayerGroup, number, 256), next.Alpha)); }
            else if (next is null) table.Remove(old);
            else table[table.IndexOf(old)] = made[old] = old.Changed(next.Rgb);
        }
        Apply(new SpriteList(_items.Select(s => made.TryGetValue(s.Palette, out var next) ? s with { Palette = next } : s), table), step: step, what: what);
    }

    /// <summary>選んでいる絵だけを変える。</summary>
    public void Edit(Func<Sprite, Sprite> change, string? step = null)
    {
        var chosen = Selected.ToHashSet();
        Apply(_items.Select((s, i) => chosen.Contains(i) ? change(s) : s), step: step);
    }

    /// <summary>次の変更は、別の1回分にする。</summary>
    public void EndStep() => _lastStep = null;

    public void Undo() => Move(_undo, _redo);
    public void Redo() => Move(_redo, _undo);

    private void Move(List<State> from, List<State> to)
    {
        if (from.Count == 0) return;
        var state = from[^1];
        to.Add(new(_file, _items, Selected, Current, state.Turn));
        from.RemoveAt(from.Count - 1);
        Show(state, new("His_Undo", "", "", ""), "move");
    }

    private void Show(State state, Message what, string? merge = null)
    {
        History.Add(what, state.Items, merge);
        (_file, _items, _replaced, _lastStep) = (state.File, state.Items, null, null);
        Selected = [.. state.Selected.Where(i => i >= 0 && i < _items.Count).Distinct().Order()];
        Current = _items.Count == 0 ? -1 : Math.Clamp(state.Current, 0, _items.Count - 1);
        if (Selected.Length == 0 && Current >= 0) Selected = [Current];
        Changed?.Invoke();
        SelectionChanged?.Invoke();
        MarkChanged?.Invoke();
    }

    public void Save(FileBackup backup)
    {
        SafeFile.Write(Path, file => _file.Write(file, _items), backup);
        (_saved, _stamp, _lastStep) = (_items, SafeFile.Stamp(Path), null);
        History.MarkSaved();
        MarkChanged?.Invoke();
    }

    /// <summary>元のファイルを見分ける値。</summary>
    public string Print => SafeFile.Print(_stamp);

    /// <summary>前に閉じた時の、保存していなかった中身に戻す。</summary>
    /// <param name="print">その時の元のファイル。今と違えば、ほかのソフトが変えたものとして扱う。</param>
    public void Restore(byte[] unsaved, string print)
    {
        if (print != Print) _stamp = default;
        var file = SpriteFile.Read(unsaved);
        Return(file, file.Sprites, new("His_Restored"));
    }

    /// <summary>今の中身を書く作業。裏のスレッドから呼べる。</summary>
    public Action<Stream> Copy() { var (file, items) = (_file, _items); return to => file.Write(to, items); }

    public bool IsChangedOutside() => SafeFile.Stamp(Path) != _stamp;
    public void KeepMine() => _stamp = SafeFile.Stamp(Path);

    /// <summary>ほかのソフトが保存した中身に替える。元に戻すこともできる。</summary>
    public void Reload()
    {
        var file = SpriteFile.Read(File.ReadAllBytes(Path));
        _undo.Add(new(_file, _items, Selected, Current, Turns.Next()));
        _redo.Clear();
        _saved = file.Sprites;
        _stamp = SafeFile.Stamp(Path);
        Show(new(file, _saved, Selected, Current), new("His_Reloaded"));
    }
}
