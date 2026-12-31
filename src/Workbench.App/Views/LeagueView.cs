using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;
using Workbench.App.Sprites;
using Workbench.Debug;

namespace Workbench.App.Views;

/// <summary>「対戦設定」の、連続対戦と結果の欄。</summary>
public sealed class LeagueView
{
    /// <summary>リストの1試合。同じ内容の試合が2つあっても区別できるよう、中身では比べない。</summary>
    private sealed class Row(int no, MatchSetup setup)
    {
        public MatchSetup Setup => setup;
        public string No => $"{no}";
        public string Names { get; } = $"{Side(setup.P1, setup.P3)}  VS  {Side(setup.P2, setup.P4)}";
        public string Detail { get; } = Loc.Current.Format("League_RowDetail", setup.Stage, setup.Rounds ?? 1, string.Join(" / ", setup.Players().Select(p => p.Player.Color))) + (setup.Time is { } time ? "  " + (time == 0 ? Loc.Current["League_RowNoTime"] : Loc.Current.Format("League_RowTime", time)) : "");
        public override string ToString() => $"{no}  {Names}";

        private static string Side(PlayerSetup player, PlayerSetup? partner) => partner is null ? Of(player) : $"{Of(player)} + {Of(partner)}";
        private static string Of(PlayerSetup player) => $"{MatchSetups.Short(player.Character)} ({Loc.Current[player.IsAi ? "Setup_Ai" : "League_Human"]})";
    }

    private static readonly int?[] Limits = [3, 5, 10, 20, null];

    private readonly LeagueRunner _runner;
    private readonly QuickVsView _quick;
    private readonly AppSettings _settings;
    private readonly Action _save;
    private readonly Func<MugenInstall?> _install;
    private readonly Action<ErrorEntry> _showError;
    private readonly MatchHost _match;
    private readonly Action<string> _openCharacter;
    private readonly OrderList _list = Ui.Id(new OrderList { MinHeight = 60, BorderThickness = default, Background = Brushes.Transparent }, "LeagueMatches");
    private readonly TextBlock _count = Ui.Plain("LeagueCount"), _progress = Ui.Plain("LeagueProgress"), _said = Ui.Plain("LeagueProblem");
    private readonly ListBox _results = Ui.Id(new ListBox { BorderThickness = default, Background = Brushes.Transparent, HorizontalContentAlignment = HorizontalAlignment.Stretch }, "LeagueResults");
    private readonly Button _start, _resume, _stop, _export, _replace, _remove, _clear;
    /// <summary>忘れたまま電源が切れないよう、MMTを開いている間だけ覚える。</summary>
    private readonly CheckBox _shutsDown;

