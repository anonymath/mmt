using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Workbench.Formats;

namespace Workbench.App;

/// <summary>一覧に出す、コードの中の1か所。</summary>
internal sealed record PlaceRow(CodePlace Place)
{
    public string Title => $"{Loc.Current.Format("Err_Place", Place.File, Place.Line)}   {(Place.State is { } s ? $"[{s}]   " : "")}{Place.Text}";
    public override string ToString() => Title;
}

/// <summary>キャラが使っている変数と、その場所、付けた名前。</summary>
public partial class UsedVariablesWindow : Window
{
    private sealed record Row(VariableUse Use, string? Name)
    {
        public string Title => Use.Name + (Name is null ? "" : "  " + Name) + $"  ({Use.Places.Count})";
        public override string ToString() => Title;
    }

    private readonly CodeWorkspace _code;
    private readonly AppSettings _settings;
    private readonly Action _save;
    private readonly string _def;
    private List<VariableUse> _uses = [];
    private bool _isShowing;

    public UsedVariablesWindow(CodeWorkspace code, AppSettings settings, Action save)
    {
        InitializeComponent();
        (_code, _settings, _save, _def) = (code, settings, save, code.Current!.DefPath);
        code.MapChanged += Refresh;
        Closed += (_, _) => code.MapChanged -= Refresh;
        Refresh();
    }

    private async void Refresh()
    {
        if (_code.Current?.DefPath != _def || _code.Map is not { } map) return;
        _uses = await Task.Run(map.Variables);
        Show(List.SelectedItem is Row row ? row.Use.Name : null);
    }

    private void Show(string? select)
    {
        var names = _settings.VariableNames.GetValueOrDefault(_def);
        _isShowing = true;
        var rows = _uses.ConvertAll(u => new Row(u, names?.GetValueOrDefault(u.Name)));
        List.ItemsSource = rows;
        List.SelectedItem = rows.Find(r => r.Use.Name == select) ?? rows.FirstOrDefault();
        Places.ItemsSource = (List.SelectedItem as Row)?.Use.Places.ConvertAll(p => new PlaceRow(p));
        _isShowing = false;
        VarName.Text = (List.SelectedItem as Row)?.Name ?? "";
        VarName.IsEnabled = List.SelectedItem is not null;
        Free.Text = Loc.Current.Format("Vars_Free", Unused("var", 60), Unused("fvar", 40));
    }

    /// <summary>空いている番号。続いた番号はまとめる。</summary>
    private string Unused(string kind, int count)
    {
        var used = _uses.Where(u => u.Kind == kind).Select(u => u.Number).ToHashSet();
        List<string> parts = [];
        for (var i = 0; i < count; i++)
        {
            if (used.Contains(i)) continue;
            var from = i;
            while (i + 1 < count && !used.Contains(i + 1)) i++;
            parts.Add(from == i ? $"{i}" : $"{from}-{i}");
        }
        return parts.Count == 0 ? "-" : string.Join(", ", parts);
    }

    private void SaveName()
    {
        if (List.SelectedItem is not Row row) return;
        var name = VarName.Text.Trim();
        if (name == (row.Name ?? "")) return;
        if (!_settings.VariableNames.TryGetValue(_def, out var names)) _settings.VariableNames[_def] = names = [];
        if (name.Length == 0) names.Remove(row.Use.Name);
        else names[row.Use.Name] = name;
        _save();
        Show(row.Use.Name);
    }

    private void OnSelect(object sender, SelectionChangedEventArgs e) { if (!_isShowing) Show((List.SelectedItem as Row)?.Use.Name); }
    private void OnPlace(object sender, SelectionChangedEventArgs e) { if (!_isShowing && Places.SelectedItem is PlaceRow row) _code.GoToNamed(row.Place.File, row.Place.Line, focus: false); }
    private void OnNamed(object sender, KeyboardFocusChangedEventArgs e) => SaveName();
    private void OnNameKey(object sender, KeyEventArgs e) { if (e.Key == Key.Enter) SaveName(); }
    private void OnClose(object sender, RoutedEventArgs e) => Close();
}
