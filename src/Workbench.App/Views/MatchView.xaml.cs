using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Workbench.App.Sprites;
using Workbench.Debug;

namespace Workbench.App.Views;

/// <summary>実行中の試合の欄。</summary>
public partial class MatchView : UserControl
{
    private readonly MatchHost _match;
    private bool _showing;
    private readonly AppSettings _settings;
    private readonly Action<RecordingMode> _record;
    private readonly Action<bool> _auto;
    private readonly Action _launch, _again, _showError, _choose, _toggle, _arrange;
    private readonly Func<MugenInstall?> _install;

    public MatchView(MatchHost match, AppSettings settings, Action<bool> auto, Action launch, Action again, Action showError, Action choose, Action<RecordingMode> record, Action toggle, Func<MugenInstall?> install, Action arrange)
    {
        InitializeComponent();
        (_match, _launch, _again, _showError, _choose) = (match, launch, again, showError, choose);
        (_settings, _auto, _record, _toggle, _install, _arrange) = (settings, auto, record, toggle, install, arrange);
        _match.Changed += () => { if (this.IsSeen()) Refresh(); };
        IsVisibleChanged += (_, _) => { if (IsVisible) Refresh(); };
        Shortcuts.Current.PropertyChanged += (_, _) => Refresh();
        Refresh();
    }

    private void Refresh()
    {
        var running = _match.State == MatchState.Running;
        ShowRecording();
        Picture.Source = _match.Window;
        Launch.IsEnabled = _match.State == MatchState.Idle && _match.CanStart;
        Again.IsEnabled = _match.State == MatchState.Idle && _match.CanRepeat;
        End.IsEnabled = _match.State != MatchState.Idle;
        var install = _install();
        ArrangeSelect.IsEnabled = install is not null;
        // 起動した時にしか読まれないので、起動中は開かせない。
        Config.IsEnabled = install is not null && _match.State == MatchState.Idle;
        Config.Content = Loc.Current.Format("Match_OpenConfig", Path.GetFileName(install?.ConfigPath) ?? "mugen.cfg");
        Config.ToolTip = _match.State == MatchState.Idle ? install?.ConfigPath : Loc.Current["Match_ConfigBusy"];
        Badge.Visibility = running ? Visibility.Visible : Visibility.Collapsed;
        var failed = running && _match.Message is not null;
        Badge.Background = (Brush)FindResource(failed ? "Red" : _match.IsPaused ? "Run" : "Green");
        BadgeText.Text = Loc.Current[failed ? "Match_Error" : _match.IsPaused ? "Match_Paused" : _match.Live is { GameTime: > 0 } || !_match.CanReadValues ? "Match_Running" : "Match_Before"];
        ShowError.Visibility = _match.HasNewError ? Visibility.Visible : Visibility.Collapsed;
        ShowControls();
        Frame.BorderBrush = _match.HasFocus ? (Brush)FindResource("Accent") : Brushes.Black;
        // 映像は文字より手前に出るので、映像がある間の文はすべて下の欄に出す。
        Notice.Text = running ? "" : _match.State == MatchState.Starting ? Loc.Current["Match_Starting"] : (_match.Message ?? new Message("Match_Idle")).ToString();
        Hint.Text = _match.Message is { } said && _match.State != MatchState.Idle ? said.ToString()
            : _match.NeedsFront && _match.State != MatchState.Idle ? Loc.Current["Match_NeedsFront"]
            : running ? Loc.Current[_match.HasFocus ? "Match_Focused" : "Match_ClickToPlay"] : "";
    }

