using System.Text.RegularExpressions;
using ICSharpCode.AvalonEdit.Document;
using Workbench.Formats;

namespace Workbench.App;

/// <summary>DEFの項目を1つずつ書き換える。ほかの行と、行の後ろの注釈には触らない。</summary>
public static partial class DefEdits
{
    [GeneratedRegex(@"^(\s*)([\w.]+)(\s*)=(\s*)([^;]*?)(\s*)(;.*)?$")] private static partial Regex Line();

    /// <summary>「項目 = 値」の行の、値だけを替える。</summary>
    public static void SetValue(TextDocument document, DocumentLine line, string value)
    {
        if (Line().Match(document.GetText(line)) is not { Success: true } match) return;
        var old = match.Groups[5];
        // 空の項目では、注釈までの空白をすべて「値の前」と読んでいる。1つだけ残して、その後ろに書く。
        var at = old.Length > 0 ? old.Index : match.Groups[4].Index + Math.Min(1, match.Groups[4].Length);
        if (old.Value != value) document.Replace(line.Offset + at, old.Length, value);
    }

    /// <param name="value">null なら行を消す。</param>
    public static void Set(TextDocument document, string key, string? value)
    {
        var (section, keys) = CharacterFiles.DefKeys.First(o => o.Keys.Contains(key));
        // 本体は、同じ名前の区画の1つ目だけを読む (実測)。
        var head = document.Lines.FirstOrDefault(l => CharacterFiles.SectionOf(document.GetText(l)) == section.ToLowerInvariant());
        List<(DocumentLine Line, Match Match, string Key)> lines = [];
        var last = head;
        for (var l = head?.NextLine; l is not null && CharacterFiles.SectionOf(document.GetText(l)) is null; l = l.NextLine)
        {
            var text = document.GetText(l);
            if (CharacterFiles.Code(text).Trim().Length > 0) last = l;
            if (Line().Match(text) is { Success: true } m) lines.Add((l, m, m.Groups[2].Value.ToLowerInvariant()));
        }
        var same = lines.FindAll(x => x.Key == key);
        if (value is null)
        {
            // 1つ目だけを消すと、重なっていた次の行が使われてしまう。
            for (var i = same.Count - 1; i >= 0; i--)
            {
                var (line, match, _) = same[i];
                if (match.Groups[7].Success) document.Replace(line.Offset, line.Length, match.Groups[7].Value);
                else document.Remove(line.Offset, line.TotalLength);
            }
            return;
        }
        if (same.Count > 0)
        {
            // 重なっている時は、1つ目が使われる (実測)。
            SetValue(document, same[0].Line, value);
            return;
        }
        // 順番で前になる項目の下に、その行と同じ形で入れる。
        var before = lines.Where(x => Array.IndexOf(keys, x.Key) is >= 0 and var at && at < Array.IndexOf(keys, key)).OrderBy(x => Array.IndexOf(keys, x.Key)).LastOrDefault();
        var like = before.Match ?? lines.FirstOrDefault().Match;
        var added = like is null ? $"{key} = {value}" : like.Groups[1].Value + key.PadRight(like.Groups[2].Length + like.Groups[3].Length) + "=" + (like.Groups[4].Length > 0 ? like.Groups[4].Value : " ") + value;
        var newLine = TextUtilities.GetNewLineFromDocument(document, 1);
        if (before.Line is not null) document.Insert(before.Line.EndOffset, newLine + added);
        else if (lines.Count > 0) document.Insert(lines[0].Line.Offset, added + newLine);
        else if (last is not null) document.Insert(last.EndOffset, newLine + added);
        else document.Insert(document.TextLength, $"{newLine}[{section}]{newLine}{added}{newLine}");
    }
}
