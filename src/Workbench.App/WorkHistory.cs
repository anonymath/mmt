using System.IO;
using System.Text;
using ICSharpCode.AvalonEdit.Document;
using Workbench.Formats;

namespace Workbench.App;

/// <param name="State">その時の中身。変わらない実体を指すので、場所はほとんど取らない。</param>
/// <param name="Detail">書き換えた行など。</param>
public sealed record HistoryEntry(DateTime Time, Message What, string Detail, object State, bool IsSaved = false)
{
    public bool IsPast => State is PastState;
    public string TimeText => IsPast ? $"{Time:MM/dd HH:mm}" : $"{Time:HH:mm:ss}";
    /// <summary>その時の中身。前に開いていた時のものは、ここで読む。</summary>
    public object Load() => State is PastState past ? HistoryStore.Read(past) : State;
}

/// <param name="Replaces">1つ前の件と置き換わる。</param>
public sealed record HistoryStep(HistoryEntry Entry, bool Replaces);

/// <summary>
/// 開いてからの作業の記録。「元に戻す」と違い、戻してから別の事をしても前の分は消えない。
/// 戻した事も1件として足すので、戻し過ぎてもやり直せる。
/// </summary>
public sealed class WorkHistory(object first)
{
    private const int Limit = 1000;
    private string? _merge;
    /// <summary>まだ書き残していない分。</summary>
    private List<HistoryStep> _steps = [];
    private bool _isKept;

    /// <summary>古い順。最後が今の中身。</summary>
    public List<HistoryEntry> Items { get; } = [new(DateTime.Now, new("His_Opened"), "", first)];
    /// <summary>変わるたびに増える。</summary>
    public int Version { get; private set; }

    /// <param name="merge">直前も同じ名前なら、1件にまとめる。</param>
    public void Add(Message what, object state, string? merge = null, string detail = "")
    {
        var replaces = merge is not null && merge == _merge;
        if (replaces) Items.RemoveAt(Items.Count - 1);
        Items.Add(new(DateTime.Now, what, detail, state));
        Keep(replaces);
        // 開いた時の中身は残す。
        if (Items.Count > Limit) Items.RemoveAt(1);
        _merge = merge;
        Version++;
    }

    public void MarkSaved()
    {
        Items[^1] = Items[^1] with { IsSaved = true };
        Keep(replaces: true);
        _merge = null;
        Version++;
    }

    private void Keep(bool replaces)
    {
        // 開いただけのファイルは書き残さない。変えた時に、開いた時の中身から書く。
        if (!_isKept && _steps.Count == 0) { if (Items.Count < 2) return; _steps.Add(new(Items[0], false)); }
        // 続けて書いている間の途中は、まとめて1件にする。
        if (replaces && _steps.Count > (_isKept ? 0 : 1)) _steps[^1] = _steps[^1] with { Entry = Items[^1] };
        else _steps.Add(new(Items[^1], replaces));
    }

    public List<HistoryStep> TakeSteps()
    {
        var steps = _steps;
        _steps = [];
        _isKept |= steps.Count > 0;
        return steps;
    }

    /// <summary>今の中身から数え直す。</summary>
    public void Restart(object state)
    {
        Items.Clear();
        Items.Add(new(DateTime.Now, new("His_Opened"), "", state));
        (_steps, _isKept, _merge) = ([], false, null);
        Version++;
    }
}

/// <summary>作業の記録を持つファイル。</summary>
public interface IHistoried
{
    string Path { get; }
    string Name { get; }
    WorkHistory History { get; }
    /// <summary>記録にある中身へ戻す。「元に戻す」で取り消せる。</summary>
    void ReturnTo(HistoryEntry entry);
    /// <summary>控えた時の中身へ戻す。</summary>
    void ReturnToFile(FileCopy copy);
}

/// <summary>文字のファイルの変更を、続けて書いた分ごとに記録する。</summary>
internal sealed class TextHistory
{
    private static readonly TimeSpan Pause = TimeSpan.FromSeconds(4);
    private readonly TextDocument _document;
    private (int Line, int Added, int Removed) _now;
    private bool _changed, _isMove;
    private int _size, _lastLine;
    private DateTime _last;
    private int _group;
    private string _lastMerge = "";
    private (int Added, int Removed) _sum;

    public WorkHistory History { get; }
    /// <summary>次の変更に付ける説明。</summary>
    public Message? Next { get; set; }

