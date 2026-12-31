using System.Windows;
using System.Windows.Controls;
using Workbench.Debug;

namespace Workbench.App.Views;

/// <summary>MUGENの文面と、ほかの候補。候補を選ぶと、その行がコードの欄に出る。</summary>
public partial class ErrorDetailView : UserControl
{
    private sealed record Item(SourceSite Site, string Place, string Why);

    private readonly ErrorLog _errors;
    private ErrorEntry? _entry;

    public ErrorDetailView(ErrorLog errors)
    {
        InitializeComponent();
        _errors = errors;
        errors.SelectionChanged += () => { if (errors.Selected != _entry) Refresh(); };
        Loc.Current.PropertyChanged += (_, _) => Refresh();
        Refresh();
    }

    private void Refresh()
    {
        _entry = _errors.Selected;
        EngineText.Text = _entry?.EngineText ?? "";
        TextArea.Visibility = EngineText.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        List<Suspect> others = _entry?.Diagnosis is { Others.Count: > 0, Site: { } site } found ? [new(site, found.Reason), .. found.Others] : [];
        OthersTitle.Text = Loc.Current[_entry is { IsCertain: true } ? "Err_Related" : "Err_AllCandidates"];
        OthersTitle.Visibility = Others.Visibility = others.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        Others.ItemsSource = others.ConvertAll(o => new Item(o.Site, ErrorEntry.Place(o.Site), ErrorEntry.Why(o.Reason)));
    }

    private void OnSelect(object sender, SelectionChangedEventArgs e) { if (Others.SelectedItem is Item item) _errors.Show(item.Site); }
}
