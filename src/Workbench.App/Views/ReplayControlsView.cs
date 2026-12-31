using System.IO;
using System.Windows;
using System.Windows.Controls;
using Workbench.App.Sprites;

namespace Workbench.App.Views;

/// <summary>再生の操作の欄。画面の欄とは別のウインドウにもできる。</summary>
public sealed class ReplayControlsView : ScrollViewer
{
    private readonly MatchHost _match;
    private readonly ReplayBar _bar = new();
    private readonly TextBlock _notice = Ui.Plain("ReplayBarNotice"), _file = Ui.Plain(), _missing = Ui.Id(Ui.Plain(), "ReplayMissing");
    private readonly StackPanel _controls;

    /// <param name="openState">選んでいるキャラの、今のステートのコードを開く。</param>
    public ReplayControlsView(MatchHost match, AppSettings settings, Action save, Action openState)
    {
        _match = match;
        _bar.Connect(match, settings, save);
        (VerticalScrollBarVisibility, Focusable) = (ScrollBarVisibility.Auto, false);
        var state = Ui.Button("Replay_OpenState", openState, "Replay_OpenStateNote");
        DockPanel.SetDock(state, Dock.Right);
        _controls = Ui.Stack(_missing, _bar, Ui.Fill(new DockPanel(), state, _file));
        _controls.Margin = _notice.Margin = new Thickness(10, 7, 10, 7);
        Content = Ui.Fill(new Grid(), _controls, _notice);
        match.Changed += () => { if (this.IsSeen()) Refresh(); };
        IsVisibleChanged += (_, _) => { if (IsVisible) Refresh(); };
        Loc.Current.PropertyChanged += (_, _) => Refresh();
        Refresh();
    }

    private void Refresh()
    {
        var replay = _match.Replay;
        _controls.Visibility = replay is null ? Visibility.Collapsed : Visibility.Visible;
        _bar.Refresh();
        _missing.Text = replay is { Missing: { Count: > 0 } missing } ? Loc.Current.Format("Replay_Missing", string.Join(", ", missing)) : "";
        _missing.Visibility = _missing.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        _file.Text = replay is null ? "" : Path.GetFileName(replay.Path);
        _notice.Text = replay is null ? Loc.Current["Replay_NoBar"] : "";
    }
}