    public LeagueView(LeagueRunner runner, MatchHost match, QuickVsView quick, AppSettings settings, Action save, Func<MugenInstall?> install, Action<ErrorEntry> showError, Action<string> openCharacter)
    {
        (_runner, _match, _quick, _settings, _save, _install, _showError, _openCharacter) = (runner, match, quick, settings, save, install, showError, openCharacter);
        var o = settings.League;
        _list.ItemTemplate = Ui.Template(() =>
        {
            var row = new FrameworkElementFactory(typeof(DockPanel));
            var no = Ui.TextCell(nameof(Row.No), 34, "SubFore");
            var names = new FrameworkElementFactory(typeof(StackPanel));
            names.AppendChild(Ui.TextCell(nameof(Row.Names)));
            names.AppendChild(Ui.TextCell(nameof(Row.Detail), brush: "SubFore"));
            row.AppendChild(no);
            row.AppendChild(names);
            return row;
        });
        _list.SelectionChanged += (_, _) => ShowButtons();
        _list.Moved += (moved, before) => Rearrange(moved, before);
        _list.Removing += Remove;
        _list.MouseDoubleClick += (_, e) => { if (e.ChangedButton == System.Windows.Input.MouseButton.Left) LoadToQuick(); };
        _list.ContextMenu = ListMenu();
        ScrollViewer.SetHorizontalScrollBarVisibility(_results, ScrollBarVisibility.Disabled);
        _start = Ui.Lead(Ui.Button("League_Start", Start));
        _resume = Ui.Button("League_Resume", Resume);
        _stop = Ui.Button("League_Stop", runner.Stop, "League_StopNote");
        _export = Ui.Button("League_Export", Export);

        var limits = Ui.Id(new ComboBox { Margin = Ui.Gap }, "LeagueLimit");
        foreach (var minutes in Limits) limits.Items.Add(new ComboBoxItem { Tag = minutes });
        limits.SelectedIndex = Math.Max(0, Array.IndexOf(Limits, o.Limit));
        limits.SelectionChanged += (_, _) => Change(x => x with { Limit = Limits[limits.SelectedIndex] });
        void ShowLimits() { foreach (ComboBoxItem item in limits.Items) item.Content = item.Tag is int n ? Loc.Current.Format("League_Minutes", n) : Loc.Current["League_NoLimit"]; }
        ShowLimits();

        _replace = Ui.Button("League_Replace", Replace, "League_ReplaceNote");
        _remove = Ui.Button("League_Remove", Remove);
        _clear = Ui.Button("League_Clear", Clear);
        var top = Ui.Stack(Ui.Wrap(Ui.Lead(Ui.Button("League_Add", () => { if (_quick.Read() is { } setup) Add([setup]); }, "League_AddNote")), _replace, _remove, _clear));
        var note = Ui.Plain();
        note.SetBinding(TextBlock.TextProperty, Loc.Bind("League_Note"));
        _shutsDown = Ui.Check("League_Shutdown", false, _ => { }, "League_ShutdownNote");
        var bottom = Ui.Stack(_count,
            Ui.Wrap(Ui.Check("League_Retry", o.Retry, on => Change(x => x with { Retry = on })), Ui.Check("League_Fast", o.Fast, on => Change(x => x with { Fast = on }))),
            Ui.Check("League_Restart", o.Restart, on => Change(x => x with { Restart = on }), "League_RestartNote"), _shutsDown,
            Ui.Field("League_Limit", limits), note, _said, Ui.Wrap(_start, _resume, _stop));
        _said.Foreground = (Brush)Application.Current.Resources["Red"];
        DockPanel.SetDock(top, Dock.Top);
        DockPanel.SetDock(bottom, Dock.Bottom);
        bottom.Margin = new Thickness(0, 8, 0, 0);
        Setup = Ui.Fill(new DockPanel { Margin = new Thickness(10, 8, 10, 4) }, top, bottom, _list);

        var foot = Ui.Wrap(_export);
        DockPanel.SetDock(_progress, Dock.Top);
        DockPanel.SetDock(foot, Dock.Bottom);
        Results = Ui.Fill(new DockPanel { Margin = new Thickness(10, 6, 10, 2) }, _progress, foot, _results);

        quick.Adding += Add;
        runner.Changed += ShowResults;
        runner.Completed += () => { if (_shutsDown.IsChecked == true && !PowerOff.Ask(Window.GetWindow(Setup))) _shutsDown.IsChecked = false; };
        Loc.Current.PropertyChanged += (_, _) => { ShowLimits(); ShowMatches(); ShowResults(); };
        ShowMatches();
        ShowResults();
    }

    public FrameworkElement Setup { get; }
    public FrameworkElement Results { get; }

    private List<MatchSetup> Matches => _settings.League.Matches;
    private List<Row> Chosen => _list.Chosen.ConvertAll(r => (Row)r);

    private void Change(Func<LeagueOptions, LeagueOptions> change)
    {
        _settings.League = change(_settings.League);
        _save();
    }

    // ---- リスト ----

    /// <param name="chosen">選んでおく行の番号。</param>
    private void ShowMatches(IEnumerable<int>? chosen = null)
    {
        var rows = Matches.Select((m, i) => new Row(i + 1, m)).ToList();
        _list.ItemsSource = rows;
        if (chosen?.Select(i => (object)rows[i]).ToList() is { Count: > 0 } those)
        {
            _list.Choose(those);
            _list.ScrollIntoView(those[^1]);
        }
        _count.Text = rows.Count == 0 ? Loc.Current["League_NoMatches"] : Loc.Current.Format("League_Count", rows.Count);
        ShowButtons();
    }

    private void Use(List<MatchSetup> matches, IEnumerable<int>? chosen = null)
    {
        Change(x => x with { Matches = matches });
        ShowMatches(chosen);
    }

    private void Add(List<MatchSetup> matches) => Use([.. Matches, .. matches], Enumerable.Range(Matches.Count, matches.Count).ToList());

