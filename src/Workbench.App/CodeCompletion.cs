using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using ICSharpCode.AvalonEdit;
using ICSharpCode.AvalonEdit.CodeCompletion;
using ICSharpCode.AvalonEdit.Document;
using ICSharpCode.AvalonEdit.Editing;
using Workbench.Formats;

namespace Workbench.App;

/// <summary>入力の候補1つ。</summary>
internal sealed class Suggestion(string name, string insert, string? description, double priority) : ICompletionData
{
    public ImageSource? Image => null;
    public string Text => name;
    public object Content => name;
    public object? Description => description;
    public double Priority => priority;
    public void Complete(TextArea area, ISegment segment, EventArgs e) => area.Document.Replace(segment, insert);
}

/// <summary>カーソルの場所に書ける名前を出す。</summary>
internal sealed partial class CodeCompletion
{
    private const int MaxBlock = 400;
    private readonly TextEditor _editor;
    private readonly Func<CharacterMap?> _map;
    private CompletionWindow? _window;

    public CodeCompletion(TextEditor editor, Func<CharacterMap?> map)
    {
        (_editor, _map) = (editor, map);
        editor.TextArea.TextEntered += (_, e) =>
        {
            // 「type = 」のように語が終わったら閉じる。開いたままだと、次の語の候補が出ない。
            if (_window is { } open && e.Text.Length == 1 && !char.IsLetterOrDigit(e.Text[0]) && editor.CaretOffset > open.StartOffset
                && editor.Document.GetText(open.StartOffset, editor.CaretOffset - open.StartOffset) is var typed
                && !open.CompletionList.CompletionData.Any(i => i.Text.StartsWith(typed, StringComparison.OrdinalIgnoreCase))) open.Close();
            if (_window is null && e.Text.Length == 1 && (char.IsAsciiLetter(e.Text[0]) || e.Text[0] is '"' or '(')) Show(asked: false);
        };
        editor.PreviewKeyDown += (_, e) =>
        {
            if (Shortcuts.Current.Find(e) == "Suggest") { e.Handled = true; Show(asked: true); }
            // 最後まで打ち終わっている時の Enter は、改行として使う。
            else if (e.Key == Key.Enter && _window is { } w && (w.CompletionList.SelectedItem is not { } chosen || chosen.Text.Equals(editor.Document.GetText(w.StartOffset, w.EndOffset - w.StartOffset), StringComparison.OrdinalIgnoreCase))) w.Close();
        };
    }

    private void Show(bool asked)
    {
        _window?.Close();
        if (_editor.IsReadOnly) return;
        var caret = _editor.CaretOffset;
        var line = _editor.Document.GetLineByOffset(caret);
        var before = _editor.Document.GetText(line.Offset, caret - line.Offset);
        var isScript = ScriptFile.Is(_editor.Document.FileName);
        if (isScript ? ScriptFile.Code(before).Length < before.Length : before.Contains(';')) return;
        var word = Typed().Match(before).Value;
        var items = isScript ? SuggestScript(caret - word.Length, asked) : Suggest(line.LineNumber, before, before[..^word.Length], asked);
        if (items.Count == 0 || (word.Length > 0 && !items.Exists(i => i.Text.StartsWith(word, StringComparison.OrdinalIgnoreCase)))) return;
        var window = new CompletionWindow(_editor.TextArea) { StartOffset = caret - word.Length, Width = 250, MaxHeight = 280, CloseWhenCaretAtBeginning = false };
        var resources = Application.Current.Resources;
        window.Background = window.CompletionList.Background = (Brush)resources["Raise"];
        window.Foreground = (Brush)resources["Fore"];
        window.BorderBrush = (Brush)resources["Accent"];
        window.BorderThickness = new Thickness(1);
        window.WindowStyle = WindowStyle.None;
        var list = window.CompletionList.ListBox;
        (list.Background, list.Foreground, list.BorderThickness) = ((Brush)resources["Raise"], (Brush)resources["Fore"], new Thickness(0));
        list.ItemContainerStyle = (Style)resources["Suggestion"];
        foreach (var item in items.DistinctBy(i => i.Text, StringComparer.OrdinalIgnoreCase).OrderBy(i => i.Text, StringComparer.OrdinalIgnoreCase)) window.CompletionList.CompletionData.Add(item);
        window.Closed += (_, _) => { if (_window == window) _window = null; };
        _window = window;
        window.Show();
        window.CompletionList.SelectItem(word);
    }