    private void ShowRecording()
    {
        var last = _match.LastRecording is { } path && System.IO.File.Exists(path);
        WatchRecording.Content = Loc.Current[_match.IsRecording ? "Replay_StopAndWatch" : "Replay_WatchLast"];
        WatchRecording.IsEnabled = last;
        _showing = true;
        RecordDialog.Allow(Rebuild, _match.CanRebuild);
        if (!Recording.IsDropDownOpen) Recording.SelectedIndex = (int)_match.Usable(_settings.Recording);
        AutoRecord.IsChecked = _settings.AutoRecord;
        _showing = false;
        var (idle, on) = (_match.State == MatchState.Idle, _match.RecordingOn);
        var rolling = on && _match.IsRecording;
        RecordButton.IsEnabled = _match.CanReadValues;
        RecordButton.Content = Loc.Current[rolling ? "Rec_On" : on ? "Rec_Armed" : "Rec_Start"];
        RecordButton.ToolTip = Shortcuts.Current[Shortcuts.Record + (rolling ? " Rec_OnNote" : on ? " Rec_ArmedNote" : " Rec_StartNote")];
        if (on) RecordButton.Foreground = (Brush)FindResource("Red");
        else RecordButton.ClearValue(ForegroundProperty);
        var state = !_match.CanReadValues ? idle ? "" : "Rec_StateUnknown" : rolling ? "Rec_StateOn" : idle ? on ? "Rec_StateNext" : "" : !on ? "Rec_StateOff" : _match.IsPaused ? "Rec_StatePaused" : "Rec_StateWaiting";
        RecordingState.Text = _match.RecordingProblem?.ToString() ?? (state.Length == 0 ? "" : Loc.Current.Format(state, Shortcuts.Current[Shortcuts.Record]));
        RecordingState.Visibility = RecordingState.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        // 「実行中」とだけ見て、記録していると思い込まないように。
        RecordingState.Foreground = (Brush)FindResource(idle ? "SubFore" : rolling ? "Red" : "Run");
    }

    private void ShowControls()
    {
        Controls.IsEnabled = _match.Control is not null;
        PauseButton.Content = Loc.Current[_match.IsPaused ? "Match_Resume" : "Match_Pause"];
        _showing = true;
        // MUGENのキー (Ctrl+D など) で切り替えた時も、ここに表れる。
        DebugText.IsChecked = _match.Control is { DebugText: true };
        DebugText.IsEnabled = _match.Control is { DebugAllowed: true };
        Boxes.IsChecked = _match.Control is { Boxes: true };
        if (_match.Control is not null && !Speed.IsDropDownOpen) Speed.SelectedItem = Speed.Items.Cast<ComboBoxItem>().First(i => Tagged(i) == (_match.Control.Fast ? -1 : _match.Interval));
        _showing = false;
    }

    private static int Tagged(ComboBoxItem item) => int.Parse((string)item.Tag, System.Globalization.CultureInfo.InvariantCulture);

    private void OnSpeed(object sender, SelectionChangedEventArgs e)
    {
        if (_showing || _match is null || Speed.SelectedItem is not ComboBoxItem item) return;
        var interval = Tagged(item);
        _match.SetFast(interval < 0);
        _match.SetSpeed(Math.Max(0, interval));
    }

    private void OnWatchRecording(object sender, RoutedEventArgs e) { if (_match.LastRecording is { } path) _match.OpenReplay(path, null); }
    private void OnRecording(object sender, SelectionChangedEventArgs e) { if (!_showing) _record((RecordingMode)Recording.SelectedIndex); }
    private void OnAutoRecord(object sender, RoutedEventArgs e) => _auto(AutoRecord.IsChecked == true);
    private void OnRecordButton(object sender, RoutedEventArgs e) => _toggle();
    private void OnChooseRecording(object sender, RoutedEventArgs e) => _choose();
    private void OnPause(object sender, RoutedEventArgs e) { if (_match.IsPaused) _match.Resume(); else _match.Pause(); }
    private void OnStep(object sender, RoutedEventArgs e) => _match.Step();
    private void OnDebugText(object sender, RoutedEventArgs e) { if (!_showing) _match.SetDebugText(DebugText.IsChecked == true); }
    private void OnBoxes(object sender, RoutedEventArgs e) { if (!_showing) _match.SetBoxes(Boxes.IsChecked == true); }
    private void OnPictureMouseDown(object sender, MouseButtonEventArgs e) => _match.Focus();
    private void OnLaunch(object sender, RoutedEventArgs e) => _launch();
    private void OnAgain(object sender, RoutedEventArgs e) => _again();
    private void OnShowError(object sender, RoutedEventArgs e) => _showError();
    private void OnArrange(object sender, RoutedEventArgs e) => _arrange();

    private void OnConfig(object sender, RoutedEventArgs e)
    {
        if (_install() is not { } install) return;
        // このツールを通さずに起動したゲームもある。
        if (install.IsRunning()) { App.ShowProblem(new Message("Match_ConfigBusy")); return; }
        if (!File.Exists(install.ConfigPath)) { App.ShowProblem(new Message("Match_NoConfig", install.ConfigPath)); return; }
        // 関連付けで開くと、.lua は実行されることがある。
        Process.Start(Path.Combine(Environment.SystemDirectory, "notepad.exe"), [install.ConfigPath]);
    }

    private void OnEnd(object sender, RoutedEventArgs e) => _match.Stop();
}