    private void Rearrange(List<object> moved, int before)
    {
        var rows = OrderList.Rearrange([.. _list.Items.Cast<object>()], moved, before);
        Use(rows.ConvertAll(r => ((Row)r).Setup), moved.ConvertAll(rows.IndexOf));
    }

    private void Remove()
    {
        var gone = Chosen;
        Use([.. _list.Items.Cast<Row>().Except(gone).Select(r => r.Setup)]);
    }

    private void Clear() { if (App.Ask(new Message("League_ConfirmClear", Matches.Count))) Use([]); }

    private void Replace()
    {
        if (Chosen is not [var row] || _quick.Read() is not { } setup) return;
        var at = _list.Items.IndexOf(row);
        Use([.. Matches.Select((m, i) => i == at ? setup : m)], [at]);
    }

    private void Duplicate() => Add(Chosen.ConvertAll(r => r.Setup));

    /// <summary>直してから「置き換える」で戻せるよう、クイックVSに出す。</summary>
    private void LoadToQuick() { if (Chosen is [var row]) _quick.Fill(row.Setup); }

    private ContextMenu ListMenu()
    {
        var menu = new ContextMenu();
        menu.Items.Add(new MenuItem());
        menu.Opened += (_, _) =>
        {
            menu.Items.Clear();
            var chosen = Chosen;
            var one = chosen is [var only] ? only.Setup : null;
            foreach (var (number, player) in one is null ? [(1, null), (2, null)] : one.Players().Select(p => (p.Number, (PlayerSetup?)p.Player))) menu.Items.Add(QuickVsView.OpenItem(number, player?.Character, _openCharacter));
            menu.Items.Add(new Separator());
            Put("League_Load", LoadToQuick, one is not null);
            Put("League_Replace", Replace, one is not null);
            Put("League_Duplicate", Duplicate, chosen.Count > 0);
            menu.Items.Add(new Separator());
            Put("League_Remove", Remove, chosen.Count > 0, "Del");
        };
        return menu;

        void Put(string key, Action act, bool can, string shortcut = "")
        {
            var item = Ui.Id(Ui.Item(key, act, shortcut), "Menu_" + key);
            item.IsEnabled = can;
            menu.Items.Add(item);
        }
    }

    private void ShowButtons()
    {
        var count = _list.SelectedItems.Count;
        (_replace.IsEnabled, _remove.IsEnabled, _clear.IsEnabled) = (count == 1, count > 0, Matches.Count > 0);
        _start.IsEnabled = Matches.Count > 0 && !_runner.IsRunning;
    }

    // ---- 対戦 ----

    private void Start()
    {
        if (_install() is not { } install) return;
        // 途中のものを捨てる時だけ、たずねる。
        if (_runner.CanResume && !App.Ask(new Message("League_ConfirmStart"))) return;
        var options = _settings.League;
        // 設定に全部の試合が入っているので、結果の方には重ねて残さない。
        _runner.Start(install, new League(options with { Matches = [] }, "", 1, null, options.Matches.ConvertAll(m => new LeagueMatch { A = MatchSetups.Side(m.P1, m.P3), B = MatchSetups.Side(m.P2, m.P4), Setup = m })));
    }

    private void Resume() { if (_install() is { } install) _runner.Resume(install); }

    private void ShowResults()
    {
        var matches = _runner.League?.Matches ?? [];
        var done = matches.Count(m => m.Outcome != LeagueOutcome.Waiting);
        _progress.Text = matches.Count == 0 ? Loc.Current["League_Empty"] : Loc.Current.Format("League_Progress", done, matches.Count, matches.Count(m => m.Failures > 0));
        _said.Text = _runner.Problem ?? "";
        _said.Visibility = _runner.Problem is null ? Visibility.Collapsed : Visibility.Visible;
        // shortcut: 1試合ごとに全部の行を作り直す。数千試合で重くなるようなら、変わった行だけにする。
        _results.ItemsSource = matches.Select((m, i) => (m, i)).Select(x => new { No = $"{x.i + 1}", Match = x.m }).Select(x => Line(x.No, x.Match)).ToList();
        if (_runner.Current is { } now) _results.ScrollIntoView(_results.Items[matches.IndexOf(now)]);
        _resume.IsEnabled = _runner.CanResume;
        _stop.IsEnabled = _runner.IsRunning;
        _export.IsEnabled = done > 0;
        ShowButtons();
    }