    /// <summary>行が属する見出しと、その type。</summary>
    private (bool IsStatedef, bool IsState, string? Type) BlockAt(int number)
    {
        var document = _editor.Document;
        string Text(int n) => CharacterFiles.Code(document.GetText(document.GetLineByNumber(n))).Trim();
        var head = number - 1;
        while (head >= 1 && number - head < MaxBlock && !Text(head).StartsWith('[')) head--;
        if (head < 1) return default;
        var title = Text(head);
        if (title.StartsWith("[statedef", StringComparison.OrdinalIgnoreCase)) return (true, false, null);
        if (!title.StartsWith("[state", StringComparison.OrdinalIgnoreCase)) return default;
        for (var n = head + 1; n <= document.LineCount && n - head < MaxBlock; n++)
        {
            var text = Text(n);
            if (text.StartsWith('[')) break;
            if (TypeLine().Match(text) is { Success: true } m) return (false, true, m.Groups[1].Value);
        }
        return (false, true, null);
    }

    /// <summary>ZSS。カーソルの前を見て、コントローラーの { の中か、式の中か、文の初めかを決める。</summary>
    private List<Suggestion> SuggestScript(int caret, bool asked)
    {
        List<Suggestion> items = [];
        var (language, words) = (Loc.Current.Language, Words.Current);
        void Add(Word w, string insert) => items.Add(new(w.Name, insert, w.Text(language), 0));
        void AddValues(string[] values) => items.AddRange(values.Select(v => new Suggestion(v, v, null, 0)));

        var from = Math.Max(0, caret - MaxScript);
        // 注釈を除いても位置が変わらないよう、空白に置き換える。
        var text = string.Concat(_editor.Document.GetText(from, caret - from).Split('\n').Select(l => ScriptFile.Code(l) is var c && c.Length < l.Length ? c.PadRight(l.Length) + '\n' : l + '\n'))[..^1];
        if (CommandText().IsMatch(text[(text.LastIndexOf('\n') + 1)..])) { foreach (var c in _map()?.Commands ?? []) items.Add(new(c, c + "\"", null, 0)); return items; }
        if (text[(text.LastIndexOf('\n') + 1)..].Count(c => c == '"') % 2 == 1) return items;
        // 今の文の初めと、それを囲む { を探す。
        var (start, open, depth) = (-1, -1, 0);
        for (var i = text.Length - 1; i >= 0 && open < 0; i--)
            switch (text[i])
            {
                case '}': if (start < 0) start = i + 1; depth++; break;
                case '{': if (start < 0) start = i + 1; if (depth-- == 0) open = i; break;
                case ';' or ']' when start < 0 && depth == 0 && (text[i] == ';' || ScriptHeadEnd().IsMatch(text[..(i + 1)])): start = i + 1; break;
            }
        var now = text[Math.Max(0, start)..];
        var inHead = ScriptHead().Match(text) is { Success: true } head;
        var controller = open >= 0 && ScriptController().Match(text[..open]) is { Success: true } m && words.Controllers.TryGetValue(m.Groups[1].Value, out var found) ? found : null;
        if (controller is not null || inHead)
        {
            if (KeyOf().Match(now) is not { Success: true } key)
            {
                if (now.Trim().Length > 0) return items;
                if (controller is null) { foreach (var w in words.StatedefKeys.Values) Add(w, w.Name + ": "); return items; }
                foreach (var k in controller.Keys)
                    if (words.Parameters.TryGetValue(k, out var known)) Add(known, k + ": ");
                    else items.Add(new(k, k + ": ", null, 0));
                return items;
            }
            var name = key.Groups[1].Value.ToLowerInvariant();
            if (InsideCall().Match(now) is not { Success: true })
            {
                if (inHead && name == "type") { AddValues(words.Values["statetype"]); return items; }
                if (words.Values.TryGetValue(name.StartsWith("flag") ? "flag" : name, out var values)) { AddValues(values); return items; }
                if (inHead && !asked) return items;
            }
        }
        if (InsideCall().Match(now) is { Success: true } call) { if (words.Values.TryGetValue(call.Groups[1].Value, out var names)) AddValues(names); return items; }
        if (now.EndsWith('$')) { foreach (var v in LocalName().Matches(text).Select(l => l.Groups[1].Value).Distinct()) items.Add(new(v, v, null, 1)); return items; }
        if (now.Trim().Length == 0)
        {
            foreach (var w in words.Controllers.Values) Add(w, w.Name + "{");
            foreach (var w in ScriptWords) items.Add(new(w, w, null, 1));
        }
        foreach (var w in words.Triggers.Values) Add(w, w.Name + w.Suffix);
        return items;
    }

