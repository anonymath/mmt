using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using Workbench.App.Sprites;
using Workbench.Debug;

namespace Workbench.App.Views;

/// <summary>キャラとステージを選んで、すぐに1試合を始める。</summary>
public partial class QuickVsView : UserControl
{
    private readonly AppSettings _settings;
    private readonly Action<MatchSetup> _start;
    private readonly Action _openSettings, _save;
    private readonly Action<string> _openCharacter;
    private readonly Button _add, _reset;
    /// <summary>並べ替える前の、chars か select.def の中身。</summary>
    private List<string> _found = [];
    private readonly PlayerView _p1 = new(1), _p2 = new(2);
    private MugenInstall? _install;
    private Message? _problem;

    public QuickVsView(AppSettings settings, Action<MatchSetup> start, Action openSettings, Action save, Action<string> openCharacter)
    {
        InitializeComponent();
        (_settings, _start, _openSettings, _save, _openCharacter) = (settings, start, openSettings, save, openCharacter);
        Grid.SetColumn(_p2, 2);
        Sides.Children.Add(_p1);
        Sides.Children.Add(_p2);
        foreach (var side in new[] { _p1, _p2 })
        {
            side.Moved += Move;
            side.Removing += Remove;
            side.Menu = ListMenu(side);
        }
        var source = Ui.Combo("CharacterSource", ["Setup_FromChars", "Setup_FromSelect", "Setup_FromOwn"], (int)settings.CharacterSource, i => { _settings.CharacterSource = (CharacterSource)i; _save(); FindCharacters(); });
        source.SetBinding(ToolTipProperty, Loc.Bind("Setup_SourceNote"));
        (_add, _reset) = (Ui.Button("Setup_AddCharacters", AddCharacters), Ui.Button("Setup_ResetList", ResetList, "Setup_ResetListNote"));
        Ui.Fill(Listing, Ui.Field("Setup_Source", source), _add, _reset);
        Loc.Current.PropertyChanged += (_, _) => Show(_problem);
        Presets.ItemsSource = settings.Presets;
        if (settings.LastMatch is { } last) Fill(last);
        ShowPresetButtons();
    }

    /// <summary>一覧に出しているキャラ。</summary>
    public List<string> Characters { get; private set; } = [];
    /// <summary>まとめて連続対戦に足す。</summary>
    public event Action<List<MatchSetup>>? Adding;

    public string? ChosenStage => Stage.SelectedItem as string;
    public int? ChosenRounds => int.TryParse((Rounds.SelectedItem as ComboBoxItem)?.Content as string, out var n) ? n : null;
    public int? ChosenTime => Time.IsEnabled && (Time.SelectedItem as ComboBoxItem)?.Tag is string seconds ? int.Parse(seconds, System.Globalization.CultureInfo.InvariantCulture) : null;

    /// <summary>値の位置のわからない版のMUGENでは、制限時間を変えられない。</summary>
    public void AllowTime(bool can) => Time.IsEnabled = can;

    public void Fill(MatchSetup setup)
    {
        Team.SelectedIndex = setup.P3 is not null && setup.P4 is not null ? 1 : 0;
        (_p1.Main, _p2.Main) = (setup.P1, setup.P2);
        if (setup.P3 is { } p3) _p1.Partner = p3;
        if (setup.P4 is { } p4) _p2.Partner = p4;
        Rounds.SelectedItem = Rounds.Items.Cast<ComboBoxItem>().FirstOrDefault(i => i.Content as string == $"{setup.Rounds}") ?? Rounds.Items[0];
        Time.SelectedItem = Time.Items.Cast<ComboBoxItem>().FirstOrDefault(i => i.Tag as string == $"{setup.Time}") ?? Time.Items[0];
        if (Stage.Items.Contains(setup.Stage)) Stage.SelectedItem = setup.Stage;
    }

