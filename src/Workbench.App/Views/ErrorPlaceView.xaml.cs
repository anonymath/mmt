using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Workbench.App.Views;

/// <summary>発生個所と、理由、直し方。</summary>
public partial class ErrorPlaceView : UserControl
{
    private readonly ErrorLog _errors;
    private readonly Action _precise;
    private readonly Action<ErrorEntry> _replay;
    private readonly Action<string, string, int> _open;

    /// <param name="precise">精密モードで、前回と同じ始め方をする。</param>
    /// <param name="open">編集画面で開く。キャラのDEF、ファイル、行を渡す。</param>
    public ErrorPlaceView(ErrorLog errors, Action precise, Action<ErrorEntry> replay, Action<string, string, int> open)
    {
        InitializeComponent();
        (_errors, _precise, _replay, _open) = (errors, precise, replay, open);
        errors.SelectionChanged += Refresh;
        Loc.Current.PropertyChanged += (_, _) => Refresh();
        Refresh();
    }

    private void Refresh()
    {
        var entry = _errors.Selected;
        Body.Visibility = entry is null ? Visibility.Collapsed : Visibility.Visible;
        Empty.Visibility = entry is null ? Visibility.Visible : Visibility.Collapsed;
        if (entry is null) return;
        var (found, site) = (entry.Diagnosis, entry.Diagnosis.Site);
        File.Text = site?.File ?? Loc.Current["Err_NoSite"];
        LineText.Text = site?.Line is { } line ? Loc.Current.Format("Err_Line", line) : "";
        Certainty.Text = entry.Certainty;
        Certainty.Foreground = (Brush)FindResource(entry.IsCertain ? "Green" : "Run");
        Facts.Children.Clear();
        Facts.RowDefinitions.Clear();
        AddFact("Err_Character", found.Def is { } def ? Path.GetFileName(Path.GetDirectoryName(def)) + "/" + Path.GetFileName(def) : null);
        AddFact("Err_State", site?.State?.ToString());
        AddFact("Err_Controller", site?.Index is { } index ? Loc.Current.Format("Err_Nth", index + 1, site.Controller) : null);
        AddFact("Err_Header", site?.Header);
        AddFact("Err_Actor", entry.Actor);
        var borrowed = entry.Capture.Site is { IsBorrowed: true };
        Note.Text = !entry.IsCertain && site is not null ? Loc.Current[entry.IsWarning ? "Err_CandidateWarning" : found.Capture.GameTime is null ? "Err_CandidateLoading" : "Err_CandidateNote"] : borrowed ? Loc.Current["Err_Borrowed"] : "";
        Note.Visibility = Note.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        WhyText.Text = ErrorEntry.Why(found.Reason);
        FixText.Text = ErrorEntry.Fix(found.Reason);
        OpenFolder.IsEnabled = (site?.Path ?? found.Def) is not null;
        OpenLine.IsEnabled = Target() is not null;
        Replay.IsEnabled = System.IO.File.Exists(entry.Capture.Recording);
        // 場所がわかっている時と、試合の前のエラーには役に立たない。
        Precise.Visibility = entry.IsCertain || entry.IsWarning || entry.Capture.GameTime is null ? Visibility.Collapsed : Visibility.Visible;
    }

    private void AddFact(string name, string? value)
    {
        if (value is null) return;
        var row = Facts.RowDefinitions.Count;
        Facts.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var label = new TextBlock { Text = Loc.Current[name], Style = (Style)FindResource("FieldName") };
        var text = new TextBlock { Text = value, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 6) };
        Grid.SetRow(label, row);
        Grid.SetRow(text, row);
        Grid.SetColumn(text, 1);
        Facts.Children.Add(label);
        Facts.Children.Add(text);
    }

    /// <summary>ほかの候補を選んでいる時は、その行。</summary>
    private (string Def, string Path, int Line)? Target()
    {
        if (_errors.Shown is not { Path: { } path } site || !System.IO.File.Exists(path)) return null;
        var def = _errors.Selected?.Diagnosis.Def ?? (path.EndsWith(".def", StringComparison.OrdinalIgnoreCase) ? path : null);
        return def is null ? null : (def, path, site.Line ?? 1);
    }

    private void OnOpenLine(object sender, RoutedEventArgs e) { if (Target() is { } t) _open(t.Def, t.Path, t.Line); }

    private void OnOpenFolder(object sender, RoutedEventArgs e)
    {
        if (_errors.Selected?.Diagnosis is { } found && (found.Site?.Path ?? found.Def) is { } path) App.Explore($"/select,\"{path}\"");
    }

    private void OnReplay(object sender, RoutedEventArgs e) { if (_errors.Selected is { } entry) _replay(entry); }
    private void OnPrecise(object sender, RoutedEventArgs e) => _precise();

    private void OnCopy(object sender, RoutedEventArgs e)
    {
        if (_errors.Selected is not { } entry) return;
        // ほかのソフトがクリップボードを使っている間は失敗する。
        try { Clipboard.SetText(entry.ToText()); }
        catch (COMException x) { App.ShowProblem(new Message("Err_CopyFailed", x.Message)); }
    }
}
