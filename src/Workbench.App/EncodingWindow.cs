using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Workbench.App.Sprites;
using Workbench.Formats;

namespace Workbench.App;

/// <summary>保存する前に、文字コードをたずねる。</summary>
internal static class EncodingWindow
{
    /// <summary>半角英数だけのファイルは、どれを選んでも同じ中身になるので聞かない。今の文字コードで書けない時は、いつも聞く。</summary>
    /// <returns>ファイルごとの文字コード。保存をやめた時は null。</returns>
    public static Dictionary<CodeFile, int>? Choose(List<CodeFile> files, AppSettings settings, out (CodeFile File, int Line)? problem)
    {
        problem = null;
        var chosen = files.ToDictionary(f => f, f => f.Source.CodePage);
        var problems = new Dictionary<CodeFile, int>();
        var asked = files.Where(f => settings.AskEncoding && !Ascii.IsValid(f.Document.Text) || Describe(f, f.Source.CodePage).Line > 0).ToList();
        if (asked.Count == 0) return chosen;

        var rows = new StackPanel();
        foreach (var file in asked)
        {
            var note = Ui.Plain("EncodingNote_" + file.Name);
            var codes = TextFile.CodePages.ToList();
            var combo = Ui.Combo("Encoding_" + file.Name, codes.Select(c => "Enc_" + c), codes.IndexOf(file.Source.CodePage), i => { chosen[file] = codes[i]; Show(); });
            combo.MinWidth = 260;
            var name = new TextBlock { Text = file.Name, ToolTip = file.Path, Width = 200, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 6) };
            System.Windows.Automation.AutomationProperties.SetName(combo, file.Name);
            rows.Children.Add(Ui.Stack(Ui.Wrap(name, combo), note));
            Show();

            void Show()
            {
                var (text, line, isWarning) = Describe(file, chosen[file]);
                problems[file] = line;
                note.Text = text;
                note.Foreground = (Brush)Application.Current.Resources[line > 0 ? "Red" : isWarning ? "Run" : "SubFore"];
            }
        }
        var about = Ui.Text("Enc_Note");
        (about.TextWrapping, about.Margin) = (TextWrapping.Wrap, new Thickness(0, 0, 0, 12));
        var ask = Ui.Check("Enc_Ask", settings.AskEncoding, on => settings.AskEncoding = on);
        ask.Margin = new Thickness(0, 8, 0, 0);
        DockPanel.SetDock(about, Dock.Top);
        DockPanel.SetDock(ask, Dock.Bottom);
        var isDone = false;
        Ui.Dialog("Enc_Title", Ui.Fill(new DockPanel(), about, ask, Ui.Scroll(rows)), "Tool_Save", () => isDone = problems.Values.All(line => line == 0), 580, Math.Min(620, 250 + 70 * asked.Count), Application.Current.MainWindow).ShowDialog();
        if (isDone) return chosen;
        if (problems.FirstOrDefault(p => p.Value > 0) is { Key: { } bad, Value: var at }) problem = (bad, at);
        return null;
    }

    /// <returns>説明と、書けない文字のある行 (なければ0)。</returns>
    private static (string Text, int Line, bool IsWarning) Describe(CodeFile file, int codePage)
    {
        var text = file.Document.Text;
        byte[] next;
        try { next = file.Source.Encode(text, codePage); }
        catch (CannotEncodeException e) { return (Loc.Current.Format("Code_CannotEncode", file.Name, e.Line, e.Character, e.EncodingName), e.Line, true); }
        if (codePage == file.Source.CodePage) return (Loc.Current["Enc_Same"], 0, false);
        byte[] now;
        try { now = file.Source.Encode(text, file.Source.CodePage); }
        catch (CannotEncodeException) { return (Loc.Current["Enc_Change"], 0, true); }
        var (lines, others) = (TextFile.ByteLines(now), TextFile.ByteLines(next));
        var changed = Enumerable.Range(0, Math.Min(lines.Count, others.Count)).Where(i => !lines[i].Span.SequenceEqual(others[i].Span)).ToList();
        return changed.Count == 0 ? (Loc.Current["Enc_Same"], 0, false) : (Loc.Current.Format("Enc_Lines", changed.Count, changed[0] + 1), 0, true);
    }
}
