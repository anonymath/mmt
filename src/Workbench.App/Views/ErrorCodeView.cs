using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using Workbench.Debug;
using Workbench.Formats;

namespace Workbench.App.Views;

/// <summary>原因の行の前後。</summary>
public sealed class ErrorCodeView : DockPanel
{
    private const int Before = 30, After = 40, MaxLine = 400;
    private readonly ErrorLog _errors;
    private readonly TextBlock _title = new() { Margin = new Thickness(12, 7, 12, 7), TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly StackPanel _lines = new() { Margin = new Thickness(0, 4, 0, 8) };
    private readonly ScrollViewer _scroll;
    private FrameworkElement? _cause;

    public ErrorCodeView(ErrorLog errors)
    {
        _errors = errors;
        SetDock(_title, Dock.Top);
        Children.Add(_title);
        Children.Add(_scroll = new ScrollViewer { Content = _lines, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        errors.SelectionChanged += Refresh;
        Loc.Current.PropertyChanged += (_, _) => Refresh();
        // ほかの画面を見ている間は位置が決まらないので、表示された時にも合わせる。
        Loaded += (_, _) => Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background, ScrollToCause);
        Refresh();
    }

    private void ScrollToCause()
    {
        if (_cause is null || _scroll.ActualHeight == 0) return;
        _scroll.UpdateLayout();
        _scroll.ScrollToHorizontalOffset(0);
        _scroll.ScrollToVerticalOffset(_cause.TranslatePoint(new Point(), _lines).Y - _scroll.ViewportHeight * .4);
    }

    private void Refresh()
    {
        _cause = null;
        _lines.Children.Clear();
        var site = _errors.Shown;
        _title.Text = site is null ? Loc.Current[_errors.Selected is null ? "Err_NotSelected" : "Err_NoSite"] : ErrorEntry.Place(site);
        _title.ToolTip = site?.Path;
        if (site is null) return;
        if (site.Line is not { } line) { AddNote("Err_NoLine"); return; }
        if (site.Path is not { } path) return;
        string[] text;
        try { text = CharacterFiles.Split(CharacterFiles.Decode(File.ReadAllBytes(path))); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { _title.Text += "  " + e.Message; return; }
        for (var i = Math.Max(1, line - Before); i <= Math.Min(text.Length, line + After); i++)
        {
            var row = Row(i, text[i - 1], i == line);
            if (i == line) _cause = row;
            _lines.Children.Add(row);
        }
        if (_cause is null) AddNote("Err_FileChanged");
        ScrollToCause();
    }

    private void AddNote(string key) => _lines.Children.Add(new TextBlock { Text = Loc.Current[key], Style = (Style)FindResource("Sub"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(12, 0, 12, 0) });

    private Border Row(int number, string line, bool isCause)
    {
        if (line.Length > MaxLine) line = line[..MaxLine] + " …";
        var code = CharacterFiles.Code(line, _errors.Shown?.Path);
        var text = new TextBlock();
        AppFonts.Code(text);
        text.Inlines.Add(new Run($"{number,5}  ") { Foreground = (Brush)FindResource("SubFore") });
        var body = new Run(code);
        if (code.TrimStart().StartsWith('[')) body.Foreground = (Brush)FindResource("Accent");
        text.Inlines.Add(body);
        if (code.Length < line.Length) text.Inlines.Add(new Run(line[code.Length..]) { Foreground = (Brush)FindResource("SubFore") });
        var row = new Border { Child = text, Padding = new Thickness(9, 1, 12, 1), BorderThickness = new Thickness(3, 0, 0, 0), BorderBrush = Brushes.Transparent };
        if (!isCause) return row;
        row.Background = AppColors.Brush("RunningBack");
        row.BorderBrush = (Brush)FindResource("Run");
        System.Windows.Automation.AutomationProperties.SetAutomationId(text, "CauseLine");
        return row;
    }
}