    public TextHistory(TextDocument document)
    {
        _document = document;
        History = new(document.CreateSnapshot());
        document.Changed += (_, e) =>
        {
            var line = document.GetLineByOffset(Math.Min(e.Offset, document.TextLength)).LineNumber;
            if (!_changed) (_now, _size) = ((line, 0, 0), 0);
            _size += e.InsertionLength + e.RemovalLength;
            _now = (Math.Min(_now.Line, line), _now.Added + Lines(e.InsertedText), _now.Removed + Lines(e.RemovedText));
            (_changed, _isMove) = (true, !document.UndoStack.AcceptChanges);
        };
        document.UpdateFinished += (_, _) => { if (_changed) Add(); };
    }

    private static int Lines(ITextSource text)
    {
        var count = 0;
        for (var at = text.IndexOf('\n', 0, text.TextLength); at >= 0; at = text.IndexOf('\n', at + 1, text.TextLength - at - 1)) count++;
        return count;
    }

    private void Add()
    {
        _changed = false;
        var (what, next, isMove) = (Next, Next is not null, _isMove);
        Next = null;
        var line = _document.GetLineByNumber(Math.Clamp(_now.Line, 1, _document.LineCount));
        var header = Header(line);
        // 近くの行へ1文字ずつ書いている間は、1件にする。貼り付けや置換は、すぐ後でも別にする。
        var place = isMove ? "move" : "edit";
        var isTyping = _size <= 2 && Math.Abs(_now.Line - _lastLine) <= 1;
        _lastLine = _now.Line;
        if (next || place != _lastMerge || !isMove && !isTyping || DateTime.Now - _last > Pause) (_group, _sum) = (_group + 1, default);
        (_lastMerge, _last) = (next ? "" : place, DateTime.Now);
        _sum = (_sum.Added + _now.Added, _sum.Removed + _now.Removed);
        var count = _sum == default ? "" : $"+{_sum.Added} −{_sum.Removed}";
        what ??= new(isMove ? "His_Undo" : "His_Text", _now.Line, header, count);
        var text = _document.GetText(line.Offset, Math.Min(line.Length, 120)).Trim();
        History.Add(what, _document.CreateSnapshot(), $"{_group}", text);
    }

    /// <summary>その行がある所の見出し。</summary>
    private string Header(DocumentLine line)
    {
        for (DocumentLine? at = line; at is not null; at = at.PreviousLine)
        {
            if (at.Length == 0 || at.Length > 300) continue;
            var text = _document.GetText(at).Trim();
            if (text.StartsWith('[') && text.IndexOf(']') is > 0 and var end) return text[..(end + 1)];
        }
        return "";
    }

    /// <summary>違う所だけを書き換える。</summary>
    public void Replace(string text, Message what)
    {
        var now = _document.Text;
        if (now == text) return;
        var (same, end) = (now.AsSpan().CommonPrefixLength(text), 0);
        while (end < Math.Min(now.Length, text.Length) - same && now[^(end + 1)] == text[^(end + 1)]) end++;
        Next = what;
        _document.Replace(same, now.Length - same - end, text[same..^end]);
    }
}

/// <summary>並びで持つファイル (SFFとSND) の、変わった所の説明。</summary>
internal static class ListChange
{
    /// <param name="number">グループと番号。</param>
    /// <param name="kind">同じ位置のものが変わった時の、変わった所。</param>
    public static Message Describe<T>(IReadOnlyList<T> before, IReadOnlyList<T> after, Func<T, string> number, Func<T, T, string> kind) where T : class
    {
        var (old, now) = (before.ToHashSet<T>(ReferenceEqualityComparer.Instance), after.ToHashSet<T>(ReferenceEqualityComparer.Instance));
        var (gone, come) = (before.Where(x => !now.Contains(x)).ToList(), after.Where(x => !old.Contains(x)).ToList());
        static string Names(List<T> of, Func<T, string> number) => string.Join("  ", of.Take(3).Select(number)) + (of.Count > 3 ? " …" : "");
        if (gone.Count == 0 && come.Count == 0) return new(before.Count == after.Count ? "His_Order" : "His_Changed", after.Count, "");
        if (gone.Count == 0) return new("His_Added", come.Count, Names(come, number));
        if (come.Count == 0) return new("His_Removed", gone.Count, Names(gone, number));
        var key = gone.Count == come.Count ? gone.Zip(come, kind).Distinct().ToList() is [var one] ? one : "His_Changed" : "His_Changed";
        return new(key, come.Count, Names(come, number));
    }
}