    private ListBoxItem Line(string no, LeagueMatch match)
    {
        var isNow = match == _runner.Current;
        var (text, brush) = isNow ? (Loc.Current["League_Now"], "Run") : (Said(match), match.Outcome switch { LeagueOutcome.Failed => "Red", LeagueOutcome.Cut or LeagueOutcome.Unknown => "Run", LeagueOutcome.Waiting => "SubFore", _ => "Fore" });
        if (match.Failures > 0 && match.Outcome != LeagueOutcome.Failed) text += "  " + Loc.Current.Format("League_Failures", match.Failures);
        var number = new TextBlock { Text = no, Style = (Style)Application.Current.Resources["Sub"], Width = 34 };
        var names = new TextBlock { Text = $"{MatchSetups.Short(match.A)} - {MatchSetups.Short(match.B)}", TextTrimming = TextTrimming.CharacterEllipsis };
        var head = Ui.Fill(new DockPanel(), number, names);
        var row = Ui.Wrap(new TextBlock { Text = text, Foreground = (Brush)Application.Current.Resources[brush], Margin = new Thickness(34, 2, 10, 2), VerticalAlignment = VerticalAlignment.Center });
        if (match.Error is not null) row.Children.Add(Small("League_Cause", () => ShowCause(match)));
        if (match.Recording is { } path && File.Exists(path)) row.Children.Add(Small("League_Watch", () => { _runner.Stop(); _match.OpenReplay(path, match.Failures > 0 ? null : 0); }));
        var item = new ListBoxItem { Content = Ui.Stack(head, row), Style = (Style)Application.Current.Resources["ListItem"], ToolTip = $"{match.A} - {match.B}" };
        AutomationProperties.SetName(item, $"{no} {names.Text} {text}");
        return item;

        static Button Small(string key, Action press)
        {
            var button = Ui.Button(key, press);
            (button.Padding, button.Margin) = (new Thickness(8, 1, 8, 1), new Thickness(0, 0, 6, 3));
            return button;
        }
    }

    private static string Said(LeagueMatch match) => match.Outcome switch
    {
        LeagueOutcome.Side1 => Loc.Current.Format("League_Won", MatchSetups.Short(match.A), match.Score),
        LeagueOutcome.Side2 => Loc.Current.Format("League_Won", MatchSetups.Short(match.B), match.Score),
        LeagueOutcome.Draw => Loc.Current.Format("League_Draw", match.Score),
        LeagueOutcome.Cut => Loc.Current["League_Cut"] + (match.Score == "" ? "" : $" ({match.Score})"),
        var other => Loc.Current["League_" + other],
    };

    /// <summary>ツールを開き直したあとは、残しておいた説明だけを出す。</summary>
    private void ShowCause(LeagueMatch match)
    {
        if (_match.Errors.Items.FirstOrDefault(e => !e.IsWarning && match.Runs.Contains(e.Run)) is { } entry) _showError(entry);
        else App.ShowProblem(new Message("League_CauseText", MatchSetups.Short(match.A), MatchSetups.Short(match.B), match.Error));
    }

    private void Export()
    {
        if (_runner.League is not { } league) return;
        var dialog = new SaveFileDialog { Filter = "CSV (*.csv)|*.csv", FileName = $"league-{DateTime.Now:yyyyMMdd-HHmm}.csv" };
        if (dialog.ShowDialog(Window.GetWindow(Results)) != true) return;
        // = などで始まる文字を、表計算ソフトが式として動かさないよう、文字の印を付ける。
        static string Cell(string? text) => $"\"{((text ?? "").Trim() is ['=' or '+' or '-' or '@', ..] and var t ? "'" + t : (text ?? "").Trim()).Replace("\"", "\"\"")}\"";
        var lines = league.Matches.Select((m, i) => string.Join(",", $"{i + 1}", Cell(m.A), Cell(m.B), Cell(Said(m)), Cell(m.Score), $"{m.Failures}", Cell(m.Error)));
        // 表計算ソフトが日本語を読めるよう、印を付けて書く。
        try { File.WriteAllText(dialog.FileName, Loc.Current["League_Columns"] + "\r\n" + string.Join("\r\n", lines) + "\r\n", new UTF8Encoding(true)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { App.ShowProblem(new Message("Code_SaveFailed", dialog.FileName, e.Message)); }
    }
}
