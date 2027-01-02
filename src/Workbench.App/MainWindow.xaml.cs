using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using Microsoft.Win32;
using Workbench.App.Sprites;
using Workbench.App.Views;
using Workbench.Debug;
using Workbench.Formats;

namespace Workbench.App;

public partial class MainWindow : Window
{
    private readonly AppSettings _settings;
    private readonly MatchHost _match;
    private readonly QuickVsView _quickVs;
    private readonly CodeWorkspace _code;
    private readonly CodeArea _codeView;
    private readonly StateListView _states;
    private readonly VisualContext _visual;
    private readonly SpriteCommands _spriteCommands;
    private readonly AnimCommands _animCommands;
    private readonly SpriteListView _spriteList;
    private readonly PaletteSession _palettes, _spriteColors;
    private readonly AngleLook _angle = new();
    // 開くまで作らない。
    private readonly Lazy<DefView> _def;
    private readonly Lazy<CommandView> _commands;
    private readonly Lazy<SpriteCanvasView> _canvas;
    private readonly Lazy<SoundView> _sounds;
    private readonly Lazy<StoryView> _story;
    private readonly LeagueRunner _league;
    private readonly LeagueView _leagueView;
    private readonly UnsavedWork _unsaved;
    private readonly CharacterBackups _backups;
    private readonly HistoryStore _histories;
    private readonly Storage _storage;
    private readonly Dictionary<string, Screen> _screens = [];
    private readonly Docks _docks;
    /// <summary>この窓に出している画面と、その前に出していた画面。</summary>
    private string _current = "run", _before = "run";
    /// <summary>利用者が触っている窓の画面。元に戻すなどが効く相手。</summary>
    private string _front = "run";

    private sealed record Screen(RadioButton Button, ScreenView View);

    public MainWindow(AppSettings settings)
    {
        InitializeComponent();
        // どの版の話かが、画面の写しだけで分かるようにする。
        Title += " Ver" + System.Diagnostics.FileVersionInfo.GetVersionInfo(typeof(App).Assembly.Location).ProductVersion!.Split('+')[0];
        _settings = settings;
        _match = new MatchHost(Dispatcher) { SceneFiles = FilesOf, Volume = settings.ReplayVolume };
        _quickVs = new QuickVsView(settings, setup => StartMatch(setup), OpenSettings, SaveSettings, OpenListed);
        _code = new CodeWorkspace(settings, Dispatcher);
        _histories = new HistoryStore(settings.HistoryPlace);
        _codeView = new CodeArea(_code, _match);
        _states = new StateListView(_code, _match, settings, _codeView, OpenCharacter);
        _docks = new Docks(this, Area, Stored, settings, CreatePanel, id => !Docks.IsFile(id) || _codeView.CanOpen(id), id => { if (Docks.IsFile(id)) _codeView.UseFile(id); }, Switch, DressFloat, SetFront, OnPlaced);
        _codeView.Docks = _states.Docks = _docks;
        _docks.Saved += SaveSettings;
        _visual = new VisualContext(_code, Go) { Settings = settings, SaveSettings = SaveSettings };
        (_spriteCommands, _animCommands) = (new SpriteCommands(_visual), new AnimCommands(_visual));
        _spriteList = new SpriteListView(_visual, _spriteCommands);
        (_palettes, _spriteColors) = (new PaletteSession(_visual, settings, SaveSettings), new PaletteSession(_visual, settings, SaveSettings, followsSprite: true));
        _def = new(() => new DefView(_code, _visual, _palettes));
        _commands = new(() => new CommandView(_code, Go));
        _canvas = new(() => new SpriteCanvasView(_visual, _spriteCommands, _settings.SpriteLayers, _spriteColors, _angle));
        _sounds = new(() => new SoundView(_code, Go, _settings, SaveSettings));
        _story = new(() => new StoryView(_code));
        _match.SetConditions(settings.Conditions.Where(c => c.Enabled));
        _league = new LeagueRunner(_match, Path.Combine(settings.StatePlace, "league.json"));
        _leagueView = new LeagueView(_league, _match, _quickVs, settings, SaveSettings, () => Install, ShowErrorOf, OpenListed);
        _storage = new Storage(settings, _match, _league, _histories);
        _match.Ended += _storage.PruneRecordings;
        var limit = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        limit.Tick += (_, _) => WatchLimit();
        limit.Start();
        AppColors.Changed += ShowTheme;
        Closed += (_, _) => { limit.Stop(); AppColors.Changed -= ShowTheme; };
        _match.Ended += _storage.ConvertRecordings;
        // MUGENを開いたまま記録だけを終えた時も、すぐに縮める。
        _match.Recorded += _storage.ConvertRecordings;
        _code.Saved += _storage.PruneBackups;
        _code.Saved += _storage.PruneHistory;
        _backups = new CharacterBackups(settings, _code, _storage, this);
        _backups.Changed += () => BackupStatus.Text = _backups.Status?.ToString() ?? "";
        _unsaved = new UnsavedWork(settings.StatePlace, _code, () => { _codeView.KeepPlace(); return _current; }, _histories);
        _spriteList.Fill(SpriteMenu.Items.Add);
        FillAnimMenu();
        _codeView.ShowAnim = _visual.ShowAnim;
        _codeView.ShowSprite = ShowSprite;
        // 欄を分けると使う相手が替わるので、開くたびに作る。
        CodeMenu.Items.Add(new MenuItem());
        CodeMenu.SubmenuOpened += (_, _) => { CodeMenu.Items.Clear(); _codeView.Active.FillFolds((key, shortcut, action) => AddItem(CodeMenu, key, shortcut, action)); };
        foreach (var screen in ScreenDef.All)
        {
            var button = new RadioButton { Style = (Style)FindResource("ScreenButton"), GroupName = "screen" };
            button.SetBinding(ContentProperty, Loc.Bind("Screen_" + screen.Id));
            button.SetValue(System.Windows.Automation.AutomationProperties.AutomationIdProperty, "Screen_" + screen.Id);
            var view = new ScreenView(screen, _docks, settings);
            button.Checked += (_, _) =>
            {
                // 欄が全部ほかの所にある画面は、そちらを見せる。
                if (_docks.IsEmpty(screen.Id) && _docks.IsOut(Docks.IdOf(screen.Id, screen.Main)))
                {
                    _screens[_current].Button.IsChecked = true;
                    _docks.Reveal(Docks.IdOf(screen.Id, screen.Main));
                    SetFront(screen.Id);
                    return;
                }
                if (_current != screen.Id) _before = _current;
                _current = _front = screen.Id;
                Area.Content = view;
                OnShown(screen.Id);
            };
            _screens[screen.Id] = new(button, view);
            if (screen.Id is "dbg" or "rep")
            {
                button.ContextMenu = new ContextMenu { Items = { Ui.Id(Ui.Item("Tab_Layout", () => _docks.Reset(screen.Id)), "Tab_Layout") } };
                RightButtons.Children.Add(button);
                continue;
            }
            ScreenButtons.Children.Add(button);
            LetMove(button, screen.Id);
        }
        ArrangeTabs(settings.ScreenOrder);
        ViewMenu.SubmenuOpened += (_, _) => ListHidden();
        ViewMenu.Items.Add(Ui.Id(Ui.Item("Pane_Window", () => FloatScreen(_current)), "Pane_Window"));
        ViewMenu.Items.Add(Ui.Id(Ui.Item("Pane_AllBack", _docks.BackAll), "Pane_AllBack"));
        ViewMenu.Items.Add(Ui.Id(Ui.Item("Layout_Reset", () => _docks.Reset(_front)), "Layout_Reset"));
        ViewMenu.Items.Add(Ui.Id(Ui.Item("Layout_ResetAll", ResetLayout), "Layout_ResetAll"));
        ViewMenu.Items.Add(new Separator());
        AddItem(ViewMenu, "Menu_Gather", "", Gather.All);
        ((MenuItem)ViewMenu.Items[^1]!).SetBinding(MenuItem.InputGestureTextProperty, Shortcuts.Bind("Gather"));
        Shortcuts.Current.PropertyChanged += (_, _) => ShowEditMenu();
        var detach = Ui.Mark("⧉", "Pane_Window", () => FloatScreen(_current));
        detach.Margin = new Thickness(0, 2, 0, 2);
        ScreenButtons.Children.Add(detach);
        var reset = Ui.Id(Ui.Mark("↺", "Tab_Layout", () => _docks.Reset(_current)), "Tab_Layout");
        reset.Margin = new Thickness(6, 2, 0, 2);
        ScreenButtons.Children.Add(reset);
        _match.Changed += ShowStatus;
        _match.Changed += HoldRecordKey;
        SourceInitialized += (_, _) => HwndSource.FromHwnd(new WindowInteropHelper(this).Handle).AddHook(OnRecordKey);
        _match.Errors.Failed += _ => ShowErrorMark(true);
        _code.Changed += ShowCharacters;
        _code.VisualsChanged += () => { if (IsVisual) _code.OpenVisuals(); };
        _code.Opened += SaveSettings;
        _code.Opened += () => { if (_code.Current is { } character) _backups.Ask(character); };
        _code.Remembered += SaveSettings;
        _codeView.CaretMoved += ShowCodeStatus;
        PreviewKeyDown += OnShortcut;
        // ほかのソフトで直して戻ってきた時。
        // 窓が戻り終えてから調べる。たずねる窓を閉じた時にもここへ来る。
        Activated += (_, _) => { if (!_docks.IsIn(_current, _front)) SetFront(_current); _docks.RaisePinned(); CheckOutside(); };
        StateChanged += (_, _) => { _match.Refresh(); Dispatcher.BeginInvoke(() => { _docks.Follow(); _docks.RaisePinned(); }, System.Windows.Threading.DispatcherPriority.Background); };
        LocationChanged += (_, _) => _docks.Follow();
        Area.SizeChanged += (_, _) => _docks.Follow();
        // 保存していない変更は控えておき、次に開いた時に戻す。
        Closing += (_, e) =>
        {
            if (_backups.IsWorking) { e.Cancel = true; CloseLater(); return; }
            e.Cancel = !_unsaved.Save() && !MayDiscard(_code.Characters);
            if (e.Cancel) return;
            KeepPlaces();
            SaveSettings();
            _docks.Clear();
        };
        Loaded += (_, _) =>
        {
            AdoptLimits();
            var shown = _unsaved.Restore();
            _codeView.Restore(settings.CodeLayout);
            _docks.Restore();
            if (shown is not null && _screens.ContainsKey(shown)) Switch(shown);
            Activate();
        };
        _match.ReplayOpened += () => Go("rep");
        Loc.Current.PropertyChanged += (_, _) => { ShowStatus(); ShowCodeStatus(); _docks.ShowTitles(); };
        Closed += (_, _) =>
        {
            _storage.StopConverting();
            _league.Stop();
            _match.CloseReplay();
            _match.End();
        };
        UseEngine();
        ShowTheme();
        ShowCharacters();
        Switch("run");
    }

