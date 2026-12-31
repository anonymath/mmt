using ICSharpCode.AvalonEdit.Document;
using Workbench.Formats;

namespace Workbench.App;

/// <summary>CMDの書き換え。触らない行と注釈は、そのまま残す。</summary>
public static class CommandEdits
{
    /// <param name="value">null なら行を消す。</param>
    public static void Set(TextDocument document, CnsBlock block, string key, string? value)
    {
        if (block.Item(key) is { } item)
        {
            var line = document.GetLineByNumber(item.Line);
            if (value is null) document.Remove(line.Offset, line.TotalLength); else DefEdits.SetValue(document, line, value);
        }
        else if (value is not null) Insert(document, block.LastLine, $"{key} = {value}");
    }

    /// <summary>行の下に入れる。0なら先頭。</summary>
    public static void Insert(TextDocument document, int after, string text)
    {
        var newLine = TextUtilities.GetNewLineFromDocument(document, 1);
        text = text.ReplaceLineEndings(newLine);
        if (after == 0) document.Insert(0, text + newLine); else document.Insert(document.GetLineByNumber(after).EndOffset, newLine + text);
    }

    /// <summary>条件を足す。triggerall はほかの条件より前、triggerN は同じか小さい番号の後ろに入れる。</summary>
    public static void AddTrigger(TextDocument document, CommandMove move, string key, string value)
    {
        int Rank(string k) => k == "triggerall" ? 0 : int.TryParse(k["trigger".Length..], out var n) ? n : int.MaxValue;
        var before = move.Triggers.LastOrDefault(t => Rank(t.Key) <= Rank(key))?.Line ?? (move.Triggers.Count > 0 ? move.Triggers[0].Line - 1 : move.Block.LastLine);
        Insert(document, before, $"{key} = {value}");
    }

    /// <summary>1つ分を消す。後ろの空行は1つだけ一緒に消す。</summary>
    public static void Remove(TextDocument document, int first, int last)
    {
        if (last < document.LineCount && document.GetText(document.GetLineByNumber(last + 1)).Trim().Length == 0) last++;
        var from = document.GetLineByNumber(first).Offset;
        document.Remove(from, document.GetLineByNumber(last) is var end ? end.Offset + end.TotalLength - from : 0);
    }

    /// <summary>順番を変える。動かすものだけを抜いて差し込む。ほかの行と、区切りの見出しの位置は変えない。</summary>
    public static void Move(TextDocument document, List<CommandMove> moves, int from, int to)
    {
        if (from == to) return;
        var (move, target) = (moves[from], moves[to]);
        var start = document.GetLineByNumber(move.Start).Offset;
        var text = document.GetText(start, document.GetLineByNumber(move.Block.LastLine).EndOffset - start);
        // 後ろにある方から変えると、行がずれない。
        if (to > from)
        {
            Insert(document, target.Block.LastLine, "\n" + text);
            Remove(document, move.Start, move.Block.LastLine);
        }
        else
        {
            Remove(document, move.Start, move.Block.LastLine);
            Insert(document, target.Start - 1, text + "\n");
        }
    }

    /// <summary>条件に書かれた名前を替える。</summary>
    /// <returns>替えた行の数。</returns>
    public static int Rename(TextDocument document, string from, string to)
    {
        var count = 0;
        foreach (var number in Uses(CharacterFiles.Split(document.Text), from).ToList())
        {
            var line = document.GetLineByNumber(number);
            var text = document.GetText(line);
            var code = CharacterFiles.Code(text);
            document.Replace(line.Offset, code.Length, CommandFile.Rename(code, from, to));
            count++;
        }
        return count;
    }

    /// <summary>コマンドの名前を条件に使っている行。</summary>
    public static IEnumerable<int> Uses(string[] lines, string name)
        => Enumerable.Range(1, lines.Length).Where(i => lines[i - 1].Contains(name, StringComparison.Ordinal) && CommandFile.UsedIn(CharacterFiles.Code(lines[i - 1])).Contains(name));
}