    /// <summary>使うMUGENが変わった時に、キャラとステージを探し直す。</summary>
    public async void Reload(MugenInstall? install)
    {
        if (install?.ExePath == _install?.ExePath && _install is not null) return;
        _install = install;
        NeedEngine.Visibility = install is null ? Visibility.Visible : Visibility.Collapsed;
        Form.Visibility = install is null ? Visibility.Collapsed : Visibility.Visible;
        if (install is null) return;
        Start.IsEnabled = false;
        Show(new Message("Setup_Loading"));
        try
        {
            var source = _settings.CharacterSource;
            var (characters, stages) = await Task.Run(() => (Find(install, source), install.Stages()));
            if (_install != install) return;
            _p1.Install = _p2.Install = install;
            _found = characters;
            ShowCharacters();
            // 探している間に選び直された。
            if (source != _settings.CharacterSource) FindCharacters();
            Stage.ItemsSource = stages;
            Stage.SelectedItem = stages.Contains(_settings.LastMatch?.Stage ?? "") ? _settings.LastMatch!.Stage : stages.FirstOrDefault();
            Show(null);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            if (_install == install) Show(new Message("Setup_ReadFailed", e.Message));
        }
        Start.IsEnabled = true;
    }

    // ---- キャラの一覧 ----

    private static List<string> Find(MugenInstall install, CharacterSource source) => source switch { CharacterSource.All => install.Characters(), CharacterSource.Registered => install.RegisteredCharacters(), _ => [] };

    private CharacterOrder Listed
    {
        get
        {
            var key = $"{_settings.CharacterSource}|{_install?.ExePath}";
            return _settings.CharacterLists.TryGetValue(key, out var list) && list is { Order: not null, Removed: not null } ? list : _settings.CharacterLists[key] = new();
        }
    }

    private bool IsOwn => _settings.CharacterSource == CharacterSource.Own;

    /// <summary>出すものを替えた。読み直すので、後から入れたキャラも出る。</summary>
    /// <summary>使うMUGENの中から、キャラを探し直す。</summary>
    public async void FindCharacters()
    {
        if (_install is not { } install) return;
        var source = _settings.CharacterSource;
        Show(new Message("Setup_Loading"));
        try
        {
            var found = await Task.Run(() => Find(install, source));
            if (_install != install || source != _settings.CharacterSource) return;
            _found = found;
            ShowCharacters();
            Show(source == CharacterSource.Registered && found.Count == 0 ? new Message("Setup_NoRegistered") : null);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            if (_install == install) Show(new Message("Setup_ReadFailed", e.Message));
        }
    }

    private void ShowCharacters()
    {
        var root = Path.Combine(_install?.Folder ?? "", "chars");
        Characters = IsOwn ? [.. Listed.Order.Where(c => File.Exists(Path.Combine(root, c)))] : Listed.Apply(_found);
        (_p1.Characters, _p2.Characters) = (Characters, Characters);
        _add.Visibility = IsOwn ? Visibility.Visible : Visibility.Collapsed;
        _reset.Visibility = !IsOwn && (Listed.Order.Count > 0 || Listed.Removed.Count > 0) ? Visibility.Visible : Visibility.Collapsed;
    }

    private void Move(List<string> moved, string? before, string? last)
    {
        var at = before is not null ? Characters.IndexOf(before) : last is not null ? Characters.IndexOf(last) + 1 : Characters.Count;
        Listed.Order = OrderList.Rearrange(Characters, moved, at);
        _save();
        ShowCharacters();
    }

    /// <summary>この一覧から外すだけで、ファイルも select.def も変えない。</summary>
    private void Remove(List<string> characters)
    {
        Listed.Order.RemoveAll(characters.Contains);
        if (!IsOwn) Listed.Removed = [.. Listed.Removed.Union(characters)];
        _save();
        ShowCharacters();
    }

    private void ResetList()
    {
        (Listed.Order, Listed.Removed) = ([], []);
        _save();
        ShowCharacters();
    }

