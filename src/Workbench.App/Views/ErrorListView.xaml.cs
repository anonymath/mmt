using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Threading;

namespace Workbench.App.Views;

/// <summary>起きたエラーの一覧。新しいものを上に置く。</summary>
public partial class ErrorListView : UserControl
{
    private readonly ErrorLog _errors;
    private readonly ListCollectionView _view;

    public ErrorListView(ErrorLog errors)
    {
        InitializeComponent();
        _errors = errors;
        List.ItemsSource = _view = new ListCollectionView(errors.Items) { Filter = o => ShowWarnings.IsChecked == true || !((ErrorEntry)o).IsWarning };
        errors.SelectionChanged += () => List.SelectedItem = errors.Selected;
        errors.Items.CollectionChanged += (_, _) => ShowEmpty();
        // この画面を開く前に起きたエラーも出す。
        List.SelectedItem = errors.Selected;
        ShowEmpty();
        Loc.Current.PropertyChanged += (_, _) => RefreshItems();
        // 警告の回数は増え続けるので、見えている間だけ更新する。
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        timer.Tick += (_, _) => RefreshItems();
        IsVisibleChanged += (_, _) => { timer.IsEnabled = IsVisible; if (IsVisible) RefreshItems(); };
    }

    private void RefreshItems() { foreach (var item in _errors.Items) item.Refresh(); }
    private void ShowEmpty() => Empty.Visibility = _view.IsEmpty ? Visibility.Visible : Visibility.Collapsed;

    private void OnFilter(object sender, RoutedEventArgs e)
    {
        if (_view is null) return;
        _view.Refresh();
        ShowEmpty();
    }

    private void OnSelect(object sender, SelectionChangedEventArgs e) { if (List.SelectedItem is ErrorEntry entry) _errors.Select(entry); }
    private void OnClear(object sender, RoutedEventArgs e) => _errors.Clear();
}
