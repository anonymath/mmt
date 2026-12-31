using System.IO;
using Workbench.Formats;

namespace Workbench.App;

/// <summary>編集中のSND。並びは変わるたびに新しく作る。音の中身は同じ実体を指すので、場所は取らない。</summary>
public sealed class SoundDocument : IHistoried
{
    private const int MaxSteps = 1000;
    private sealed record State(List<Sound> Items, int[] Selected, int Current);

    private readonly List<State> _undo = [], _redo = [];
    private SoundFile _file;
    private State _now;
    private List<Sound> _saved;
    private string? _lastStep;
    private (DateTime, long) _stamp;

    private SoundDocument(string path, SoundFile file)
    {
        (Path, _file, _stamp, _saved) = (path, file, SafeFile.Stamp(path), [.. file.Sounds]);
        _now = new(_saved, _saved.Count > 0 ? [0] : [], 0);
        History = new(_saved);
    }

    public WorkHistory History { get; }
    public void ReturnTo(HistoryEntry entry) => Return((List<Sound>)entry.Load(), entry.TimeText);
    public void ReturnToFile(FileCopy copy) => Return([.. SoundFile.Read(copy.Read()).Sounds], $"{copy.Time:MM/dd HH:mm}");
    private void Return(List<Sound> items, string time) { if (!ReferenceEquals(items, _now.Items)) Apply(items, items.Count > 0 ? [0] : [], 0, what: new("His_Returned", time)); }

    private static Message Describe(IReadOnlyList<Sound> before, IReadOnlyList<Sound> after) =>
        ListChange.Describe(before, after, s => $"{s.Group},{s.Number}", (a, b) => (a.Group, a.Number) != (b.Group, b.Number) ? "His_Renumbered" : "His_Changed");

    /// <summary>大きなファイルもあるので、裏のスレッドから呼ぶ。</summary>
    public static SoundDocument Load(string path) => new(path, SoundFile.Read(File.ReadAllBytes(path)));

    public string Path { get; }
    public string Name => System.IO.Path.GetFileName(Path);
    public IReadOnlyList<Sound> Items => _now.Items;
    public int[] Selected => _now.Selected;
    public Sound? Current => _now.Current >= 0 && _now.Current < Items.Count ? Items[_now.Current] : null;
    public int CurrentIndex => _now.Current;
    public bool IsChanged => !ReferenceEquals(_now.Items, _saved);

    public event Action? Changed;

    public Sound? Find(int group, int number) => _now.Items.Find(s => s.Group == group && s.Number == number);

    public void Select(int[] selected, int current) { _now = _now with { Selected = selected, Current = current }; _lastStep = null; }

    /// <param name="step">続けて起きた同じ種類の変更を、1回分としてまとめるための名前。</param>
    public void Apply(List<Sound> items, int[] selected, int current, string? step = null, Message? what = null)
    {
        if (step is null || step != _lastStep) _undo.Add(_now);
        if (_undo.Count > MaxSteps) _undo.RemoveAt(0);
        _redo.Clear();
        (_now, _lastStep) = (new(items, selected, current), step);
        History.Add(what ?? Describe(_undo[^1].Items, items), items, step is null ? null : $"{step} {_undo.Count}");
        Changed?.Invoke();
    }

    public void Undo() => Move(_undo, _redo);
    public void Redo() => Move(_redo, _undo);

    private void Move(List<State> from, List<State> to)
    {
        if (from.Count == 0) return;
        to.Add(_now);
        (_now, _lastStep) = (from[^1], null);
        from.RemoveAt(from.Count - 1);
        History.Add(new("His_Undo", "", "", ""), _now.Items, "move");
        Changed?.Invoke();
    }

    public void Save(FileBackup backup)
    {
        SafeFile.Write(Path, file => _file.Write(file, _now.Items), backup);
        (_saved, _stamp, _lastStep) = (_now.Items, SafeFile.Stamp(Path), null);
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
        List<Sound> items = [.. SoundFile.Read(unsaved).Sounds];
        Apply(items, items.Count > 0 ? [0] : [], 0, what: new("His_Restored"));
    }

    /// <summary>今の中身を書く作業。裏のスレッドから呼べる。</summary>
    public Action<Stream> Copy() { var (file, items) = (_file, _now.Items); return to => file.Write(to, items); }

    public bool IsChangedOutside() => SafeFile.Stamp(Path) != _stamp;
    public void KeepMine() => _stamp = SafeFile.Stamp(Path);

    /// <summary>ほかのソフトが保存した中身に替える。元に戻すこともできる。</summary>
    public void Reload()
    {
        _file = SoundFile.Read(File.ReadAllBytes(Path));
        _stamp = SafeFile.Stamp(Path);
        _saved = [.. _file.Sounds];
        Apply(_saved, _saved.Count > 0 ? [0] : [], 0, what: new("His_Reloaded"));
    }
}
