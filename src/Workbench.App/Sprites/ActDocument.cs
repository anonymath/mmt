using System.IO;
using Workbench.Formats;

namespace Workbench.App.Sprites;

/// <summary>編集中のACT1つ。pal1〜pal12 のいくつかが同じファイルを指す時は、同じ実体を使う。</summary>
public sealed class ActDocument : IHistoried, ITurned
{
    private readonly int _number;
    private SpritePalette _colors;
    private const int MaxSteps = 1000;
    private readonly List<(SpritePalette Colors, long Turn)> _undo = [], _redo = [];
    private SpritePalette? _saved;
    private byte[] _tail = [];
    private string? _lastStep;
    private (DateTime, long) _stamp;

    private ActDocument(string path, SpritePalette colors) => (Path, _colors, History) = (path, colors, new(colors));

    /// <summary>SFF第2版の中の pal1〜pal12。変更も、元に戻すのも、保存も、SFFの方がする。</summary>
    public ActDocument(SpriteDocument inside, int number) : this(inside.Path, SpritePalette.Black) => (Inside, _number) = (inside, number);

    public SpriteDocument? Inside { get; }

    public WorkHistory History { get; private set; }
    public void ReturnTo(HistoryEntry entry) => Apply((SpritePalette)entry.Load(), what: new("His_Returned", entry.TimeText));
    public void ReturnToFile(FileCopy copy) => Apply(SpritePalette.FromAct(copy.Read()), what: new("His_Returned", $"{copy.Time:MM/dd HH:mm}"));

    private static Message Describe(SpritePalette before, SpritePalette after) =>
        new("His_Colors", PaletteEdits.Differences(before, after));

    public static ActDocument Load(string path)
    {
        var act = new ActDocument(path, SpritePalette.Black);
        act.Read();
        act.History = new(act.Colors);
        return act;
    }

    /// <summary>保存するまで、ファイルは作らない。</summary>
    public static ActDocument Create(string path, SpritePalette colors) => new(path, colors);

    public string Path { get; }
    public string Name => Inside is null ? System.IO.Path.GetFileName(Path) : $"{PalettePlace.PlayerGroup},{_number}";
    public SpritePalette Colors { get => Inside?.Player(_number) ?? _colors; private set => _colors = value; }
    /// <summary>まだファイルがない。</summary>
    public bool IsNew => Inside is null && _saved is null;
    public bool IsChanged => Inside is null && (_saved is null || !_saved.IsSame(Colors));
    public bool CanUndo => _undo.Count > 0;
    public long? UndoTurn => _undo.Count > 0 ? _undo[^1].Turn : null;
    public long? RedoTurn => _redo.Count > 0 ? _redo[^1].Turn : null;
    public bool WillUndo(long turn) => _undo.Exists(s => s.Turn == turn);
    public bool WillRedo(long turn) => _redo.Exists(s => s.Turn == turn);

    public event Action? Changed;

    private void Read()
    {
        var bytes = File.ReadAllBytes(Path);
        Colors = _saved = SpritePalette.FromAct(bytes);
        _tail = bytes[SpritePalette.Size..]; // 色数などの4バイトが付いていることがある
        _stamp = SafeFile.Stamp(Path);
    }

    /// <param name="step">続けて起きた同じ種類の変更を、1回分としてまとめるための名前。</param>
    public void Apply(SpritePalette next, string? step = null, Message? what = null)
    {
        if (next.IsSame(Colors)) return;
        if (Inside is { } sprites) { sprites.SetPlayers([(_number, next)], what ?? Describe(Colors, next), step); return; }
        if (step is null || step != _lastStep) _undo.Add((Colors, Turns.Next()));
        if (_undo.Count > MaxSteps) _undo.RemoveAt(0);
        _redo.Clear();
        (Colors, _lastStep) = (next, step);
        History.Add(what ?? Describe(_undo[^1].Colors, next), next, step is null ? null : $"{step} {_undo.Count}");
        // 動かしてから元の値に合わせ直した時は、変更しなかったことにする。
        if (step is not null && _undo[^1].Colors.IsSame(next)) { _undo.RemoveAt(_undo.Count - 1); _lastStep = null; }
        Changed?.Invoke();
    }

    /// <summary>次の変更は、別の1回分にする。</summary>
    public void EndStep() { _lastStep = null; Inside?.EndStep(); }

    public void Undo() => Move(_undo, _redo);
    public void Redo() => Move(_redo, _undo);

    private void Move(List<(SpritePalette Colors, long Turn)> from, List<(SpritePalette Colors, long Turn)> to)
    {
        if (from.Count == 0) return;
        to.Add((Colors, from[^1].Turn));
        (Colors, _lastStep) = (from[^1].Colors, null);
        from.RemoveAt(from.Count - 1);
        History.Add(new("His_Undo", "", "", ""), Colors, "move");
        Changed?.Invoke();
    }

    public void Save(FileBackup backup)
    {
        SafeFile.Write(Path, file => { file.Write(Colors.ToAct()); file.Write(_tail); }, backup);
        (_saved, _stamp, _lastStep) = (Colors, SafeFile.Stamp(Path), null);
        History.MarkSaved();
        Changed?.Invoke();
    }

    /// <summary>元のファイルを見分ける値。</summary>
    public string Print => SafeFile.Print(_stamp);

    /// <summary>前に閉じた時の、保存していなかった中身に戻す。</summary>
    /// <param name="print">その時の元のファイル。今と違えば、ほかのソフトが変えたものとして扱う。</param>
    public void Restore(byte[] unsaved, string print)
    {
        if (print != Print) _stamp = default;
        Apply(SpritePalette.FromAct(unsaved), what: new("His_Restored"));
    }

    public bool IsChangedOutside() => SafeFile.Stamp(Path) != _stamp;
    public void KeepMine() => _stamp = SafeFile.Stamp(Path);

    /// <summary>ほかのソフトが保存した中身に替える。元に戻すこともできる。</summary>
    public void Reload()
    {
        var before = Colors;
        Read();
        if (!before.IsSame(Colors)) { _undo.Add((before, Turns.Next())); _redo.Clear(); History.Add(new("His_Reloaded"), Colors); }
        _lastStep = null;
        Changed?.Invoke();
    }
}

/// <summary>pal1〜pal12 の1つ。SFF第1版ではDEFに書かれたACT、第2版ではSFFの中の色。</summary>
/// <param name="File">DEFに書かれた名前か、SFFの中の番号。</param>
/// <param name="Act">読めなければ null で、Problem に理由が入る。</param>
public sealed record PaletteSlot(int Number, string File, ActDocument? Act, Message? Problem)
{
    public string Name => $"pal{Number}";
}
