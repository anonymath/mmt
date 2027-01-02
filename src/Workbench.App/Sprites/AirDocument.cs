using System.Windows.Threading;
using ICSharpCode.AvalonEdit.Document;
using Workbench.Formats;

namespace Workbench.App.Sprites;

/// <summary>編集中のAIR。中身はコードの編集画面と同じ文書なので、文字で直しても、ここで直しても同じように元に戻せる。</summary>
public sealed class AirDocument
{
    private readonly DispatcherTimer _timer;
    private bool _isEditing;

    public AirDocument(CodeFile file)
    {
        File = file;
        _timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(250) };
        _timer.Tick += (_, _) => { _timer.Stop(); Read(); };
        file.Document.Changed += (_, _) => { if (_isEditing) return; _timer.Stop(); _timer.Start(); };
        Actions = AirFile.Read(CharacterFiles.Split(file.Document.Text));
    }

    public CodeFile File { get; }
    public List<AirAction> Actions { get; private set; }
    public int Index { get; private set; }
    public AirAction? Current => Index >= 0 && Index < Actions.Count ? Actions[Index] : null;
    /// <summary>一緒に選んでいるアニメ。Index も入る。小さい順。</summary>
    public int[] Chosen { get; private set; } = [0];
    public int FrameIndex { get; private set; }
    public AirFrame? Frame => Current is { } a && FrameIndex < a.Frames.Count ? a.Frames[FrameIndex] : null;
    /// <summary>選んでいるコマ。小さい順。</summary>
    public int[] Selected { get; private set; } = [0];
    /// <summary>値を見せる枠。</summary>
    public (BoxKind Kind, int Index)? Box { get; private set { field = value; if (value is not { } b) Picked = []; else if (!Picked.Contains(b)) Picked = [b]; } }
    /// <summary>一緒に選んでいる枠。Box も入る。</summary>
    public HashSet<(BoxKind Kind, int Index)> Picked { get; private set; } = [];
    public AirBox? CurrentBox => Box is { } b && Frame?.Boxes(b.Kind) is { } boxes && b.Index < boxes.Count ? boxes[b.Index] : null;

    public event Action? Changed;
    public event Action? SelectionChanged;

    /// <summary>文字で直したばかりで、まだ読み直していない分を読む。</summary>
    public void Refresh()
    {
        if (!_timer.IsEnabled) return;
        _timer.Stop();
        Read();
    }

    private void Read()
    {
        var number = Current?.Number;
        var count = Actions.Count;
        var order = number is null ? 0 : Actions.Take(Index).Count(a => a.Number == number);
        Actions = AirFile.Read(CharacterFiles.Split(File.Document.Text));
        if (number is not null && Actions.Select((a, i) => (a, i)).Where(x => x.a.Number == number).Skip(order).FirstOrDefault() is { a: not null } same) Index = same.i;
        // 増えたり減ったりした時は、前の番号の場所が別のアニメを指す。
        if (Actions.Count != count) Chosen = [Index];
        Fit();
        Changed?.Invoke();
        SelectionChanged?.Invoke();
    }

    private void Fit()
    {
        Index = Math.Clamp(Index, 0, Math.Max(0, Actions.Count - 1));
        Chosen = [.. Chosen.Where(i => i < Actions.Count)];
        if (!Chosen.Contains(Index)) Chosen = [Index];
        var count = Current?.Frames.Count ?? 0;
        FrameIndex = Math.Clamp(FrameIndex, 0, Math.Max(0, count - 1));
        Selected = [.. Selected.Where(i => i < count)];
        if (!Selected.Contains(FrameIndex)) Selected = [FrameIndex];
        Picked.RemoveWhere(p => Frame?.Boxes(p.Kind) is not { } boxes || p.Index >= boxes.Count);
        if (CurrentBox is null) Box = null;
    }

    /// <param name="chosen">一緒に選ぶもの。</param>
    public void Select(int index, IEnumerable<int>? chosen = null)
    {
        if (index < 0 || index >= Actions.Count) return;
        int[] next = [.. (chosen ?? []).Append(index).Where(i => i >= 0 && i < Actions.Count).Distinct().Order()];
        if (index == Index && next.AsSpan().SequenceEqual(Chosen)) return;
        Chosen = next;
        if (index != Index) (Index, FrameIndex, Selected, Box) = (index, 0, [0], null);
        SelectionChanged?.Invoke();
    }

    /// <returns>その番号のアニメがあったか。</returns>
    public bool SelectNumber(int number)
    {
        Refresh();
        var at = Actions.FindIndex(a => a.Number == number && !a.IsIgnored);
        Select(at);
        return at >= 0;
    }

    public void SelectFrame(int frame, IEnumerable<int>? selected = null)
    {
        var next = (selected ?? [frame]).Distinct().Order().ToArray();
        if (frame == FrameIndex && next.AsSpan().SequenceEqual(Selected)) return;
        (FrameIndex, Selected) = (frame, next);
        Box = CurrentBox is null ? null : Box;
        Fit();
        SelectionChanged?.Invoke();
    }

    /// <param name="isMore">今の枠に加える。もう選んでいれば外す。</param>
    public void SelectBox((BoxKind, int)? box, bool isMore = false)
    {
        if (isMore && box is { } b && Picked.Contains(b))
        {
            Picked.Remove(b);
            if (Box == b) Box = Picked.Count > 0 ? Picked.First() : null;
            SelectionChanged?.Invoke();
            return;
        }
        if (box == Box) return;
        if (isMore && box is { } more) Picked.Add(more);
        Box = box;
        if (CurrentBox is null) Box = null;
        SelectionChanged?.Invoke();
    }

    /// <summary>今のアニメを書き換える。変わった行だけを文書に反映する。</summary>
    /// <param name="step">同じ物を続けて渡した変更は、1回で元に戻せる。</param>
    public void Edit(Action<AirBlock> change, int? frame = null, IEnumerable<int>? selected = null, object? step = null)
    {
        Refresh();
        if (Current is not { } action || File.IsReadOnly) return;
        var before = Lines(action.Line, action.LastLine);
        var block = new AirBlock(before);
        change(block);
        var after = block.Lines();
        if (frame is { } f) (FrameIndex, Selected) = (f, [.. (selected ?? [f]).Order()]);
        var same = 0;
        while (same < before.Length && same < after.Length && before[same] == after[same]) same++;
        if (same == before.Length && same == after.Length) { Fit(); SelectionChanged?.Invoke(); return; }
        var end = 0;
        while (end < before.Length - same && end < after.Length - same && before[^(end + 1)] == after[^(end + 1)]) end++;
        // 見出しの行は変わらないので、必ず前の行がある。
        var undo = File.Document.UndoStack;
        // 保存した所をまたいでまとめると、変更なしと数えられてしまう。
        if (step is not null && undo.LastGroupDescriptor == step && File.IsChanged) undo.StartContinuedUndoGroup(step); else undo.StartUndoGroup(step);
        try { Replace(action.Line + same - 1, action.Line + before.Length - end - 1, after[same..^end]); }
        finally { undo.EndUndoGroup(); }
    }

    private string[] Lines(int first, int last)
    {
        var document = File.Document;
        return [.. Enumerable.Range(first, last - first + 1).Select(i => document.GetText(document.GetLineByNumber(i)))];
    }

    /// <summary>before の次の行から last までを、別の行に替える。</summary>
    private void Replace(int before, int last, IReadOnlyList<string> lines)
    {
        var document = File.Document;
        var start = document.GetLineByNumber(before).EndOffset;
        var line = NewLine(before);
        _isEditing = true;
        try { document.Replace(start, document.GetLineByNumber(last).EndOffset - start, string.Concat(lines.Select(l => line + l))); }
        finally { _isEditing = false; }
        Read();
    }

    private string NewLine(int near) => TextUtilities.GetNewLineFromDocument(File.Document, Math.Max(1, Math.Min(near, File.Document.LineCount)));

    /// <summary>今のアニメのすぐ下に、新しいアニメを足す。</summary>
    /// <param name="lines">見出しの次の行から。</param>
    public void Add(int number, IEnumerable<string> lines, string? name = null) => AddAll([(number, lines, name)], Current?.LastLine ?? File.Document.LineCount);

    /// <param name="after">この行の下に足す。</param>
    public void AddAll(IReadOnlyList<(int Number, IEnumerable<string> Lines, string? Name)> actions, int after)
    {
        if (File.IsReadOnly || actions.Count == 0) return;
        var document = File.Document;
        var at = document.GetLineByNumber(after).EndOffset;
        var line = NewLine(after);
        List<string> text = [];
        foreach (var (number, lines, name) in actions)
        {
            text.Add("");
            if (!string.IsNullOrWhiteSpace(name)) text.Add("; " + name);
            text.Add($"[Begin Action {number}]");
            text.AddRange(lines);
        }
        _isEditing = true;
        try { document.Insert(at, string.Concat(text.Select(l => line + l))); }
        finally { _isEditing = false; }
        Read();
        var first = Actions.FindIndex(a => a.Number == actions[0].Number && a.Line > after);
        Select(first, Enumerable.Range(first, actions.Count));
    }

    /// <summary>見出しの次の行から。</summary>
    public string[] Body(AirAction a) => a.LastLine > a.Line ? Lines(a.Line + 1, a.LastLine) : [];

    /// <summary>選んだアニメを消す。名前の注釈も一緒に消す。</summary>
    public void Remove()
    {
        Refresh();
        if (Current is null || File.IsReadOnly) return;
        var document = File.Document;
        var next = Chosen[0];
        _isEditing = true;
        try
        {
            using (document.RunUpdate())
                foreach (var action in Chosen.Reverse().Select(i => Actions[i]))
                {
                    var first = action.Line;
                    while (first > 1 && document.GetText(document.GetLineByNumber(first - 1)).TrimStart().StartsWith(';')) first--;
                    var last = action.LastLine;
                    while (last < document.LineCount && document.GetText(document.GetLineByNumber(last + 1)).Trim().Length == 0) last++;
                    var start = document.GetLineByNumber(first).Offset;
                    var end = document.GetLineByNumber(last);
                    document.Remove(start, end.Offset + end.TotalLength - start);
                }
        }
        finally { _isEditing = false; }
        (Index, Chosen, FrameIndex, Selected, Box) = (next, [next], 0, [0], null);
        Read();
    }

    /// <summary>選んだアニメの中身を、上から順に替える。番号と名前は残す。</summary>
    public void Overwrite(IReadOnlyList<string[]> bodies, int[] targets)
    {
        Refresh();
        if (File.IsReadOnly || bodies.Count == 0 || targets.Length == 0) return;
        var document = File.Document;
        _isEditing = true;
        try
        {
            using (document.RunUpdate())
                for (var k = targets.Length - 1; k >= 0; k--)
                {
                    var action = Actions[targets[k]];
                    var (start, line) = (document.GetLineByNumber(action.Line).EndOffset, NewLine(action.Line));
                    document.Replace(start, document.GetLineByNumber(action.LastLine).EndOffset - start, string.Concat(bodies[k % bodies.Count].Select(l => line + l)));
                }
        }
        finally { _isEditing = false; }
        Read();
        Select(targets[0], targets);
    }

    /// <summary>アニメを番号順に並べる。すぐ上に書かれた注釈も一緒に動かす。同じ番号どうしの順は変えない。</summary>
    public void Sort()
    {
        Refresh();
        if (File.IsReadOnly || Actions.Count < 2 || Actions.Zip(Actions.Skip(1)).All(p => p.First.Number <= p.Second.Number)) return;
        var document = File.Document;
        var lines = Lines(1, document.LineCount);
        var starts = Actions.ConvertAll(a =>
        {
            var first = a.Line;
            while (first > 1 && lines[first - 2].TrimStart().StartsWith(';')) first--;
            return first - 1;
        });
        var parts = Actions.Select((a, i) => (a.Number, Lines: lines[starts[i]..(i + 1 < starts.Count ? starts[i + 1] : lines.Length)])).OrderBy(p => p.Number).ToList();
        var line = NewLine(1);
        _isEditing = true;
        try { document.Replace(0, document.TextLength, string.Join(line, lines[..starts[0]].Concat(parts.SelectMany(p => p.Lines)))); }
        finally { _isEditing = false; }
        Read();
    }

    /// <summary>アニメのラベルを、一覧が名前として読む注釈に書く。なければ、見出しのすぐ上に足す。</summary>
    /// <param name="label">空なら消す。</param>
    /// <returns>ラベルとして読めない文字なら false。</returns>
    public bool Label(int index, string label)
    {
        if (label.Length > 0 && CharacterMap.NameAt(["; " + label, "[Begin Action 0]"], 1)?.Name != label) return false;
        Refresh();
        if (File.IsReadOnly || index >= Actions.Count || Actions[index] is var action && action.Name == label) return true;
        var document = File.Document;
        var head = document.GetLineByNumber(action.Line);
        _isEditing = true;
        try
        {
            if (CharacterMap.NameAt(Lines(1, action.Line), action.Line - 1) is { } old)
            {
                var line = document.GetLineByNumber(old.Line + 1);
                var text = document.GetText(line);
                var note = text.IndexOf(';');
                if (label.Length > 0) document.Replace(line.Offset + text.IndexOf(old.Name, note, StringComparison.Ordinal), old.Name.Length, label);
                else if (line == head) document.Remove(line.Offset + text[..note].TrimEnd().Length, text.Length - text[..note].TrimEnd().Length);
                else document.Remove(line.Offset, line.TotalLength);
            }
            else if (label.Length > 0) document.Insert(head.Offset, "; " + label + NewLine(action.Line));
        }
        finally { _isEditing = false; }
        Read();
        return true;
    }

    /// <summary>アニメの番号を付け直す。</summary>
    /// <param name="numberOf">何番目かと、今の番号から、新しい番号を決める。</param>
    /// <param name="targets">付け直すアニメ。決めなければ、選んだもの。</param>
    public void Renumber(Func<int, int, int> numberOf, int[]? targets = null)
    {
        Refresh();
        if (Current is null || File.IsReadOnly) return;
        var changes = (targets ?? Chosen).Where(i => i < Actions.Count).Select((i, k) => (Action: Actions[i], Number: numberOf(k, Actions[i].Number))).Where(c => c.Number != c.Action.Number).ToList();
        if (changes.Count == 0) return;
        var document = File.Document;
        _isEditing = true;
        try
        {
            using (document.RunUpdate())
                foreach (var (action, number) in changes)
                {
                    var line = document.GetLineByNumber(action.Line);
                    var text = document.GetText(line);
                    var at = text.IndexOf(action.Number.ToString(), StringComparison.Ordinal);
                    if (at < 0) { at = text.IndexOfAny([.. "-0123456789"]); } // 000 のように書かれている時
                    var end = at;
                    while (end < text.Length && (char.IsAsciiDigit(text[end]) || text[end] == '-')) end++;
                    document.Replace(line.Offset + at, end - at, number.ToString());
                }
        }
        finally { _isEditing = false; }
        var (index, chosen) = (Index, Chosen);
        Read();
        (Index, Chosen) = (index, chosen);
        Fit();
        SelectionChanged?.Invoke();
    }

    /// <summary>すべてのアニメのコマを書き換える。1回で元に戻せる。</summary>
    /// <returns>変わったコマの数。</returns>
    public int EditAll(Func<AirElement, AirElement> change)
    {
        Refresh();
        if (File.IsReadOnly) return 0;
        var document = File.Document;
        var count = 0;
        _isEditing = true;
        try
        {
            using (document.RunUpdate())
                foreach (var frame in Actions.SelectMany(a => a.Frames))
                {
                    var next = change(frame.Element);
                    if (next == frame.Element) continue;
                    var line = document.GetLineByNumber(frame.Line);
                    var block = new AirBlock(["", document.GetText(line)]);
                    block.Set(0, next);
                    document.Replace(line, block.Lines()[1]);
                    count++;
                }
        }
        finally { _isEditing = false; }
        if (count > 0) Read();
        return count;
    }
}
