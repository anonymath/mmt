using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace Workbench.App.Views;

/// <summary>記録の再生の操作。</summary>
public partial class ReplayBar : UserControl
{
    private MatchHost? _match;
    private string? _said;
    private ReplayPlayer? _shown;

    private Action<double>? _keepVolume;

    public ReplayBar()
    {
        InitializeComponent();
        MouseEnter += (_, _) => TimelineView.Near = Timeline;
        MouseLeave += (_, _) => { if (TimelineView.Near == Timeline && !IsKeyboardFocusWithin) TimelineView.Near = null; };
        IsKeyboardFocusWithinChanged += (_, _) =>
        {
            if (IsKeyboardFocusWithin) TimelineView.Near = Timeline;
            else if (TimelineView.Near == Timeline && !IsMouseOver) TimelineView.Near = null;
        };
    }

    public void Connect(MatchHost match, AppSettings settings, Action save)
    {
        _match = match;
        Volume.Value = match.Volume;
        _keepVolume = value => { match.Volume = settings.ReplayVolume = value; save(); };
    }

    private void OnVolume(object sender, RoutedPropertyChangedEventArgs<double> e) => _keepVolume?.Invoke(e.NewValue);

    public void Refresh()
    {
        if (_match?.Replay is not { } player) { Timeline.Show(null, 0); return; }
        if (player != _shown) (_shown, _said) = (player, null);
        Timeline.Show(player, _match.Selected?.PlayerId ?? 0);
        PlayButton.Content = Loc.Current[player.IsPlaying ? "Replay_Stop" : "Replay_Play"];
        BackButton.IsEnabled = player.Frame > 0;
        ForwardButton.IsEnabled = player.Frame < player.Count - 1;
        FindPrevious.IsEnabled = FindNext.IsEnabled = player.IsAnalyzed;
        if (!Position.IsKeyboardFocused) Position.Text = $"{player.Frame + 1}";
        Length.Text = Loc.Current.Format("Replay_Length", player.Count, player.Count / 60 / 60, player.Count / 60 % 60);
        SaveGif.IsEnabled = ClearRange.IsEnabled = player.Range is not null;
        RangeText.Text = player.Range is { } range ? Loc.Current.Format("Replay_Range", range.From + 1, range.To + 1, range.To - range.From + 1, (range.To - range.From + 1) / 60.0) : Loc.Current["Replay_NoRange"];
        Note.Text = _said is not null ? Loc.Current[_said]
            : player.IsProblemFrame ? Loc.Current["Replay_ProblemFrame"]
            : !player.IsAnalyzed ? Loc.Current["Replay_Analyzing"]
            : Loc.Current["Replay_Legend"];
    }

    private void Do(Action<ReplayPlayer> action)
    {
        _said = null;
        if (_match?.Replay is { } player) action(player);
    }

    private void OnPlay(object sender, RoutedEventArgs e) => Do(p => { if (p.IsPlaying) p.Pause(); else p.Play(); });
    private void OnBack(object sender, RoutedEventArgs e) => Do(p => p.Step(-1));
    private void OnForward(object sender, RoutedEventArgs e) => Do(p => p.Step(1));

    private void OnSpeed(object sender, SelectionChangedEventArgs e)
    {
        if (ReplaySpeed.SelectedItem is ComboBoxItem { Tag: string rate }) Do(p => p.SetRate(double.Parse(rate, CultureInfo.InvariantCulture)));
    }

    private void OnPosition(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && int.TryParse(Position.Text, out var frame)) Do(p => p.Seek(frame - 1));
    }

    private void OnFindPrevious(object sender, RoutedEventArgs e) => Find(-1);
    private void OnFindNext(object sender, RoutedEventArgs e) => Find(1);

    private void Find(int direction)
    {
        if (_match?.Replay is not { } player) return;
        var kind = Enum.Parse<FindKind>((string)((ComboBoxItem)FindWhat.SelectedItem).Tag);
        if (kind == FindKind.Condition && player.Found is null || kind == FindKind.Variable && player.Watched is null)
        {
            _said = kind == FindKind.Condition ? "Find_NoCondition" : "Find_NoVariable";
            Refresh();
            return;
        }
        var found = player.Find(kind, direction, _match.Selected?.PlayerId ?? 0);
        _said = found is null ? "Find_None" : null;
        if (found is { } frame) player.Seek(frame);
        Refresh();
    }

    private void OnSaveGif(object sender, RoutedEventArgs e) => Save(isGif: true);
    private void OnSaveAvi(object sender, RoutedEventArgs e) => Save(isGif: false);
    private void OnClearRange(object sender, RoutedEventArgs e) => Do(p => p.ClearRange());

    private void Save(bool isGif) => Do(p =>
    {
        if (p.IsPlaying) p.Pause();
        MovieExport.Show(isGif, p.Path, p.Range, _match!.SceneFiles, this);
    });

    private void OnClose(object sender, RoutedEventArgs e) => _match?.CloseReplay();
}
