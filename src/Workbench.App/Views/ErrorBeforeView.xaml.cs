using System.Windows;
using System.Windows.Controls;
using Workbench.Debug;

namespace Workbench.App.Views;

/// <summary>異常が起きる直前の、1キャラの変化。古い順に並べ、最後が起きたフレーム。</summary>
public partial class ErrorBeforeView : UserControl
{
    private sealed record Row(int Time, int State, int? Anim, string Event);

    private readonly ErrorLog _errors;
    private ErrorEntry? _entry;
    private int[] _ids = [];

    public ErrorBeforeView(ErrorLog errors)
    {
        InitializeComponent();
        _errors = errors;
        // ほかの画面を見ている間は送れないので、表示された時にも最後の行を出す。
        Loaded += (_, _) => Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background, () => { if (List.SelectedItem is { } row) List.ScrollIntoView(row); });
        errors.SelectionChanged += () => { if (_errors.Selected != _entry) Refresh(); };
        Loc.Current.PropertyChanged += (_, _) => Refresh();
        Refresh();
    }

    private void Refresh()
    {
        _entry = _errors.Selected;
        var history = _entry?.Capture.History ?? [];
        Body.Visibility = history.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        Empty.Visibility = history.Count > 0 ? Visibility.Collapsed : Visibility.Visible;
        Empty.Text = Loc.Current[_entry is null ? "Err_NotSelected" : _entry.Capture.GameTime is null ? "Err_BeforeMatch" : "Err_NoHistory"];
        Who.Items.Clear();
        if (history.Count == 0) return;
        var entities = history[^1].Entities;
        _ids = [.. entities.Select(e => e.PlayerId)];
        foreach (var e in entities) Who.Items.Add(MatchLog.Describe(e));
        Who.SelectedIndex = Math.Max(0, Array.IndexOf(_ids, _entry!.Capture.Actor?.PlayerId ?? -1));
    }

    private void OnWho(object sender, SelectionChangedEventArgs e)
    {
        if (Who.SelectedIndex < 0 || _entry is null) return;
        var id = _ids[Who.SelectedIndex];
        var rows = new List<Row>();
        EntitySnapshot? last = null;
        foreach (var game in _entry.Capture.History)
        {
            if (MatchHost.Find(game, id) is not { } now) continue;
            rows.Add(new(game.GameTime, now.StateNo, now.AnimNo, string.Join(Loc.Current["Err_And"], Changes(last, now))));
            last = now;
        }
        // 落ちた時は、最後のフレームの処理の途中の値になっている。
        if (rows.Count > 0) rows[^1] = rows[^1] with { Event = string.Join(Loc.Current["Err_And"], new[] { rows[^1].Event, _entry.Title }.Where(t => t.Length > 0)) };
        List.ItemsSource = rows;
        if (rows.Count == 0) return;
        List.SelectedIndex = rows.Count - 1;
        List.ScrollIntoView(rows[^1]);
    }

    private static IEnumerable<string> Changes(EntitySnapshot? before, EntitySnapshot now)
    {
        if (before is null) yield break;
        if (before.StateNo != now.StateNo) yield return Loc.Current.Format("Err_StateChanged", before.StateNo, now.StateNo);
        if (before.StateOwnerId != now.StateOwnerId) yield return Loc.Current[now.StateOwnerId is null ? "Err_StateReturned" : "Err_StateTaken"];
        if (before.Life != now.Life) yield return $"life {before.Life} → {now.Life}";
        if (before.Power != now.Power) yield return $"power {before.Power} → {now.Power}";
        if (before.Ctrl != now.Ctrl) yield return $"ctrl {(now.Ctrl ? 1 : 0)}";
        for (var i = 0; i < now.Var.Length; i++) if (before.Var[i] != now.Var[i]) yield return $"var({i}) {before.Var[i]} → {now.Var[i]}";
    }
}
