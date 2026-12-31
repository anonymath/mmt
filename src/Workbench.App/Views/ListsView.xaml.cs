using System.Windows;
using System.Windows.Controls;
using Workbench.App.Sprites;
using Workbench.Debug;

namespace Workbench.App.Views;

/// <summary>player、explod、projectile の一覧と、試合を止める条件。</summary>
public partial class ListsView : UserControl
{
    private sealed record ObjectRow(int Id, int OwnerId, int? Anim, string Pos, string Left);

    private readonly MatchHost _match;
    private readonly MatchValues _values;
    private bool _showing;

    public ListsView(MatchHost match, MatchValues values, AppSettings settings, Action save)
    {
        (_match, _values) = (match, values);
        InitializeComponent();
        // 記録を見返す時は「条件で探す」の欄を使う。
        if (values.IsReplay) ConditionTab.Visibility = Visibility.Collapsed;
        else ConditionPane.Content = new ConditionsView(match, settings, save);
        _match.Changed += () => { if (this.IsSeen()) Show(); };
        IsVisibleChanged += (_, _) => { if (IsVisible) Show(); };
        Loc.Current.PropertyChanged += (_, _) => Show();
        Show();
    }

    private void OnTab(object sender, RoutedEventArgs e)
    {
        if (ConditionPane is not null) Show();
    }

    private void Show()
    {
        var game = _values.Snapshot;
        Players.Visibility = Seen(PlayerTab);
        Explods.Visibility = Seen(ExplodTab);
        Projectiles.Visibility = Seen(ProjectileTab);
        ConditionPane.Visibility = Seen(ConditionTab);
        _showing = true;
        if (PlayerTab.IsChecked == true)
        {
            Replace(Players, game?.Entities.ToList<object>() ?? []);
            Players.SelectedIndex = game is null || _values.Selected is not { } who ? -1 : game.Entities.ToList().FindIndex(p => p.PlayerId == who.PlayerId);
        }
        else if (ExplodTab.IsChecked == true)
            Replace(Explods, [.. game?.Explods.Select(x => new ObjectRow(x.Id, x.OwnerId, x.AnimNo, Pos(x.ScreenX, x.ScreenY), x.RemoveTime < 0 ? "-" : $"{x.RemoveTime - x.Age}")) ?? []]);
        else if (ProjectileTab.IsChecked == true)
            Replace(Projectiles, [.. game?.Projectiles.Select(x => new ObjectRow(x.ProjId, x.RootId, x.AnimNo, Pos(x.ScreenX, x.Y), "")) ?? []]);
        _showing = false;
        var count = PlayerTab.IsChecked == true ? Players.Items.Count : ExplodTab.IsChecked == true ? Explods.Items.Count : ProjectileTab.IsChecked == true ? Projectiles.Items.Count : 1;
        Empty.Text = count > 0 ? "" : Loc.Current[game is null ? "Lists_NoMatch" : "Lists_Empty"];
    }

    /// <summary>変わった行だけを差し替える。毎回作り直すと、スクロールと選択が飛ぶ。</summary>
    private static void Replace(ListView view, List<object> rows)
    {
        while (view.Items.Count > rows.Count) view.Items.RemoveAt(view.Items.Count - 1);
        for (var i = 0; i < rows.Count; i++)
        {
            if (i == view.Items.Count) view.Items.Add(rows[i]);
            else if (!SameRow(view.Items[i], rows[i])) view.Items[i] = rows[i];
        }
    }

    private static bool SameRow(object a, object b) => (a, b) is (EntitySnapshot x, EntitySnapshot y)
        ? (x.Slot, x.PlayerId, x.HelperId, x.ParentId, x.Name, x.StateNo) == (y.Slot, y.PlayerId, y.HelperId, y.ParentId, y.Name, y.StateNo)
        : a.Equals(b);

    private static string Pos(float x, float y) => $"{x:0}, {y:0}";
    private static Visibility Seen(RadioButton tab) => tab.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;

    private void OnPlayer(object sender, SelectionChangedEventArgs e)
    {
        if (!_showing && Players.SelectedItem is EntitySnapshot chosen) _match.Select(chosen.PlayerId);
    }
}
