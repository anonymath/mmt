using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Media;
using ICSharpCode.AvalonEdit;
using ICSharpCode.AvalonEdit.Document;
using ICSharpCode.AvalonEdit.Rendering;
using Workbench.Formats;

namespace Workbench.App;

/// <summary>CNSの色分け。前後の行を見ずに決められることだけを使うので、大きなファイルでも遅くならない。</summary>
internal sealed partial class CodeColors : DocumentColorizingTransformer
{
    private const int MaxLine = 4000;
    private static readonly TextDecorationCollection Wrong = Underline();

    /// <summary>編集欄に、設定で選べる色を付ける。</summary>
    public static void AddTo(TextEditor editor)
    {
        editor.TextArea.TextView.LineTransformers.Add(new CodeColors());
        Words.Changed += editor.TextArea.TextView.Redraw;
        (editor.Background, editor.Foreground, editor.LineNumbersForeground) = (AppColors.Brush("EditBack"), AppColors.Brush("EditText"), AppColors.Brush("LineNumber"));
        var (area, view, line) = (editor.TextArea, editor.TextArea.TextView, AppColors.Brush("CurrentLine"));
        (area.SelectionBrush, area.SelectionForeground, area.SelectionBorder, area.Caret.CaretBrush) = (AppColors.Brush("Selection"), null, null, AppColors.Brush("EditText"));
        (view.CurrentLineBackground, view.CurrentLineBorder) = (line, new Pen(line, 1));
    }

