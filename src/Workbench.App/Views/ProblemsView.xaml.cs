using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Workbench.App.Sprites;
using Workbench.Formats;

namespace Workbench.App.Views;

/// <summary>見つかった書き方の問題と、書くのを助ける道具。</summary>
public partial class ProblemsView : UserControl
{
    private const int Limit = 2000;
    /// <summary>読み込みに失敗する、または必ず正しく動かない書き方。ほかは、動いているキャラにもよくある。</summary>
    private static readonly HashSet<string> Certain = ["type.unknown", "need", "def.missing", "cmd.many", "state.52", "state.140", "version", "fmt.bad", "fmt.many",
        "zss.token", "zss.twice", "zss.key", "zss.state", "zss.function", "zss.name", "zss.persistent", "zss.loop", "zss.unused", "zss.local"];

    private sealed record Row(Finding Finding, string Place, string Why, string Tip, Brush Color);

    private readonly CodeWorkspace _code;
    private readonly CodeArea _view;
    private readonly AppSettings _settings;
    private readonly Action _save;
    private readonly VisualContext _visual;
    private List<Finding>? _shown;

    /// <param name="save">設定を保存する。</param>
    public ProblemsView(CodeWorkspace code, CodeArea view, AppSettings settings, Action save, VisualContext visual)
    {
        InitializeComponent();
        (_code, _view, _settings, _save, _visual) = (code, view, settings, save, visual);
        code.MapChanged += () => { if (_shown != code.Current?.Findings) Refresh(); };
        code.Changed += ShowButtons;
        Loc.Current.PropertyChanged += (_, _) => Refresh();
        Refresh();
    }

    private void ShowButtons() => Insert.IsEnabled = Variables.IsEnabled = References.IsEnabled = PalFx.IsEnabled = Throw.IsEnabled = _code.Current is not null;

    private void Refresh()
    {
        ShowButtons();
        _shown = _code.Current?.Findings;
        if (_shown is null)
        {
            List.ItemsSource = null;
            Summary.Text = _code.Current is null ? "" : Loc.Current["Aid_Checking"];
            return;
        }
        var certain = _shown.FindAll(f => Certain.Contains(f.Rule));
        Summary.Text = Loc.Current.Format("Aid_Summary", certain.Count, _shown.Count - certain.Count);
        List.ItemsSource = certain.Concat(OnlyErrors.IsChecked == true ? [] : _shown.Except(certain)).Take(Limit).Select(ToRow).ToList();
    }

    private Row ToRow(Finding f)
    {
        var (why, fix) = (Loc.Current.Format("Why_" + f.Rule, f.Values), Loc.Current.Format("Fix_" + f.Rule, f.Values));
        return new(f, f.Line is { } line ? Loc.Current.Format("Err_Place", f.File, line) : f.File, why, $"{why}\n{Loc.Current["Err_Fix"]}: {fix}", (Brush)FindResource(Certain.Contains(f.Rule) ? "Red" : "Run"));
    }

    private void OnSelect(object sender, SelectionChangedEventArgs e)
    {
        if (List.SelectedItem is not Row row) return;
        _view.StopFollowing();
        _code.GoToNamed(row.Finding.File, row.Finding.Line ?? 1, focus: false);
    }

    private void OnScope(object sender, RoutedEventArgs e) { if (List is not null && _code is not null) Refresh(); }
    private async void OnPalFx(object sender, RoutedEventArgs e) { if (await _visual.Ready()) PalFxTool.Show(_visual, _view, this); }
    private async void OnThrow(object sender, RoutedEventArgs e) { if (await _visual.Ready()) ThrowTool.Show(_visual, _view, this); }
    private void OnTemplate(object sender, RoutedEventArgs e) => new TemplateWindow(_view, _settings, _save) { Owner = Window.GetWindow(this) }.ShowDialog();
    // コードを見ながら使えるよう、開いたまま編集できる窓にする。
    private void OnVariables(object sender, RoutedEventArgs e) => new UsedVariablesWindow(_code, _settings, _save) { Owner = Window.GetWindow(this) }.Show();
    private void OnReferences(object sender, RoutedEventArgs e) => new ReferencesWindow(_code, _view.Active.CaretState?.Number) { Owner = Window.GetWindow(this) }.Show();
}