    /// <summary>バックアップを書き終えてから閉じる。</summary>
    private void CloseLater()
    {
        if (_closesLater) return;
        _closesLater = true;
        BackupStatus.Text = Loc.Current["Bak_ClosesLater"];
        _backups.Changed += () => { if (!_backups.IsWorking) Dispatcher.BeginInvoke(Close); };
    }

    private bool _closesLater;

    // ---- 画面のボタンの並べ替え ----

    private List<RadioButton> Tabs => [.. ScreenButtons.Children.OfType<RadioButton>()];
    /// <summary>左に並ぶ画面。デバッグとリプレイは右端に決まっていて、入らない。</summary>
    private List<string> TabOrder => Tabs.ConvertAll(b => (string)b.Tag);

    /// <summary>引くか、右クリックのメニューで並べ替えられるようにする。</summary>
    private void LetMove(RadioButton button, string id)
    {
        button.Tag = id;
        Point? from = null;
        button.PreviewMouseLeftButtonDown += (_, e) => from = e.GetPosition(this);
        button.PreviewMouseMove += (_, e) =>
        {
            if (e.LeftButton != MouseButtonState.Pressed) from = null;
            if (from is not { } start || (e.GetPosition(this) - start) is var far && Math.Abs(far.X) < SystemParameters.MinimumHorizontalDragDistance * 2 && Math.Abs(far.Y) < SystemParameters.MinimumVerticalDragDistance * 2) return;
            from = null;
            DragDrop.DoDragDrop(button, new DataObject(typeof(MainWindow).FullName!, id), DragDropEffects.Move);
            KeepTabs();
        };
        void Step(int way)
        {
            var order = TabOrder;
            var at = order.IndexOf(id);
            order.RemoveAt(at);
            order.Insert(at + way, id);
            ArrangeTabs(order);
            KeepTabs();
        }
        var (left, right) = (Ui.Id(Ui.Item("Tab_Left", () => Step(-1)), "Tab_Left"), Ui.Id(Ui.Item("Tab_Right", () => Step(1)), "Tab_Right"));
        var menu = new ContextMenu { Items = { left, right, new Separator(), Ui.Id(Ui.Item("Tab_Layout", () => _docks.Reset(id)), "Tab_Layout"), Ui.Id(Ui.Item("Tab_Reset", () => { ArrangeTabs([]); KeepTabs(); }), "Tab_Reset") } };
        menu.Opened += (_, _) => (left.IsEnabled, right.IsEnabled) = (TabOrder[0] != id, TabOrder[^1] != id);
        button.ContextMenu = menu;
    }

    /// <summary>「表示」のメニューの先頭に、どの画面で消した欄も並べる。見ている画面の分が先。</summary>
    private void ListHidden()
    {
        while (ViewMenu.Items[0] is FrameworkElement { Tag: nameof(ListHidden) }) ViewMenu.Items.RemoveAt(0);
        var at = 0;
        foreach (var screen in TabOrder.Union(_screens.Keys).OrderBy(s => s != _current))
            foreach (var title in _screens[screen].View.Hidden)
            {
                var text = string.Format(Loc.Current["Panel_ShowOne"], Loc.Current[title]) + (screen == _current ? "" : $" ({Loc.Current["Screen_" + screen]})");
                var item = Ui.Id(new MenuItem { Header = text, Tag = nameof(ListHidden) }, "ShowOne_" + Docks.IdOf(screen, title));
                item.Click += (_, _) => { _docks.Reveal(Docks.IdOf(screen, title)); Switch(screen); };
                ViewMenu.Items.Insert(at++, item);
            }
        if (at > 0) ViewMenu.Items.Insert(at, new Separator { Tag = nameof(ListHidden) });
    }