    public static SolidColorBrush Frozen(string color)
    {
        var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(color));
        brush.Freeze();
        return brush;
    }

    private static TextDecorationCollection Underline()
    {
        var pen = new Pen(AppColors.Brush("Red"), 1.6) { DashStyle = new DashStyle([1, 1.5], 0) };
        return [new TextDecoration(TextDecorationLocation.Underline, pen, 1, TextDecorationUnit.FontRecommended, TextDecorationUnit.Pixel)];
    }

    protected override void ColorizeLine(DocumentLine line)
    {
        if (line.Length is 0 or > MaxLine) return;
        var text = CurrentContext.Document.GetText(line);
        if (ScriptFile.Is(CurrentContext.Document.FileName)) { Script(line, text); return; }
        var code = CharacterFiles.Code(text);
        if (code.Length < text.Length) Paint(line, code.Length, text.Length, "Comment");
        var start = code.Length - code.TrimStart().Length;
        if (start == code.Length) return;
        if (code[start] == '[')
        {
            Paint(line, start, code.Length, "Header");
            return;
        }
        var equal = code.IndexOf('=');
        if (equal <= 0) return;
        Paint(line, start, equal, "Key");
        foreach (Match m in Token().Matches(code, equal + 1))
        {
            if (m.Groups["text"].Success) Paint(line, m.Index, m.Index + m.Length, "Text");
            else if (m.Groups["number"].Success) Paint(line, m.Index, m.Index + m.Length, "Number");
            else if (Words.Current.Triggers.ContainsKey(m.Value)) Paint(line, m.Index, m.Index + m.Length, "Trigger");
        }
        if (!code[start..equal].Trim().Equals("type", StringComparison.OrdinalIgnoreCase)) return;
        var value = code[(equal + 1)..].Trim();
        // [Statedef] の type は S や C など1文字。
        if (value.Length < 2) return;
        var at = code.IndexOf(value, equal, StringComparison.Ordinal);
        if (Words.Current.Controllers.ContainsKey(value)) Paint(line, at, at + value.Length, "Controller");
        else ChangeLinePart(line.Offset + at, line.Offset + at + value.Length, e => e.TextRunProperties.SetTextDecorations(Wrong));
    }

    /// <summary>ZSS。1行に見出しも条件もコントローラーも書けるので、後ろに続く記号で見分ける。</summary>
    private void Script(DocumentLine line, string text)
    {
        var code = ScriptFile.Code(text);
        if (code.Length < text.Length) Paint(line, code.Length, text.Length, "Comment");
        if (ScriptHead().Match(code) is { Success: true } head) { Paint(line, head.Index, head.Index + head.Length, "Header"); return; }
        foreach (Match m in ScriptToken().Matches(code))
        {
            var color = m.Groups["text"].Success ? "Text" : m.Groups["number"].Success ? "Number" : m.Groups["local"].Success ? "Key"
                : ScriptFile.IsWord(m.Value) ? "Header" : m.Groups["key"].Success ? "Key" : m.Groups["open"].Success && Words.Current.Controllers.ContainsKey(m.Value) ? "Controller" : Words.Current.Triggers.ContainsKey(m.Value) ? "Trigger" : null;
            if (color is not null) Paint(line, m.Index, m.Index + m.Length, color);
            // 「if time {」のように、{ の前は式の終わりのこともある。行の初めの名前だけを、コントローラーの間違いとみなす。
            else if (m.Groups["open"].Success && code[..m.Index].TrimEnd() is "" or [.., '{' or '}']) ChangeLinePart(line.Offset + m.Index, line.Offset + m.Index + m.Length, e => e.TextRunProperties.SetTextDecorations(Wrong));
        }
    }

    private void Paint(DocumentLine line, int from, int to, string color)
    {
        if (to > from) ChangeLinePart(line.Offset + from, line.Offset + to, e => e.TextRunProperties.SetForegroundBrush(AppColors.Brush(color)));
    }

    [GeneratedRegex(@"^\s*\[\s*(statedef|function)\b.*", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex ScriptHead();
    [GeneratedRegex(@"(?<text>""[^""]*""?)|(?<number>(?<![\w.])\d+(\.\d*)?|(?<![\w.])\.\d+)|(?<local>\$\w+)|(?<open>[A-Za-z_]\w*(?=\s*\{))|(?<key>(?<=[{;]\s*|^\s*)[A-Za-z_][\w.]*(?=\s*:(?!=)))|[A-Za-z_]\w*")] private static partial Regex ScriptToken();
    [GeneratedRegex(@"(?<text>""[^""]*""?)|(?<number>(?<![\w.])\d+(\.\d*)?|(?<![\w.])\.\d+)|[A-Za-z_]\w*")] private static partial Regex Token();
}

/// <summary>行と、検索に当たった所の背景。</summary>
internal sealed class CodeBacks : IBackgroundRenderer
{
    private static readonly Brush RunningEdge = AppColors.Brush("Run"), OtherEdge = AppColors.Brush("RunDim"), CauseEdge = AppColors.Brush("Red");

    /// <summary>実行中のステートの見出しの行。true は選んでいるキャラ。</summary>
    public Dictionary<int, bool> Running { get; set; } = [];
    public TextAnchor? Cause { get; set; }
    public TextSegmentCollection<TextSegment>? Found { get; set; }

    // カーソルの行の色と同じ層にして、その上に描く。
    public KnownLayer Layer => KnownLayer.Selection;

    public void Draw(TextView view, DrawingContext context)
    {
        view.EnsureVisualLines();
        foreach (var visual in view.VisualLines)
        {
            var line = visual.FirstDocumentLine;
            var top = visual.VisualTop - view.VerticalOffset;
            var row = new Rect(0, top, view.ActualWidth, visual.Height);
            if (Running.TryGetValue(line.LineNumber, out var selected))
            {
                if (selected) context.DrawRectangle(AppColors.Brush("RunningBack"), null, row);
                context.DrawRectangle(selected ? RunningEdge : OtherEdge, null, new Rect(0, top, 3, visual.Height));
            }
            if (Cause is { IsDeleted: false } cause && cause.Line == line.LineNumber)
            {
                context.DrawRectangle(AppColors.Brush("CauseBack"), null, row);
                context.DrawRectangle(CauseEdge, null, new Rect(0, top, 3, visual.Height));
            }
            if (Found is null) continue;
            foreach (var match in Found.FindOverlappingSegments(line.Offset, visual.LastDocumentLine.EndOffset - line.Offset))
                foreach (var r in BackgroundGeometryBuilder.GetRectsForSegment(view, match)) context.DrawRectangle(AppColors.Brush("Found"), null, r);
        }
    }
}