    private const int MaxScript = 20_000;
    private static readonly string[] ScriptWords = ["if", "else", "switch", "case", "default", "for", "while", "break", "continue", "let", "call", "ignoreHitPause", "persistent"];

    private List<Suggestion> Suggest(int number, string before, string lead, bool asked)
    {
        List<Suggestion> items = [];
        var language = Loc.Current.Language;
        void Add(Word w, string insert, double priority = 0) => items.Add(new(w.Name, insert, w.Text(language), priority));
        void AddValues(string[] values, double priority = 0) => items.AddRange(values.Select(v => new Suggestion(v, v, null, priority)));

        var (isStatedef, isState, type) = BlockAt(number);
        if (!isStatedef && !isState) return items;
        var equal = before.IndexOf('=');
        if (equal < 0)
        {
            if (lead.Trim().Length > 0) return items;
            if (isStatedef) { foreach (var w in Words.Current.StatedefKeys.Values) Add(w, w.Name + " = "); return items; }
            foreach (var w in Words.Current.CommonKeys.Values) Add(w, w.Name + " = ");
            if (type is not null && Words.Current.Controllers.TryGetValue(type, out var controller))
                foreach (var key in controller.Keys)
                    if (Words.Current.Parameters.TryGetValue(key, out var known)) Add(known, key + " = ");
                    else items.Add(new(key, key + " = ", null, 0));
            return items;
        }
        var name = before[..equal].Trim().ToLowerInvariant();
        if (CommandText().IsMatch(before))
        {
            foreach (var c in _map()?.Commands ?? []) items.Add(new(c, c + "\"", null, 0));
            return items;
        }
        if (before.Count(c => c == '"') % 2 == 1) return items;
        if (InsideCall().Match(lead) is { Success: true } call)
        {
            if (Words.Current.Values.TryGetValue(call.Groups[1].Value, out var names)) AddValues(names);
            return items;
        }
        if (name == "type")
        {
            if (isStatedef) AddValues(Words.Current.Values["statetype"]);
            else foreach (var w in Words.Current.Controllers.Values) Add(w, w.Name);
            return items;
        }
        if (Words.Current.Values.TryGetValue(name.StartsWith("flag") ? "flag" : name, out var values) && !name.StartsWith("trigger")) { AddValues(values); return items; }
        if (isStatedef && !asked) return items;
        foreach (var w in Words.Current.Triggers.Values) Add(w, w.Name + w.Suffix);
        return items;
    }

    [GeneratedRegex(@"[A-Za-z_][\w.]*$|(?<="")[^""]*$")] private static partial Regex Typed();
    [GeneratedRegex(@"(?:^|\n)\s*\[\s*(?:statedef|function)\b[^\n\]]*\]$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex ScriptHeadEnd();
    [GeneratedRegex(@"(?:^|\n)\s*\[\s*statedef\s+[^;\]]*;[^\]{}]*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex ScriptHead();
    [GeneratedRegex(@"(?:^|[;{}\]])\s*(\w+)\s*$")] private static partial Regex ScriptController();
    [GeneratedRegex(@"^\s*([\w.]+)\s*:(?!=)")] private static partial Regex KeyOf();
    [GeneratedRegex(@"\b(?:let|for)\s+(\w+)\s*=", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex LocalName();
    [GeneratedRegex(@"^type\s*=\s*(\w+)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex TypeLine();
    [GeneratedRegex(@"\bcommand\s*!?=\s*""[^""]*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex CommandText();
    [GeneratedRegex(@"\b(const|gethitvar|stagevar)\s*\(\s*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex InsideCall();
}
