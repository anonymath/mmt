using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using Workbench.App.Sprites;
using Workbench.Debug;

namespace Workbench.App.Views;

/// <summary>記録の中から、選んだキャラが決めた状況になったフレームを探す。</summary>
public sealed class SearchView : DockPanel
{
    private sealed record Row(FoundFrames Found, string Frames, string Value, int PlayerId);

    private readonly MatchHost _match;
    private readonly ComboBox _target = Ui.Id(new ComboBox { Margin = new Thickness(0, 0, 0, 6) }, "SearchTarget");
    private readonly ComboBox _trigger = ConditionsView.TriggerBox("SearchTrigger");
    private readonly ComboBox _operator = Ui.Id(new ComboBox { ItemsSource = StopCondition.Operators, SelectedIndex = 0, Width = 62, Margin = new Thickness(6, 0, 6, 6) }, "SearchOperator");
    private readonly TextBox _value = Ui.Id(new TextBox { Width = 84, Margin = new Thickness(0, 0, 0, 6) }, "SearchValue");
    private readonly Button _go;
    private readonly TextBlock _note = Ui.Plain("SearchNote");
    private readonly ListView _list = Ui.Id(new ListView { BorderThickness = new Thickness(0) }, "SearchResults");
    private ReplayPlayer? _shown;
    private bool _isBusy;
    private Message _said = new("Search_Note");

    public SearchView(MatchHost match)
    {
        _match = match;
        Margin = new Thickness(10, 8, 10, 8);
        _trigger.Text = "stateno";
        _go = Ui.Lead(Ui.Button("Search_Go", Search));
        _value.KeyDown += (_, e) => { if (e.Key == Key.Enter && _go.IsEnabled) Search(); };
        SetDock(_value, Dock.Right);
        SetDock(_operator, Dock.Right);
        SetDock(_go, Dock.Left);
        var form = Ui.Stack(_target, Ui.Fill(new DockPanel(), _value, _operator, _trigger), Ui.Fill(new DockPanel(), _go, _note));
        SetDock(form, Dock.Top);
        _list.ItemContainerStyle = (Style)FindResource("Row");
        var columns = new GridView();
        void Column(string header, double width, string path)
        {
            var column = new GridViewColumn { Width = width, DisplayMemberBinding = new Binding(path) };
            var title = new GridViewColumnHeader();
            title.SetBinding(ContentControl.ContentProperty, Loc.Bind(header));
            column.Header = title;
            columns.Columns.Add(column);
        }
        Column("Search_Frames", 150, nameof(Row.Frames));
        Column("Search_Value", 150, nameof(Row.Value));
        Column("Search_Player", 70, nameof(Row.PlayerId));
        _list.View = columns;
        _list.SelectionChanged += (_, _) => Open();
        // 同じ行をもう一度押しても、そのフレームへ戻る。
        _list.MouseLeftButtonUp += (_, e) => { if (e.OriginalSource is FrameworkElement { DataContext: Row }) Open(); };
        Ui.Fill(this, form, _list);
        match.Changed += () => { if (this.IsSeen()) Refresh(); };
        IsVisibleChanged += (_, _) => { if (IsVisible) Refresh(); };
        Loc.Current.PropertyChanged += (_, _) => { ShowFound(); Refresh(); };
        Refresh();
    }

    private void Refresh()
    {
        var player = _match.Replay;
        if (player != _shown || _target.Items.Count != (player?.Targets.Count ?? 0))
        {
            // 別の記録を開いても、同じキャラなら選んだままにする。
            var chosen = _target.SelectedItem;
            _target.ItemsSource = player?.Targets.ToList();
            _target.SelectedItem = chosen;
            if (_target.SelectedIndex < 0) _target.SelectedIndex = 0;
        }
        if (player != _shown)
        {
            (_shown, _said) = (player, new("Search_Note"));
            ShowFound();
        }
        _go.IsEnabled = player is { IsAnalyzed: true } && !_isBusy;
        _note.Text = (player is null ? new("Search_NoReplay") : _isBusy ? new("Search_Busy") : !player.IsAnalyzed ? new("Replay_Analyzing") : _said).ToString();
    }

    private async void Search()
    {
        if (_match.Replay is not { } player || _target.SelectedItem is not ReplayTarget target) return;
        var typed = _trigger.Text.Trim();
        var name = typed.Equals(StopCondition.Command, StringComparison.OrdinalIgnoreCase) ? StopCondition.Command : EntityValue.Normalize(typed);
        var condition = new StopCondition(true, default, 0, name ?? "", (string)_operator.SelectedItem, _value.Text.Trim().Trim('"'));
        if (name is null || !condition.IsValid)
        {
            _said = name is null ? new("Cond_BadName", typed) : new("Cond_Bad");
            Refresh();
            return;
        }
        _isBusy = true;
        Refresh();
        try { await player.Search(target, condition); }
        finally { _isBusy = false; }
        if (_match.Replay == player && player.Found is { } found) _said = found.Count == 0 ? new("Find_None") : new("Search_Count", found.Count);
        ShowFound();
        Refresh();
    }

    private void ShowFound() => _list.ItemsSource = _match.Replay?.Found?.ConvertAll(f => new Row(f,
        f.Start == f.End ? $"{f.Start + 1}F" : $"{f.Start + 1} - {f.End + 1}F  ({f.End - f.Start + 1})",
        f.From is { } from ? Loc.Current.Format("Search_Passed", from, f.Value) : $"{f.Value}", f.PlayerId));

    private void Open()
    {
        if (_list.SelectedItem is not Row row || _match.Replay is not { } player) return;
        _match.Select(row.PlayerId);
        player.Seek(row.Found.Start);
    }
}