    /// <summary>全部の画面の欄とウインドウ、画面のボタンの並びを、最初の状態にする。</summary>
    private void ResetLayout()
    {
        if (MessageBox.Show(this, Loc.Current["Layout_ConfirmAll"], Loc.Current["AppName"], MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return;
        _codeView.Restore(null);
        _docks.ResetAll();
        ArrangeTabs([]);
        KeepTabs();
    }

    private void KeepTabs()
    {
        _settings.ScreenOrder = TabOrder.SequenceEqual(ScreenDef.All.Select(s => s.Id).Where(TabOrder.Contains)) ? [] : TabOrder;
        SaveSettings();
    }

    /// <summary>ボタンを、この順に並べる。書いていない画面は後ろに置く。</summary>
    private void ArrangeTabs(IReadOnlyList<string> order)
    {
        var ids = order.Concat(ScreenDef.All.Select(s => s.Id)).Where(TabOrder.Contains).Distinct().ToList();
        for (var to = 0; to < ids.Count; to++)
        {
            var from = TabOrder.IndexOf(ids[to]);
            if (from == to) continue;
            var button = ScreenButtons.Children[from];
            ScreenButtons.Children.RemoveAt(from);
            ScreenButtons.Children.Insert(to, button);
        }
    }

    /// <summary>引いている間に並べ替える。相手の真ん中を越えるまでは動かさないので、幅が違っても行ったり来たりしない。</summary>
    private void OnTabDragged(object sender, DragEventArgs e)
    {
        e.Handled = true;
        e.Effects = DragDropEffects.None;
        if (e.Data.GetData(typeof(MainWindow).FullName!) is not string id || TabOrder is var order && order.IndexOf(id) is var from && from < 0) return;
        e.Effects = DragDropEffects.Move;
        var over = Tabs.FindIndex(b => new Rect(b.RenderSize).Contains(e.GetPosition(b)));
        if (over < 0 || over == from) return;
        var isPast = e.GetPosition(Tabs[over]).X > Tabs[over].ActualWidth / 2;
        var to = over > from ? (isPast ? over : over - 1) : isPast ? over + 1 : over;
        if (to == from) return;
        order.RemoveAt(from);
        order.Insert(to, id);
        ArrangeTabs(order);
    }

    /// <summary>画面か、ほかの所に置いたその欄が出ているか。</summary>
    private bool IsShown(string screen) => _current == screen || _docks.Has(screen);

    // ---- ツールの中のウインドウ ----

    /// <summary>中のウインドウでも、キーの操作や「元に戻す」を、元の画面と同じように使えるようにする。</summary>
    private void DressFloat(FloatWindow window)
    {
        window.PreviewKeyDown += OnShortcut;
        window.Activated += (_, _) =>
        {
            var screens = window.Panes.Select(p => Docks.ScreenOf(p.Current)).ToList();
            if (screens.Count > 0 && !screens.Contains(_front)) SetFront(screens[0]);
            CheckOutside();
        };
    }

    /// <summary>見ている画面を、並びのまま1つのウインドウにし、前に見ていた画面へ移る。</summary>
    private void FloatScreen(string id)
    {
        _docks.FloatScreen(id);
        if (_before != id && !_docks.IsEmpty(_before)) _screens[_before].Button.IsChecked = true;
    }

    /// <summary>欄の置き場所が変わった。</summary>
    private void OnPlaced()
    {
        foreach (var screen in _screens.Values) screen.View.Refresh();
        if (!IsShown(_front)) SetFront(_current);
        foreach (var id in _screens.Keys.Where(IsShown).ToList()) OnShown(id);
    }

    private static void BringUp(Window window)
    {
        if (window.WindowState == WindowState.Minimized) SystemCommands.RestoreWindow(window);
        window.Activate();
    }

    /// <summary>画面が、この窓か切り離した窓に出た。</summary>
    private void OnShown(string screen)
    {
        if (IsVisual) _code.OpenVisuals();
        ShowEditMenu();
        ShowCharacters();
        if (screen == "err") ShowErrorMark(false);
    }

    private void CheckOutside() => Dispatcher.BeginInvoke(_code.CheckOutside, System.Windows.Threading.DispatcherPriority.Background);

    private void SetFront(string id)
    {
        if (_front == id) return;
        _front = id;
        ShowEditMenu();
    }

    private void KeepPlaces()
    {
        _docks.Keep();
        _settings.CodeLayout = _codeView.Layout;
    }

    private MatchValues ValuesOf(string screen) => new(_match, isReplay: screen == "rep");

    /// <summary>選んでいるキャラの、今のステートのコードへ移る。</summary>
    private void OpenRunningState()
    {
        if (_match.Snapshot is not { } game || _match.Selected is not { } entity || RunningStates.Owner(game, entity) is not { } owner) return;
        var character = _code.Characters.Find(c => RunningStates.IsOf(_match, _code, owner, c));
        if (character is null)
        {
            // 前に録った記録では、どのDEFかが残っていない。
            if (_match.DefOf(owner) is not { } def || _code.PathOfDef(def) is not { } path || !File.Exists(path)) { App.ShowProblem(new Message("Replay_NotOpened", owner.Name)); return; }
            if (!_code.Open(path)) return;
            character = _code.Current!;
        }
        else if (character != _code.Current) _code.Show(character);
        Go("code");
        if (character.Map is not null) Jump();
        else _code.MapChanged += Later;

        void Later() { if (character.Map is null) return; _code.MapChanged -= Later; Jump(); }
        void Jump() { if (_code.Current == character && character.Map!.State(entity.StateNo) is { } state) _code.GoToNamed(state.File, state.Line); }
    }

    private FrameworkElement? CreatePanel(string id) => Docks.IsFile(id) ? _codeView.MakeFile(id) : CreatePanel(Docks.ScreenOf(id), Docks.TitleOf(id));

    private FrameworkElement? CreatePanel(string screen, string title) => title switch
    {
        "Panel_Code" => _codeView,
        "Panel_States" => _states,
        "Panel_Controllers" => new ControllersView(_codeView),
        "Panel_Problems" => new ProblemsView(_code, _codeView, _settings, SaveSettings, _visual),
        "Panel_Match" => new MatchView(_match, _settings, AutoRecord, Launch, Repeat, () => Go("err"), () => Go("rep"), Record, ToggleRecording, () => Install, () => { if (Install is { } install && SelectWindow.Show(install, _settings, this)) _quickVs.FindCharacters(); }),
        "Panel_Lists" => new ListsView(_match, ValuesOf(screen), _settings, SaveSettings),
        "Panel_Variables" => new VariablesView(_match, ValuesOf(screen), _settings, SaveSettings, NameOfVariable),
        "Panel_MatchLog" => new MatchLogView(_match.Log),
        "Panel_QuickVs" => _quickVs,
        "Panel_AutoMatch" => _leagueView.Setup,
        "Panel_Results" => _leagueView.Results,
        "Panel_Recordings" => new RecordingsView(_match, _settings, _storage, Record),
        "Panel_Search" => new SearchView(_match),
        "Panel_Replay" => new ReplayView(_match),
        "Panel_ReplayBar" => new ReplayControlsView(_match, _settings, SaveSettings, OpenRunningState),
        "Panel_Errors" => new ErrorListView(_match.Errors),
        "Panel_Location" => new ErrorPlaceView(_match.Errors, RepeatPrecisely, WatchBefore, OpenCause),
        "Panel_Before" => new ErrorBeforeView(_match.Errors),
        "Panel_Cause" => new ErrorCodeView(_match.Errors),
        "Panel_Sprite" => _canvas.Value,
        "Panel_Tools" => _canvas.Value.Tools,
        "Panel_Layers" => _canvas.Value.LayerPanel,
        "Panel_Loupe" => _canvas.Value.Loupe,
        "Panel_SpritePalette" => new SpritePaletteView(_spriteColors),
        "Panel_Angle" => new AngleView(_visual, _spriteCommands, _angle),
        "Panel_SpriteList" => new SharedPanel(_spriteList),
        "Panel_Anims" => new AnimListView(_visual, _animCommands),
        "Panel_Anim" => new AnimCanvasView(_visual, _animCommands, _settings.OnionSkin),
        "Panel_Frames" => new FramesView(_visual, _animCommands),
        "Panel_Boxes" => new FrameEditView(_visual, _animCommands),
        "Panel_Blend" => new BlendView(_visual, _animCommands),
        "Panel_Items" => _def.Value.Items,
        "Panel_FormFields" => _def.Value.Fields,
        "Panel_Appearance" => _def.Value.Appearance,
        "Panel_Text" => _def.Value.Text,
        "Panel_DefChecks" => _def.Value.Checks,
        "Panel_Story" => _story.Value.Preview,
        "Panel_Scene" => _story.Value.Scene,
        "Panel_StoryText" => _story.Value.Text,
        "Panel_StoryChecks" => _story.Value.Checks,
        "Panel_SoundList" => _sounds.Value.List,
        "Panel_Wave" => _sounds.Value.Wave,
        "Panel_UsedIn" => _sounds.Value.Used,
        "Panel_Checks" => _sounds.Value.Checks,
        "Panel_Commands" => _commands.Value.Commands,
        "Panel_Input" => _commands.Value.Input,
        "Panel_Priority" => _commands.Value.Priority,
        "Panel_Conditions" => _commands.Value.Conditions,
        "Panel_CommandText" => _commands.Value.Text,
        "Panel_Palettes" => new PaletteListView(_palettes),
        "Panel_Preview" => new PalettePreview(_palettes),
        "Panel_Adjust" => screen == "spr" ? new PaletteAdjustView(_spriteColors, isSlidersFirst: true) : new PaletteAdjustView(_palettes),
        "Panel_Colors" => new PaletteGridView(_palettes),
        "Panel_Others" => new ErrorDetailView(_match.Errors),
        _ => null,
    };

    /// <summary>まだ見ていないエラーがある間、画面の切り替えボタンに色を付ける。</summary>
    private void ShowErrorMark(bool on)
    {
        var button = _screens["err"].Button;
        if (on && !IsShown("err")) button.Foreground = (System.Windows.Media.Brush)FindResource("Red");
        else button.ClearValue(ForegroundProperty);
    }

    private void Record(RecordingMode mode)
    {
        _settings.Recording = mode;
        SaveSettings();
        // 自動で始めない時は、もう始めてある記録だけを、その場で切り替える。
        if (!_settings.AutoRecord && _match.RecordingOn)
        {
            _match.StopRecording();
            if (mode != RecordingMode.None) _match.StartRecording(RecordTo(mode));
        }
        UseEngine();
    }

    /// <summary>対戦設定の一覧にあるキャラを、直す画面で開く。</summary>
    private void OpenListed(string character)
    {
        if (Install is { } install && _code.Open(Path.Combine(install.Folder, "chars", character))) Go("code");
    }

    private void AutoRecord(bool on)
    {
        _settings.AutoRecord = on;
        SaveSettings();
        UseEngine();
    }

    /// <summary>再現式の記録に使う絵。記録した時のMUGENが登録してあれば、それを使う。</summary>
    private SceneFiles FilesOf(string recorded)
    {
        static string Plain(string? folder) => (folder ?? "").Replace('/', '\\').TrimEnd('\\');
        var folders = _settings.Engines.ConvertAll(e => Plain(Path.GetDirectoryName(e)));
        return new(folders.Find(f => f.Equals(Plain(recorded), StringComparison.OrdinalIgnoreCase)) ?? Plain(Install?.Folder), [.. _settings.SceneFolders]);
    }

    /// <summary>前の版の設定なら、上限を今の既定まで下げる。消えるものがある時は、先に聞く。</summary>
    private void AdoptLimits()
    {
        if (_settings.RecordingLimitGb is { } before)
        {
            const int now = 100;
            var gone = new[] { Storage.Kind.Recordings, Storage.Kind.Backups, Storage.Kind.History }.Select(k => (Kind: k, Bytes: _storage.Excess(k, now), All: _storage.Measure(k).Bytes)).Where(g => g.Bytes > 0).ToList();
            var text = string.Join("\n", gone.Select(g => new Message("Store_Excess", new Message("Store_" + g.Kind), g.All / 1e6, g.Bytes / 1e6).ToString()));
            if (gone.Count == 0 || MessageBox.Show(this, Loc.Current.Format("Store_AdoptLimits", now, text), Loc.Current["AppName"], MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) == MessageBoxResult.Yes)
                (_settings.BackupLimitMb, _settings.HistoryLimitMb) = (Math.Min(now, _settings.BackupLimitMb), Math.Min(now, _settings.HistoryLimitMb));
            else _settings.RecordingLimitMb = before * 1000;
            _settings.RecordingLimitGb = null;
            SaveSettings();
            _storage.PruneRecordings();
            _storage.PruneBackups();
        }
        _storage.PruneHistory();
        _storage.ConvertRecordings();
    }

    private RecordingOptions RecordTo(RecordingMode mode)
    {
        mode = _match.Usable(mode);
        var (library, limit) = (_storage.Recordings, _settings.RecordingLimitMb * 1_000_000L);
        return new(() => library.NextPath(limit), mode != RecordingMode.Values) { Whole = mode == RecordingMode.Whole };
    }

    /// <summary>記録のボタンとキー。記録していなければ始め、していれば終える。自動で始めるかの設定は変えない。</summary>
    private void ToggleRecording()
    {
        if (RecordDialog.Raise() || !_match.CanReadValues) return;
        var (on, idle, fromGame) = (_match.RecordingOn, _match.State == MatchState.Idle, _match.HasFocus);
        var isHeld = _match.Hold();
        var usual = _match.Usable(_settings.RecordWith);
        RecordingMode? mode = on ? RecordingMode.None : usual;
        // 次の起動で記録するのを取り消すだけなら、たずねない。
        if (_settings.AskRecording && !(on && idle)) mode = RecordDialog.Ask(_match, mode.Value, isHeld == true, fromGame, this);
        if (mode == RecordingMode.None) _match.StopRecording();
        else if (mode is { } chosen)
        {
            _match.StartRecording(RecordTo(chosen));
            if (_settings.Recording != RecordingMode.None && chosen != usual)
            {
                _settings.Recording = chosen;
                SaveSettings();
                UseEngine();
            }
            else if (_settings.Recording == RecordingMode.None && _settings.RecordBy != chosen && (_match.CanRebuild || chosen != usual))
            {
                _settings.RecordBy = chosen;
                SaveSettings();
            }
        }
        if (isHeld == true) _match.Release();
        if (!fromGame) return;
        _match.Focus();
        if (isHeld == false) _match.KeepPaused();
    }

    /// <summary>「続行」と答えた相手。同じ起動か同じ連続対戦の間は、もうたずねない。</summary>
    private object? _overLimit;
    private bool _checksLimit;

    /// <summary>記録の合計が上限を超えそうなら、試合を止めてたずねる。</summary>
    private async void WatchLimit()
    {
        if (_checksLimit || !_settings.AskLimit || !_match.IsRecording || !_match.RecordingOn || RecordDialog.IsOpen || _match.LastRecording is not { } path) return;
        object run = _league.IsRunning ? _league.League! : _match.Run;
        if (run.Equals(_overLimit)) return;
        _checksLimit = true;
        try
        {
            if (!await Task.Run(() => _storage.IsNearLimit(path))) return;
            // 数えている間に、終わったり、ほかの窓が開いたりしたかもしれない。
            if (!_match.IsRecording || _match.LastRecording != path || RecordDialog.IsOpen) return;
            var fromGame = _match.HasFocus;
            var isHeld = _match.Hold();
            if (RecordDialog.AskLimit(_match, fromGame, this)) _overLimit = run;
            else if (_match.State != MatchState.Idle) _match.StopRecording();
            if (isHeld == true) _match.Release();
            if (!fromGame) return;
            _match.Focus();
            if (isHeld == false) _match.KeepPaused();
        }
        finally { _checksLimit = false; }
    }

    private bool _holdsKey, _isKeyTaken;

    /// <summary>MUGENを操作している間のキーは、この窓に届かない。その間だけ、記録のキーをWindowsから直接受け取る。</summary>
    private void HoldRecordKey()
    {
        if (_match.HasFocus == _holdsKey) return;
        var window = new WindowInteropHelper(this).Handle;
        if (_holdsKey) _holdsKey = !UnregisterHotKey(window, 1);
        else
        {
            // 修飾キーの番号は、WPFとWindowsで同じ。
            var press = Shortcuts.Current.Of(Shortcuts.Record);
            _holdsKey = RegisterHotKey(window, 1, 0x4000 /* 押し続けても1回 */ | (uint)press.Modifiers, KeyInterop.VirtualKeyFromKey(press.Key));
            if (!_holdsKey && !_isKeyTaken) _match.Log.Add(new Message("Key_Taken", press.Shown));
            _isKeyTaken = !_holdsKey;
        }
    }

    private nint OnRecordKey(nint window, int message, nint wide, nint low, ref bool handled)
    {
        if (message == 0x0312 /* WM_HOTKEY */) { handled = true; Dispatcher.BeginInvoke(ToggleRecording); }
        return 0;
    }

    [DllImport("user32")] private static extern bool RegisterHotKey(nint window, int id, uint modifiers, int key);
    [DllImport("user32")] private static extern bool UnregisterHotKey(nint window, int id);

    private void ShowErrorOf(ErrorEntry entry)
    {
        _match.Errors.Select(entry);
        Go("err");
    }

    /// <summary>落ちた時は最後のフレームから、続いた異常はその時から見せる。</summary>
    private void WatchBefore(ErrorEntry entry)
    {
        if (entry.Capture.Recording is { } path) _match.OpenReplay(path, entry.Capture.Kind is ProblemKind.Warning or ProblemKind.Freeze ? entry.Capture.RecordingFrame : null);
    }

    /// <summary>前回と同じ始め方で、コントローラーごとに場所を控えながら動かす。</summary>
    private void RepeatPrecisely()
    {
        if (_match.LastSetup is { } setup) StartMatch(setup, precise: true);
        else Launch(precise: true);
    }

    /// <summary>見せたいものがある画面へ移る。隠した欄に出す時は、その欄も出す。</summary>
    private void Go(string screen) => Go(screen, ScreenDef.All.First(s => s.Id == screen).Main);

    private void Go(string screen, string panel)
    {
        // 見ているファイルが、それだけのウインドウにある時。
        if ((screen, panel) == ("code", "Panel_Code") && _codeView.Active.FileId is { } file) { _docks.Reveal(file); return; }
        var id = Docks.IdOf(screen, panel);
        // コードや絵の欄がほかの所にある時は、見ている画面を変えずに、そこで見せる。
        if (!(screen is "code" or "spr" or "air" && _docks.IsOut(id))) Switch(screen);
        _docks.Reveal(id);
    }

    private void Switch(string screen)
    {
        _screens[screen].Button.IsChecked = true;
        // 中のウインドウから、この窓の画面へ移る時。
        if (_current == screen && _docks.Floats.Any(w => w.IsActive)) Activate();
    }

    private MugenInstall? Install => _settings.Engine is { } path && File.Exists(path) ? new MugenInstall(path) : null;

    /// <summary>MUGENの起動で始める方式。</summary>
    private RecordingMode _recordingMode;

    /// <summary>選んでいるMUGENの版の名前。値の位置がわからない版なら null。</summary>
    private string? _engineName;

    private void UseEngine()
    {
        var install = Install;
        _engineName = null;
        try { _engineName = install is null ? null : MugenSession.SupportedName(install.ExePath); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        Words.Use(install is null ? EngineKind.WinMugen : Words.KindOf(install.ExePath));
        _match.FindErrors = _settings.FindErrors;
        _storage.PruneLists();
        _code.DataFolder = install is null ? null : Path.Combine(install.Folder, "data");
        var canRead = _engineName is not null;
        _match.CanRebuild = install is null || MugenSession.IsComplete(_engineName);
        var mode = _settings.AutoRecord ? _settings.Recording : RecordingMode.None;
        var recording = mode == RecordingMode.None ? null : RecordTo(mode);
        // 選び直した時だけ切り替える。設定の窓を閉じたり、自動の開始をやめたりしただけで、している記録は終えない。
        if (mode == _recordingMode || !_settings.AutoRecord && _match.IsRecording) _match.Recording = recording;
        else _match.SwitchRecording(recording);
        _recordingMode = mode;
        _match.Configure(install is not null, canRead, install is not null && _settings.LastMatch is not null);
        _quickVs.Reload(install);
        _quickVs.AllowTime(canRead);
    }

    private void StartMatch(MatchSetup setup, bool precise = false)
    {
        _league.Stop();
        if (Install is not { } install) { UseEngine(); return; }
        _settings.LastMatch = setup;
        SaveSettings();
        _match.Configure(canStart: true, _match.CanReadValues, canRepeat: true);
        Go("dbg");
        _match.Start(install, setup, precise);
    }

    private void SaveSettings()
    {
        try { _settings.Save(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { App.ShowProblem(new Message("Settings_SaveFailed", e.Message)); }
    }

    /// <summary>MUGENを普通に起動する。モードもキャラもMUGENの画面で選ぶ。</summary>
    private void Launch() => Launch(precise: false);

    private void Launch(bool precise)
    {
        _league.Stop();
        if (Install is not { } install) { OpenSettings(); return; }
        Go("dbg");
        _match.Start(install, null, precise);
    }

    private void Repeat()
    {
        if (_settings.LastMatch is { } last) StartMatch(last);
    }

    private void ShowStatus()
    {
        LaunchItem.IsEnabled = _match.State == MatchState.Idle;
        AgainItem.IsEnabled = _match.State == MatchState.Idle && _match.CanRepeat;
        EndItem.IsEnabled = _match.State != MatchState.Idle;
        FrameStatus.Text = _match.Snapshot is { } g
            ? Loc.Current.Format("Status_Frame", g.GameTime, g.Entities.FirstOrDefault(e => e.Side == 1 && !e.IsHelper)?.StateNo) : "";
        EngineStatus.Text = Install is { } install
            ? Loc.Current.Format("Status_Engine", _engineName ?? Path.GetFileName(install.ExePath)) : Loc.Current["Status_NoEngine"];
    }

    private void OpenSettings()
    {
        var window = new SettingsWindow(_settings, _storage) { Owner = this };
        window.Applied += UseEngine;
        window.Applied += _storage.ConvertRecordings;
        window.ShowDialog();
        ShowTheme();
    }

    /// <summary>押すと替わる方の色で見せる。</summary>
    private void ShowTheme()
    {
        ThemeButton.SetBinding(ContentProperty, Loc.Bind(AppColors.IsLight ? "Theme_Dark" : "Theme_Light"));
        ThemeButton.SetBinding(ToolTipProperty, Loc.Bind(AppColors.IsLight ? "Theme_ToDark" : "Theme_ToLight"));
        (ThemeButton.Background, ThemeButton.Foreground, ThemeButton.BorderBrush) = (AppColors.Other("Raise"), AppColors.Other("Fore"), AppColors.Other("SubFore"));
    }

    private void OnTheme(object sender, RoutedEventArgs e)
    {
        _settings.IsLight = !_settings.IsLight;
        AppColors.Use(_settings);
        ShowTheme();
        SaveSettings();
    }

    // ---- プリセット ----

    private void OnPresets(object sender, RoutedEventArgs e)
    {
        if (WorkspacesWindow.Show(_settings, TakeWorkspace, SaveSettings, this) is { } chosen) UseWorkspace(chosen);
    }

    private Workspace TakeWorkspace(string name)
    {
        KeepPlaces();
        return new(name, _code.Characters.ConvertAll(c => c.DefPath), _code.Current?.DefPath, _current, _settings.Take(Workspace.Names));
    }

    private void UseWorkspace(Workspace chosen)
    {
        if (!MayDiscard(_code.Characters)) return;
        List<string> missing = [];
        var engine = _settings.Engine;
        _docks.Clear();
        // β5までのプリセットにはないので、古い控えから作り直させる。
        (_settings.Floats, _settings.Homes) = (null, []);
        _settings.Put(chosen.Settings, Workspace.Names);
        // 登録から外したMUGENは、登録し直す。ファイルがなければ、今のものを使い続ける。
        if (_settings.Engine is { } wanted && !File.Exists(wanted)) { missing.Add(wanted); _settings.Engine = engine; }
        else if (_settings.Engine is null) _settings.Engine = engine;
        else if (!_settings.Engines.Contains(_settings.Engine, StringComparer.OrdinalIgnoreCase)) _settings.Engines.Add(_settings.Engine);
        ArrangeTabs(_settings.ScreenOrder);
        AppColors.Use(_settings);
        ShowTheme();
        UseEngine();

        // 共通のファイルの場所はMUGENごとに違うので、MUGENを替えた時は開き直す。
        foreach (var character in _code.Characters.ToList())
            if (character.IsChanged || engine != _settings.Engine || !chosen.Characters.Exists(d => CodeWorkspace.Same(d, character.DefPath))) _code.Close(character);
        foreach (var def in chosen.Characters) if (!File.Exists(def)) missing.Add(def); else _code.Open(def);
        if (_code.Characters.Find(c => chosen.Current is { } d && CodeWorkspace.Same(c.DefPath, d)) is { } shown) _code.Show(shown);
        _codeView.Restore(_settings.CodeLayout);
        _docks.Restore();
        if (_screens.ContainsKey(chosen.Screen)) Switch(chosen.Screen);
        Activate();
        SaveSettings();
        if (missing.Count > 0) App.ShowProblem(new Message("Preset_Missing", string.Join("\n", missing)));
    }

    // ---- 絵とアニメの編集 ----

    /// <summary>絵を使う画面を見ているか。</summary>
    private bool IsVisual => IsShown("spr") || IsShown("air") || IsShown("pal") || IsShown("def");
    /// <summary>「元に戻す」が、コードの編集欄に効く画面か。</summary>
    private bool IsCode => _front is not ("spr" or "air" or "pal" or "def" or "cmd" or "snd" or "story");
    /// <summary>欄で書き換えているファイル。</summary>
    private CodeFile? FormFile => IsOn("cmd") ? _commands.Value.File : IsOn("story") ? _story.Value.File : IsOn("def") && _code.Current is { } c ? _code.DefOf(c) : null;
    private bool IsOn(string screen) => _front == screen;

    /// <summary>アニメの画面で絵の一覧を触っている時は、絵の方を戻す。</summary>
    private bool IsSpriteEdit => IsOn("spr") || _spriteList.HasFocus;

    /// <summary>パレットの画面で変えているもの。ACTがなければ、SFFの中の色。</summary>
    private IHistoried? PaletteTarget => _palettes.Act?.Inside ?? _palettes.Act ?? (IHistoried?)(_visual.Slot is null ? _visual.Sprites : (IHistoried?)null);

    private void Undo()
    {
        if (IsCode) _codeView.Active.Undo();
        else if (IsOn("pal")) _visual.Undo(PaletteTarget as ITurned);
        else if (IsOn("snd")) _code.Current?.Sounds?.Undo();
        else if (FormFile is { } form) { if (form.Document.UndoStack.CanUndo) form.Document.UndoStack.Undo(); }
        else if (IsSpriteEdit) _visual.Undo(_visual.Sprites, IsOn("spr") ? _spriteColors.Act : null);
        else if (_code.Current?.Anims?.File.Document.UndoStack is { CanUndo: true } stack) stack.Undo();
    }

    private void Redo()
    {
        if (IsCode) _codeView.Active.Redo();
        else if (IsOn("pal")) _visual.Redo(PaletteTarget as ITurned);
        else if (IsOn("snd")) _code.Current?.Sounds?.Redo();
        else if (FormFile is { } form) { if (form.Document.UndoStack.CanRedo) form.Document.UndoStack.Redo(); }
        else if (IsSpriteEdit) _visual.Redo(_visual.Sprites, IsOn("spr") ? _spriteColors.Act : null);
        else if (_code.Current?.Anims?.File.Document.UndoStack is { CanRedo: true } stack) stack.Redo();
    }

    private void ShowEditMenu()
    {
        EditMenu.Items.Clear();
        AddItem(EditMenu, "His_Title", Shortcuts.Current["History"], OpenHistory);
        if (IsCode) { _codeView.Active.FillEdit((key, shortcut, action) => AddItem(EditMenu, key, shortcut, action)); return; }
        AddItem(EditMenu, "Tool_Undo", Shortcuts.Current["Undo"], Undo);
        AddItem(EditMenu, "Edit_Redo", Shortcuts.Current["Redo"], Redo);
    }

    private void FillAnimMenu()
    {
        foreach (var (key, action) in new (string, Action)[]
        {
            ("Edit_Cut", _animCommands.Cut), ("Edit_Copy", _animCommands.Copy), ("Spr_Paste", _animCommands.Paste), ("Air_PasteOver", _animCommands.PasteOver), ("Air_Add", _animCommands.Add), ("Air_Duplicate", _animCommands.Duplicate), ("Air_Delete", _animCommands.Delete), ("Air_Tidy", _animCommands.Tidy), ("Air_Required", () => RequiredAnims.Show(_visual, this)), ("Air_Gif", () => GifExport.Show(_visual, this)),
            ("Air_AddFrame", _animCommands.AddFrame), ("Air_DeleteFrame", _animCommands.DeleteFrames), ("Air_Text", _visual.ShowText),
        }) AddItem(AnimMenu, key, "", action);
    }

    private async void ShowSprite(int group, int number)
    {
        if (!await _visual.Ready()) return;
        Go("spr");
        _visual.ShowSprite(group, number);
    }

    // ---- コードの編集 ----

    private static void AddItem(ItemsControl menu, string key, string shortcut, Action action)
    {
        var item = new MenuItem { InputGestureText = shortcut };
        item.SetBinding(HeaderedItemsControl.HeaderProperty, Loc.Bind(key));
        item.Click += (_, _) => action();
        menu.Items.Add(item);
    }

    private void OpenCharacter()
    {
        var chars = Install is { } install ? Path.Combine(install.Folder, "chars") : null;
        var dialog = new OpenFileDialog { Filter = Loc.Current["Code_Filter"] + " (*.def)|*.def" };
        if (_code.Current is { } now) dialog.InitialDirectory = Path.GetDirectoryName(now.DefPath);
        else if (Directory.Exists(chars)) dialog.InitialDirectory = chars;
        if (dialog.ShowDialog(this) != true || !_code.Open(dialog.FileName)) return;
        Go("code");
    }

    private void MakeCharacter()
    {
        if (Install is not { } install) { App.ShowProblem(new Message("NewChar_NeedEngine")); return; }
        if (NewCharacterWindow.Show(Path.Combine(install.Folder, "chars"), this) is not { } made) return;
        _quickVs.FindCharacters();
        if (_code.Open(made)) Go("code");
    }

    private void OpenCause(string def, string path, int line)
    {
        _code.OpenCause(def, path, line);
        _codeView.StopFollowing();
        Go("code");
    }

    /// <summary>保存していない変更があれば、どうするかをたずねる。</summary>
    /// <returns>閉じてよいか。</returns>
    private bool MayDiscard(IEnumerable<OpenCharacter> characters)
    {
        var changed = characters.Where(c => c.IsChanged).ToList();
        if (changed.Count == 0) return true;
        var names = string.Join(", ", changed.SelectMany(c => c.ChangedNames));
        return MessageBox.Show(this, Loc.Current.Format("Code_ConfirmClose", names), Loc.Current["AppName"], MessageBoxButton.YesNoCancel, MessageBoxImage.Question) switch
        {
            MessageBoxResult.Yes => _code.SaveAll(changed),
            MessageBoxResult.No => true,
            _ => false,
        };
    }

    private bool Save() => _code.SaveAll(_code.Characters);

    /// <summary>MUGENはファイルを読み直さないので、終わらせてから同じ対戦を始める。</summary>
    private void SaveAndRematch()
    {
        if (!Save()) return;
        if (_settings.LastMatch is { } last) StartMatch(last);
        else Go("run", "Panel_QuickVs");
    }

    private void ShowCharacters()
    {
        SaveButton.IsEnabled = _code.IsChanged;
        UndoButton.IsEnabled = EditMenu.IsEnabled = CodeMenu.IsEnabled = _code.CurrentFile is not null;
        SpriteMenu.IsEnabled = (IsShown("spr") || IsShown("air")) && _code.Current is not null;
        AnimMenu.IsEnabled = IsShown("air") && _code.Current is not null;
        _docks.ShowFileTitles();
        NoCharacter.Visibility = _code.Characters.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        CharacterTabs.Children.Clear();
        foreach (var character in _code.Characters)
        {
            var tab = new RadioButton
            {
                Style = (Style)FindResource("ScreenButton"), Content = character.Title + (character.IsChanged ? " *" : ""), ToolTip = character.DefPath, IsChecked = character == _code.Current,
                GroupName = "character", Margin = new Thickness(0, 0, 0, 0),
            };
            tab.Checked += (_, _) => { _codeView.StopFollowing(); _code.Show(character); };
            var close = new Button { Content = "×", Padding = new Thickness(5, 2, 5, 2), Margin = new Thickness(0, 0, 10, 0) };
            close.SetBinding(ToolTipProperty, Loc.Bind("Code_CloseCharacter"));
            close.SetBinding(System.Windows.Automation.AutomationProperties.NameProperty, Loc.Bind("Code_CloseCharacter"));
            close.Click += (_, _) => { if (MayDiscard([character])) _code.Close(character); };
            CharacterTabs.Children.Add(tab);
            CharacterTabs.Children.Add(close);
        }
        ShowCodeStatus();
    }

    private void ShowCodeStatus()
    {
        var shown = IsShown("code");
        CodeStatus.Text = shown && _code.CurrentFile is { } file ? Loc.Current.Format("Status_Code", _codeView.Active.Caret.Line, _codeView.Active.Caret.Column) : "";
        EncodingButton.Visibility = shown && _code.CurrentFile is not null ? Visibility.Visible : Visibility.Collapsed;
        EncodingButton.Content = _code.CurrentFile?.Source.EncodingName;
    }

    /// <summary>文字化けした時に、別の文字コードで読み直す。</summary>
    private void OnEncoding(object sender, RoutedEventArgs e)
    {
        if (_code.CurrentFile is not { } file) return;
        var menu = new ContextMenu { PlacementTarget = EncodingButton, Placement = System.Windows.Controls.Primitives.PlacementMode.Top };
        menu.Items.Add(new MenuItem { Header = Loc.Current[file.IsChanged ? "Enc_RereadLater" : "Enc_Reread"], IsEnabled = false });
        foreach (var codePage in Workbench.Formats.TextFile.CodePages)
        {
            var item = Sprites.Ui.Id(Sprites.Ui.Item("Enc_" + codePage, () =>
            {
                if ((file.History.Items.Count > 1 || _histories.PastOf(file).Count > 0) && !App.Ask(new Message("Enc_ConfirmReread", file.Name))) return;
                _histories.Forget(file);
                _code.Reread(file, codePage);
            }), "Reread_" + codePage);
            (item.IsChecked, item.IsEnabled) = (codePage == file.Source.CodePage, !file.IsChanged && codePage != file.Source.CodePage);
            menu.Items.Add(item);
        }
        menu.Items.Add(new Separator());
        var ask = Sprites.Ui.Item("Enc_Ask", () => { _settings.AskEncoding = !_settings.AskEncoding; SaveSettings(); });
        ask.IsChecked = _settings.AskEncoding;
        menu.Items.Add(ask);
        menu.IsOpen = true;
    }

    /// <summary>「使用中の変数」で付けた名前。</summary>
    private string? NameOfVariable(EntitySnapshot entity, string variable)
    {
        // ヘルパーの変数は、本体の変数とは別のもの。
        if (_settings.VariableNames.Count == 0 || entity.IsHelper) return null;
        // 編集画面で開いていなくても、使っているDEFが分かれば出す。
        var def = (_match.DefOf(entity) is { } used ? _code.PathOfDef(used) : null)
            ?? _code.Characters.OrderBy(c => c == _code.Current ? 0 : 1).FirstOrDefault(c => RunningStates.IsOf(_match, _code, entity, c))?.DefPath;
        return def is null ? null : _settings.VariableNames.FirstOrDefault(v => CodeWorkspace.Same(v.Key, def)).Value?.GetValueOrDefault(variable);
    }

    // ---- 作業の履歴 ----

    private HistoryWindow? _history;

    /// <summary>「元に戻す」が効く相手と同じもの。</summary>
    private IHistoried? HistoryTarget() =>
        IsCode ? _codeView.Active.File
        : IsOn("pal") ? PaletteTarget
        : IsOn("snd") ? _code.Current?.Sounds
        : FormFile is { } form ? form
        : IsSpriteEdit ? _code.Current?.Sprites
        : _code.Current?.Anims?.File;

    private void OpenHistory()
    {
        if (_history is not null) { BringUp(_history); return; }
        _history = new HistoryWindow(HistoryTarget, _ => _code.Current is { } now ? _code.BackupOf(now) : null, _histories.PastOf) { Owner = this };
        if (_settings.Windows.GetValueOrDefault("history") is { IsReachable: true } place)
            (_history.WindowStartupLocation, _history.Left, _history.Top, _history.Width, _history.Height) = (WindowStartupLocation.Manual, place.Left, place.Top, place.Width, place.Height);
        else (_history.WindowStartupLocation, _history.Left, _history.Top) = (WindowStartupLocation.Manual, Left + ActualWidth - 430, Top + 130);
        _history.Closing += (_, _) => _settings.Windows["history"] = new(_history!.Left, _history.Top, _history.Width, _history.Height, false, false);
        _history.Closed += (_, _) => _history = null;
        _history.Show();
    }

    private void OnHistory(object sender, RoutedEventArgs e) => OpenHistory();

    private void OnTerms(object sender, RoutedEventArgs e) => new TermsWindow { Owner = this }.ShowDialog();

    private void OnManual(object sender, RoutedEventArgs e) => OpenManual();

    /// <summary>今の言語の説明書を、ブラウザーで開く。</summary>
    private static void OpenManual()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "manual", Loc.Current.Language + ".html");
        if (File.Exists(path)) System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(path) { UseShellExecute = true });
        else App.ShowProblem(new Message("Why_file.missing", path));
    }

    private void OnShortcut(object sender, KeyEventArgs e)
    {
        var id = Shortcuts.Current.Find(e);
        switch (id)
        {
            case Shortcuts.Record: if (!e.IsRepeat) ToggleRecording(); break;
            case "Save": if (_code.IsChanged) Save(); break;
            case "Open": OpenCharacter(); break;
            case "History": OpenHistory(); break;
            case "Undo" or "Redo":
                // 文字を打つ欄では、その欄の中だけで元に戻す。
                if (Keyboard.FocusedElement is TextBox { IsReadOnly: false } box and not NumberBox) { if (id == "Undo") box.Undo(); else box.Redo(); }
                // コードを見ていても、編集欄を触っていなければ、見えない所を戻さない。
                else if (IsCode && Keyboard.FocusedElement is not ICSharpCode.AvalonEdit.Editing.TextArea) return;
                else if (id == "Undo") Undo();
                else Redo();
                break;
            default: return;
        }
        e.Handled = true;
    }

    private void OnFileMenu(object sender, RoutedEventArgs e)
    {
        FileMenu.Items.Clear();
        AddItem(FileMenu, "NewChar_Menu", "", MakeCharacter);
        AddItem(FileMenu, "Code_OpenCharacter", Shortcuts.Current["Open"], OpenCharacter);
        AddItem(FileMenu, "Tool_Save", Shortcuts.Current["Save"], () => Save());
        FileMenu.Items.Add(new Separator());
        foreach (var path in _settings.RecentCharacters.Where(File.Exists).Take(8))
        {
            var item = new MenuItem { Header = Path.GetFileName(Path.GetDirectoryName(path)) + "/" + Path.GetFileName(path), ToolTip = path };
            item.Click += (_, _) => { if (_code.Open(path)) Go("code"); };
            FileMenu.Items.Add(item);
        }
        FileMenu.Items.Add(new Separator());
        AddItem(FileMenu, "Bak_Menu", "", OpenBackups);
        AddItem(FileMenu, "Menu_Exit", "", Close);
    }

    private void OpenBackups() => BackupsWindow.Show(_backups, _storage.Backups, _settings.BackupPlace, [.. _code.Characters.OrderBy(c => c == _code.Current ? 0 : 1)], this);

    private void OnOpenCharacter(object sender, RoutedEventArgs e) => OpenCharacter();
    private void OnSave(object sender, RoutedEventArgs e) => Save();
    private void OnUndo(object sender, RoutedEventArgs e) => Undo();
    private void OnSaveRematch(object sender, RoutedEventArgs e) => SaveAndRematch();

    private void OnSettings(object sender, RoutedEventArgs e) => OpenSettings();
    private void OnQuickVs(object sender, RoutedEventArgs e) => Go("run", "Panel_QuickVs");
    private void OnLaunch(object sender, RoutedEventArgs e) => Launch();
    private void OnAgain(object sender, RoutedEventArgs e) => Repeat();
    private void OnEnd(object sender, RoutedEventArgs e) => _match.Stop();
}