    /// <summary>chars の中から、足すものを選んでもらう。</summary>
    private async void AddCharacters()
    {
        if (_install is not { } install) return;
        var search = Ui.Id(new TextBox { Margin = new Thickness(0, 0, 0, 6) }, "AddSearch");
        search.SetBinding(TagProperty, Loc.Bind("Setup_Search"));
        search.SetBinding(System.Windows.Automation.AutomationProperties.NameProperty, Loc.Bind("Setup_Search"));
        var list = Ui.Id(new SpriteListView.Rows { SelectionMode = SelectionMode.Extended, HorizontalContentAlignment = HorizontalAlignment.Stretch }, "AddList");
        ScrollViewer.SetHorizontalScrollBarVisibility(list, ScrollBarVisibility.Disabled);
        var note = Ui.Text("Setup_Loading");
        note.TextWrapping = TextWrapping.Wrap;
        note.Margin = new Thickness(0, 6, 0, 0);
        List<string> all = [];
        void ShowFound() => list.ItemsSource = all.Where(c => c.Contains(search.Text.Trim(), StringComparison.CurrentCultureIgnoreCase)).ToList();
        search.TextChanged += (_, _) => ShowFound();
        DockPanel.SetDock(search, Dock.Top);
        DockPanel.SetDock(note, Dock.Bottom);
        var window = Ui.Dialog("Setup_AddCharacters", Ui.Fill(new DockPanel(), search, note, list), "Setup_AddChosen", () =>
        {
            if (list.SelectedItems.Count == 0) return false;
            Listed.Order.AddRange(list.Items.Cast<string>().Where(list.SelectedItems.Contains));
            _save();
            ShowCharacters();
            return true;
        }, 480, 560, this, "Settings_Cancel");
        window.Loaded += async (_, _) =>
        {
            var already = Listed.Order.ToHashSet(StringComparer.OrdinalIgnoreCase);
            try { all = [.. (await Task.Run(install.Characters)).Where(c => !already.Contains(c))]; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { note.Text = Loc.Current.Format("Setup_ReadFailed", e.Message); return; }
            note.SetBinding(TextBlock.TextProperty, Loc.Bind("Setup_AddNote"));
            ShowFound();
        };
        window.ShowDialog();
    }

    private ContextMenu ListMenu(PlayerView side)
    {
        var menu = new ContextMenu();
        // 開くたびに作るので、中身がないと開かない。
        menu.Items.Add(new MenuItem());
        menu.Opened += (_, _) =>
        {
            menu.Items.Clear();
            var picked = side.Picked;
            foreach (var (number, player) in new[] { (1, _p1.Main), (2, _p2.Main) })
                menu.Items.Add(OpenItem(number, player?.Character, _openCharacter));
            var open = Ui.Id(Ui.Item("Setup_OpenPicked", () => _openCharacter(picked[0])), "Setup_OpenPicked");
            open.IsEnabled = picked.Count == 1;
            var remove = Ui.Id(Ui.Item("Setup_RemovePicked", () => Remove(picked), "Del"), "Setup_RemovePicked");
            remove.IsEnabled = picked.Count > 0;
            foreach (var item in new Control[] { open, new Separator(), remove, new Separator() }) menu.Items.Add(item);
            var robin = Ui.Id(Ui.Item("League_AddRobin", () => AddPairs([.. picked.SelectMany((a, i) => picked.Skip(i + 1).Select(b => (a, b)))])), "League_AddRobin");
            var first = _p1.Main?.Character;
            var one = Ui.Id(Ui.Item("League_AddOne", () => AddPairs([.. picked.Where(c => c != first).Select(c => (first!, c))])), "League_AddOne");
            (robin.IsEnabled, one.IsEnabled) = (picked.Count > 1 && ChosenStage is not null, first is not null && picked.Exists(c => c != first) && ChosenStage is not null);
            menu.Items.Add(robin);
            menu.Items.Add(one);
        };
        return menu;
    }

    /// <summary>「P1 (名前) のキャラクターデータを開く」。</summary>
    internal static MenuItem OpenItem(int number, string? character, Action<string> open)
    {
        var item = Ui.Id(new MenuItem { Header = Loc.Current.Format("Setup_OpenPlayer", number, character is null ? "-" : MatchSetups.Short(character)), IsEnabled = character is not null }, "Setup_OpenP" + number);
        item.Click += (_, _) => open(character!);
        return item;
    }

    private void AddPairs(List<(string A, string B)> pairs)
        => Adding?.Invoke(pairs.ConvertAll(p => new MatchSetup(new(p.A, IsAi: true), new(p.B, IsAi: true), ChosenStage!, ChosenRounds, Time: ChosenTime)));

    // ---- 対戦 ----

    private void Show(Message? problem)
    {
        _problem = problem;
        Problem.Text = problem?.ToString() ?? "";
    }

    private void OnChanged(object sender, SelectionChangedEventArgs e) => Show(null);
    private void OnOpenSettings(object sender, RoutedEventArgs e) => _openSettings();

    /// <summary>今の欄の内容。足りないものがあれば、それを知らせて null。</summary>
    public MatchSetup? Read()
    {
        var isTag = Team.SelectedIndex == 1;
        var problem = !_p1.NumbersAreValid || !_p2.NumbersAreValid ? "Setup_BadNumber"
            : _p1.Main is null || _p2.Main is null || ChosenStage is null ? "Setup_NeedChoice"
            : isTag && (_p1.Partner is null || _p2.Partner is null) ? "Setup_NeedPartner" : null;
        Show(problem is null ? null : new Message(problem));
        if (problem is not null) return null;
        var setup = new MatchSetup(_p1.Main!, _p2.Main!, ChosenStage!, ChosenRounds, isTag ? _p1.Partner : null, isTag ? _p2.Partner : null, ChosenTime);
        var kinds = setup.Players().Select(p => p.Player.Character).Distinct(StringComparer.OrdinalIgnoreCase).Count();
        // そのまま始めても、MUGENが「Player cache too small」で止まる。
        if (_p1.Install?.CharacterLimit() is not { } limit || kinds <= limit) return setup;
        Show(new Message("Setup_TooManyKinds", kinds, limit, kinds - 2));
        return null;
    }

    private void OnStart(object sender, RoutedEventArgs e)
    {
        if (Read() is { } setup) _start(setup);
    }
    private void OnTeam(object sender, SelectionChangedEventArgs e) { if (_p1 is not null) _p1.IsTag = _p2.IsTag = Team.SelectedIndex == 1; }

    private void OnPreset(object sender, SelectionChangedEventArgs e)
    {
        ShowPresetButtons();
        if (Presets.SelectedItem is SetupPreset preset) Fill(preset.Setup);
    }

    private void ShowPresetButtons() => RemovePreset.IsEnabled = Presets.SelectedItem is not null;

    private void OnSavePreset(object sender, RoutedEventArgs e)
    {
        if (Read() is not { } setup) return;
        var name = Ui.Id(new TextBox { Text = (Presets.SelectedItem as SetupPreset)?.Name ?? "", MaxLength = 60 }, "PresetName");
        name.SetBinding(System.Windows.Automation.AutomationProperties.NameProperty, Loc.Bind("Setup_PresetName"));
        var note = Ui.Text("Setup_PresetName");
        note.Margin = new Thickness(0, 0, 0, 6);
        var window = Ui.Dialog("Setup_PresetSave", Ui.Stack(note, name), "Tool_Save", () =>
        {
            if (name.Text.Trim() is not { Length: > 0 } text) return false;
            var at = _settings.Presets.FindIndex(p => p.Name == text);
            if (at >= 0) _settings.Presets[at] = new(text, setup);
            else _settings.Presets.Add(new(text, setup));
            ShowPresets(text);
            return true;
        }, 380, 190, this);
        window.ContentRendered += (_, _) => { name.Focus(); name.SelectAll(); };
        window.ShowDialog();
    }

    private void OnRemovePreset(object sender, RoutedEventArgs e)
    {
        if (Presets.SelectedItem is not SetupPreset preset || !App.Ask(new Message("Setup_PresetConfirm", preset.Name))) return;
        _settings.Presets.Remove(preset);
        ShowPresets(null);
    }

    private void ShowPresets(string? chosen)
    {
        Presets.ItemsSource = null;
        Presets.ItemsSource = _settings.Presets;
        Presets.SelectedItem = _settings.Presets.Find(p => p.Name == chosen);
        ShowPresetButtons();
        _save();
    }
}
