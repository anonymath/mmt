using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;
using Workbench.App.Sprites;
using Workbench.Debug;
using Workbench.Formats;

namespace Workbench.App;

/// <summary>選んだ内容は写しに書き、OKか「適用」で本物へ移す。色と文字と言語だけは、選んだ時に画面へ出して見せる。</summary>
public partial class SettingsWindow : Window
{
    private static readonly string[] Names =
    [
        nameof(AppSettings.Language), nameof(AppSettings.Engines), nameof(AppSettings.Engine), nameof(AppSettings.IsLight), nameof(AppSettings.Colors), nameof(AppSettings.LightColors), nameof(AppSettings.FindErrors),
        nameof(AppSettings.Recording), nameof(AppSettings.AutoRecord), nameof(AppSettings.AskRecording), nameof(AppSettings.AskLimit), nameof(AppSettings.CompressRecordings), nameof(AppSettings.ReplaceRecordings), nameof(AppSettings.HardwareVideo), nameof(AppSettings.Keys), nameof(AppSettings.RecordingFolder), nameof(AppSettings.SceneFolders), nameof(AppSettings.RecordingLimitMb), nameof(AppSettings.BackupLimitMb), nameof(AppSettings.AskBackup), nameof(AppSettings.HistoryLimitMb), nameof(AppSettings.LeagueLimitMb), nameof(AppSettings.ScreenLimit),
        nameof(AppSettings.CodePage), nameof(AppSettings.AskEncoding), nameof(AppSettings.ScreenText), nameof(AppSettings.CodeText), nameof(AppSettings.WarnColors),
    ];

    private readonly AppSettings _settings, _draft;
    private readonly Storage _storage;
    private readonly Dictionary<Storage.Kind, TextBlock> _usage = [];
    private readonly List<Limit> _limits = [];

    private sealed record Limit(Storage.Kind Kind, TextBox Box, Func<AppSettings, int> Of, Action<AppSettings, int> Set, Action Prune);

    /// <summary>設定が変わった。</summary>
    public event Action? Applied;

    public SettingsWindow(AppSettings settings, Storage storage)
    {
        InitializeComponent();
        (_settings, _draft, _storage) = (settings, settings.Copy(), storage);
        (Width, Height) = (Math.Min(Width * AppFonts.Scale, SystemParameters.WorkArea.Width), Height * AppFonts.Scale);
        MaxHeight = SystemParameters.WorkArea.Height;
        (settings.Language switch { "ja" => Japanese, "zh-Hans" => Chinese, _ => English }).IsChecked = true;
        FindErrors.IsChecked = settings.FindErrors;
        AskBackup.IsChecked = settings.AskBackup;
        AskRecording.IsChecked = settings.AskRecording;
        AutoRecord.IsChecked = settings.AutoRecord;
        AskLimit.IsChecked = settings.AskLimit;
        var replace = Ui.Check("Settings_Replace", settings.ReplaceRecordings, on => _draft.ReplaceRecordings = on);
        (replace.Margin, replace.IsEnabled) = (new Thickness(22, 4, 0, 0), settings.CompressRecordings);
        Compress.Children.Add(Ui.Check("Settings_Compress", settings.CompressRecordings, on => replace.IsEnabled = _draft.CompressRecordings = on));
        Compress.Children.Add(replace);
        var note = Ui.Text("Settings_CompressNote", "Sub");
        (note.TextWrapping, note.Margin) = (TextWrapping.Wrap, new Thickness(0, 4, 0, 0));
        Compress.Children.Add(note);
        Hardware.Children.Add(Ui.Field("Settings_Hardware", Ui.Combo("HardwareVideo", ["Settings_HardwareAuto", "Settings_HardwareOff"], settings.HardwareVideo ? 0 : 1, i => _draft.HardwareVideo = i == 0)));
        ShowHardware();
        ShowKeys();
        ShowRecPlace();
        AddStore(Storage.Kind.Recordings, "RecLimit", s => s.RecordingLimitMb, (s, mb) => s.RecordingLimitMb = mb, storage.PruneRecordings);
        AddStore(Storage.Kind.Backups, "BackupLimit", s => s.BackupLimitMb, (s, mb) => s.BackupLimitMb = mb, storage.PruneBackups);
        AddStore(Storage.Kind.History, "HistoryLimit", s => s.HistoryLimitMb, (s, mb) => s.HistoryLimitMb = mb, storage.PruneHistory);
        AddStore(Storage.Kind.League, "LeagueLimit", s => s.LeagueLimitMb, (s, mb) => s.LeagueLimitMb = mb, storage.PruneLists);
        AddStore(Storage.Kind.Screen, "ScreenLimit", s => s.ScreenLimit, (s, count) => s.ScreenLimit = count, storage.PruneLists);
        var codes = TextFile.CodePages.Where(c => c != TextFile.Utf8Page).ToList();
        var usual = Ui.Combo("CodePage", codes.Select(c => "Enc_" + c), codes.IndexOf(settings.CodePage), i => _draft.CodePage = codes[i]);
        ShowFonts();
        var warn = Ui.Text("Warn_Note", "Sub");
        warn.TextWrapping = TextWrapping.Wrap;
        Ui.Fill(SpritePage, Ui.Check("Warn_On", settings.WarnColors, on => _draft.WarnColors = on), warn);
        Encodings.Children.Add(Ui.Section("Settings_Encoding"));
        Encodings.Children.Add(Ui.Field("Settings_CodePage", usual));
        Encodings.Children.Add(Ui.Check("Enc_Ask", settings.AskEncoding, on => _draft.AskEncoding = on));
        AppColors.Use(_draft);
        ColorPage.Child = ColorsView.Make(_draft);
        // MUGENがまだない時は、足す所を見せる。
        if (settings.Engines.Count == 0) Pages.SelectedIndex = 1;
        Loc.Current.PropertyChanged += OnTexts;
        Closed += (_, _) =>
        {
            Loc.Current.PropertyChanged -= OnTexts;
            // 適用していない色と文字と言語は、元に戻す。
            AppColors.Use(_settings);
            AppFonts.Use(_settings);
            if (_settings.Language is { } language && language != Loc.Current.Language) Loc.Current.Language = language;
        };
        ShowUsage();
        ShowEngines();
        ShowSceneFolders();
    }

    private void OnOk(object sender, RoutedEventArgs e) { if (Apply()) Close(); }
    private void OnApply(object sender, RoutedEventArgs e) { if (Apply()) ShowUsage(); }

    private bool Apply()
    {
        foreach (var limit in _limits)
        {
            var isLimit = int.TryParse(limit.Box.Text.Trim(), out var mb) && mb is >= 1 and <= 1_000_000;
            if (isLimit && (mb == limit.Of(_settings) || MayShrink(limit.Kind, mb))) { limit.Set(_draft, mb); continue; }
            Problem.Text = isLimit ? "" : Loc.Current["Store_BadLimit"];
            limit.Box.Text = limit.Of(_settings).ToString();
            Pages.SelectedItem = StoragePage;
            return false;
        }
        // 記録の場所も替えた時は、替えた先のものを、たずねずに消さない。
        var changed = _limits.Where(l => l.Of(_draft) != l.Of(_settings) && (l.Kind != Storage.Kind.Recordings || _draft.RecordingPlace == _settings.RecordingPlace)).ToList();
        _settings.Put(_draft.Take(Names), Names);
        TextFile.Usual = _settings.CodePage;
        Shortcuts.Current.Use(_settings.Keys);
        try
        {
            _settings.Save();
            Problem.Text = "";
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Problem.Text = Loc.Current.Format("Settings_SaveFailed", e.Message); }
        foreach (var limit in changed) limit.Prune();
        Applied?.Invoke();
        return Problem.Text.Length == 0;
    }

    private bool _showingRecording;
    /// <summary>選んでいるMUGENでできる方式を見せる。できない方式の設定も、選び直すまでは残す。</summary>
    private void ShowRecording()
    {
        bool can;
        try { can = _draft.Engine is not { } path || MugenSession.IsComplete(MugenSession.SupportedName(path)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { can = true; }
        RecordDialog.Allow(RecValues, can);
        _showingRecording = true;
        (_draft.Recording switch { RecordingMode.None => RecNone, RecordingMode.Values when can => RecValues, RecordingMode.Whole => RecWhole, _ => RecFull }).IsChecked = true;
        _showingRecording = false;
    }

    private void OnRecording(object sender, RoutedEventArgs e) { if (!_showingRecording) _draft.Recording = RecNone.IsChecked == true ? RecordingMode.None : RecValues.IsChecked == true ? RecordingMode.Values : RecWhole.IsChecked == true ? RecordingMode.Whole : RecordingMode.Full; }

    private void OnAutoRecord(object sender, RoutedEventArgs e) => _draft.AutoRecord = AutoRecord.IsChecked == true;

    private void OnAskRecording(object sender, RoutedEventArgs e) => _draft.AskRecording = AskRecording.IsChecked == true;

    private void OnAskLimit(object sender, RoutedEventArgs e) => _draft.AskLimit = AskLimit.IsChecked == true;

    /// <summary>初めて調べる時は、ドライバーの読み込みを待つ。</summary>
    private async void ShowHardware()
    {
        var name = await Task.Run(() => Workbench.Debug.RecordingConverter.HardwareName);
        HardwareFound.Text = name is null ? Loc.Current["Settings_HardwareNone"] : Loc.Current.Format("Settings_HardwareFound", name);
    }

    // ---- 文字 ----

    private void ShowFonts()
    {
        Fonts.Children.Clear();
        var tongue = System.Windows.Markup.XmlLanguage.GetLanguage(_draft.Language switch { "ja" => "ja-jp", "zh-Hans" => "zh-cn", _ => "en-us" });
        var families = System.Windows.Media.Fonts.SystemFontFamilies.Select(f => (f.Source, Name: f.FamilyNames.TryGetValue(tongue, out var own) ? own : f.Source)).OrderBy(f => f.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        void Add(string id, TextLook now, TextLook usual, Action<TextLook> set)
        {
            void Change(TextLook next) { now = next; set(next); AppFonts.Use(_draft); }
            var family = Ui.Id(new ComboBox { Width = 230, MaxDropDownHeight = 420 }, id + "Family");
            var first = new ComboBoxItem();
            first.SetBinding(ContentProperty, Loc.Bind("Font_Usual"));
            family.Items.Add(first);
            foreach (var f in families) family.Items.Add(new ComboBoxItem { Content = f.Name });
            family.SelectedIndex = families.FindIndex(f => f.Source == now.Name) + 1;
            family.SelectionChanged += (_, _) => Change(now with { Name = family.SelectedIndex <= 0 ? null : families[family.SelectedIndex - 1].Source });
            var size = Ui.Id(new ComboBox(), id + "Size");
            for (var i = TextLook.Least; i <= TextLook.Most; i++) size.Items.Add(i);
            size.SelectedItem = (int)now.Size;
            size.SelectionChanged += (_, _) => Change(now with { Size = (int)size.SelectedItem });
            var weight = Ui.Combo(id + "Weight", ["Font_Thin", "Font_Regular", "Font_Semi", "Font_Bold"], Array.IndexOf(TextLook.Weights, now.Weight), i => Change(now with { Weight = TextLook.Weights[i] }));
            weight.Margin = default;
            var italic = Ui.Id(Ui.Check("Font_Italic", now.IsItalic, on => Change(now with { IsItalic = on })), id + "Italic");
            var reset = Ui.Id(Ui.Button("Font_Reset", () => { (family.SelectedIndex, size.SelectedItem, weight.SelectedIndex, italic.IsChecked) = (0, (int)usual.Size, Array.IndexOf(TextLook.Weights, usual.Weight), usual.IsItalic); }), id + "Reset");
            Ui.Fill(Fonts, Ui.Section(id), Ui.Wrap(Ui.Field("Font_Family", family), Ui.Field("Font_Size", size), Ui.Field("Font_Weight", weight), italic, reset));
        }
        Add("Font_Screen", _draft.ScreenText, TextLook.Screen, look => _draft.ScreenText = look);
        Add("Font_Code", _draft.CodeText, TextLook.Code, look => _draft.CodeText = look);
        var sample = Views.DefView.NewEditor("FontSample");
        (sample.Text, sample.IsReadOnly, sample.Height, sample.Margin) = (ColorsView.Sample, true, 110, new Thickness(0, 0, 0, 6));
        var note = Ui.Text("Font_Note", "Sub");
        (note.TextWrapping, note.Margin) = (TextWrapping.Wrap, new Thickness(0, 0, 0, 14));
        Ui.Fill(Fonts, sample, note);
    }

    // ---- ショートカット ----

    private void ShowKeys()
    {
        KeyRows.Children.Clear();
        KeyRows.RowDefinitions.Clear();
        foreach (var item in Shortcuts.All)
        {
            var row = KeyRows.RowDefinitions.Count;
            KeyRows.RowDefinitions.Add(new RowDefinition());
            void Put(FrameworkElement part, int column, Thickness margin)
            {
                (part.Margin, part.VerticalAlignment) = (margin, VerticalAlignment.Center);
                Grid.SetRow(part, row);
                Grid.SetColumn(part, column);
                KeyRows.Children.Add(part);
            }
            var press = Shortcuts.Of(item.Id, _draft.Keys);
            Put(Ui.Text(item.Name, "FieldName"), 0, new Thickness(0, 3, 14, 3));
            var choose = Ui.Id(new Button { Content = press.Shown, MinWidth = 150 }, "Key_" + item.Id);
            choose.Click += (_, _) => Choose(item, choose);
            Put(choose, 1, new Thickness(0, 3, 6, 3));
            var reset = Ui.Id(Ui.Button("Settings_KeyReset", () => SetKey(item, item.Usual)), "KeyReset_" + item.Id);
            reset.HorizontalAlignment = HorizontalAlignment.Left;
            reset.Visibility = press == item.Usual ? Visibility.Hidden : Visibility.Visible;
            Put(reset, 2, new Thickness(0, 3, 0, 3));
            // MUGENの窓が前にある時も効くのは、記録のキーだけ。
            if (item.Id != Shortcuts.Record || !press.IsEngineKey) continue;
            row++;
            KeyRows.RowDefinitions.Add(new RowDefinition());
            var warning = Ui.Id(new TextBlock { Text = Loc.Current.Format("Settings_KeyOfEngine", press.Shown), Foreground = (Brush)FindResource("Run"), TextWrapping = TextWrapping.Wrap }, "KeyOfEngine");
            Grid.SetColumnSpan(warning, 3);
            Put(warning, 0, new Thickness(0, 0, 0, 6));
        }
    }

    /// <summary>次に押されたキーに決める。Escか、ほかの所を押せばやめる。</summary>
    private void Choose(Shortcuts.Entry item, Button button)
    {
        KeyProblem.Text = "";
        Shortcuts.Current.IsChoosing = true;
        button.Content = Loc.Current["Settings_KeyPress"];
        button.Focus();
        button.PreviewKeyDown += OnKey;
        button.LostKeyboardFocus += OnLeave;
        void OnLeave(object sender, KeyboardFocusChangedEventArgs e) => End();
        void End()
        {
            button.PreviewKeyDown -= OnKey;
            button.LostKeyboardFocus -= OnLeave;
            Shortcuts.Current.IsChoosing = false;
            button.Content = Shortcuts.Of(item.Id, _draft.Keys).Shown;
        }
        void OnKey(object sender, KeyEventArgs e)
        {
            e.Handled = true;
            var press = Press.Of(e);
            // 一緒に押すキーだけでは、まだ決めない。
            if (press.Key is Key.LeftCtrl or Key.RightCtrl or Key.LeftShift or Key.RightShift or Key.LeftAlt or Key.RightAlt or Key.LWin or Key.RWin) return;
            End();
            if (press.Key != Key.Escape) SetKey(item, press);
        }
    }

    private void SetKey(Shortcuts.Entry item, Press press)
    {
        var used = Shortcuts.All.FirstOrDefault(i => i != item && Shortcuts.Of(i.Id, _draft.Keys) == press);
        KeyProblem.Text = !Shortcuts.IsUsable(item.Id, press) ? Loc.Current.Format("Settings_KeyBad", press.Shown)
            : used is not null ? Loc.Current.Format("Settings_KeyUsed", press.Shown, Loc.Current[used.Name]) : "";
        if (KeyProblem.Text.Length > 0) return;
        if (press == item.Usual) _draft.Keys.Remove(item.Id);
        else _draft.Keys[item.Id] = press.ToString();
        ShowKeys();
        KeyRows.Children.OfType<Button>().First(b => System.Windows.Automation.AutomationProperties.GetAutomationId(b) == "Key_" + item.Id).Focus();
    }

    private void OnResetKeys(object sender, RoutedEventArgs e)
    {
        KeyProblem.Text = "";
        _draft.Keys.Clear();
        ShowKeys();
    }

    // ---- たまるデータ ----

    /// <param name="of">今の上限 (MB、画面のログだけは件数)。</param>
    private void AddStore(Storage.Kind kind, string id, Func<AppSettings, int> of, Action<AppSettings, int> set, Action prune)
    {
        var row = Stores.RowDefinitions.Count;
        Stores.RowDefinitions.Add(new RowDefinition());
        void Put(FrameworkElement item, int column, Thickness margin)
        {
            (item.Margin, item.VerticalAlignment) = (margin, VerticalAlignment.Center);
            Grid.SetRow(item, row);
            Grid.SetColumn(item, column);
            Stores.Children.Add(item);
        }
        var name = Ui.Text("Store_" + kind, "Sub");
        name.SetBinding(ToolTipProperty, Loc.Bind($"Store_{kind}Note"));
        Put(name, 0, new Thickness(0, 4, 14, 4));
        Put(_usage[kind] = Ui.Id(new TextBlock(), "Usage_" + kind), 1, new Thickness(0, 4, 10, 4));
        var isCount = kind == Storage.Kind.Screen;
        var about = isCount ? "Store_CountLimit" : "Settings_RecLimit";
        var limit = Ui.Id(new TextBox { Width = 80, Text = of(_settings).ToString(), TextAlignment = TextAlignment.Right }, id);
        limit.SetBinding(ToolTipProperty, Loc.Bind(about));
        limit.SetBinding(System.Windows.Automation.AutomationProperties.NameProperty, Loc.Bind(about));
        _limits.Add(new(kind, limit, of, set, prune));
        Put(Ui.Text("Store_Limit"), 2, new Thickness(0, 4, 8, 4));
        Put(limit, 3, new Thickness(0, 4, 4, 4));
        Put(isCount ? Ui.Text("Store_Each") : new TextBlock { Text = "MB" }, 4, new Thickness(0, 4, 12, 4));
        var clear = Ui.Button("Store_Clear", () => Clear([kind], new Message("Store_Confirm", new Message("Store_" + kind))));
        System.Windows.Automation.AutomationProperties.SetAutomationId(clear, "Clear_" + kind);
        Put(clear, 5, new Thickness(0, 4, 0, 4));
    }

    /// <summary>上限を下げて消えるものがある時は、量を見せて確かめる。</summary>
    private bool MayShrink(Storage.Kind kind, int mb) => _storage.Excess(kind, mb) is not (> 0 and var gone)
        || MessageBox.Show(this, kind == Storage.Kind.Screen ? Loc.Current.Format("Store_ShrinkCount", new Message("Store_" + kind), mb, gone) : Loc.Current.Format("Store_Shrink", new Message("Store_" + kind), mb, gone / 1e6), Loc.Current["AppName"], MessageBoxButton.OKCancel, MessageBoxImage.Warning, MessageBoxResult.Cancel) == MessageBoxResult.OK;

    private void OnTexts(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        KeyProblem.Text = "";
        ShowKeys();
        ShowUsage();
    }

    private async void ShowUsage()
    {
        _usage[Storage.Kind.Screen].Text = Loc.Current.Format("Store_Count", _storage.ScreenCount);
        foreach (var kind in new[] { Storage.Kind.Recordings, Storage.Kind.Backups, Storage.Kind.History, Storage.Kind.League })
        {
            var (count, bytes) = await Task.Run(() => _storage.Measure(kind));
            _usage[kind].Text = Loc.Current.Format("Store_Count", count) + (count == 0 ? "" : bytes < 1_000_000_000 ? $"   {bytes / 1e6:0.0} MB" : $"   {bytes / 1e9:0.0} GB");
        }
    }

    private void OnClearAll(object sender, RoutedEventArgs e) => Clear(Enum.GetValues<Storage.Kind>(), new Message("Store_ConfirmAll"));

    private void Clear(Storage.Kind[] kinds, Message question)
    {
        var kept = WithKept.IsChecked == true;
        var text = question + (kinds.Contains(Storage.Kind.Recordings) ? "\n\n" + Loc.Current[kept ? "Store_KeptToo" : "Store_KeptStay"] : "");
        if (MessageBox.Show(this, text, Loc.Current["AppName"], MessageBoxButton.OKCancel, MessageBoxImage.Warning, MessageBoxResult.Cancel) != MessageBoxResult.OK) return;
        var left = kinds.Sum(kind => _storage.Clear(kind, kept));
        Problem.Text = left == 0 ? "" : Loc.Current.Format("Store_Left", left);
        ShowUsage();
    }

    /// <summary>前の場所の記録は動かさない。「ファイルから開く」で見られる。</summary>
    private void OnRecPlace(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog { Title = Loc.Current["Settings_RecPlace"] };
        if (dialog.ShowDialog(this) != true) return;
        _draft.RecordingFolder = dialog.FolderName;
        ShowRecPlace();
    }

    private void OnSceneFolder(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog { Title = Loc.Current["Settings_SceneAdd"] };
        if (dialog.ShowDialog(this) != true || _draft.SceneFolders.Contains(dialog.FolderName, StringComparer.OrdinalIgnoreCase)) return;
        _draft.SceneFolders.Add(dialog.FolderName);
        ShowSceneFolders();
    }

    private void ShowSceneFolders()
    {
        SceneFolders.Children.Clear();
        foreach (var folder in _draft.SceneFolders)
        {
            var remove = Ui.Button("Settings_Remove", () => { _draft.SceneFolders.Remove(folder); ShowSceneFolders(); });
            DockPanel.SetDock(remove, Dock.Right);
            SceneFolders.Children.Add(Ui.Fill(new DockPanel { Margin = new Thickness(0, 4, 0, 0) }, remove, new TextBlock { Text = folder, ToolTip = folder, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center }));
        }
    }

    private void ShowRecPlace() => RecPlace.Text = (string)(RecPlace.ToolTip = _draft.RecordingPlace);

    private void OnAskBackup(object sender, RoutedEventArgs e) => _draft.AskBackup = AskBackup.IsChecked == true;
    private void OnFindErrors(object sender, RoutedEventArgs e) => _draft.FindErrors = FindErrors.IsChecked == true;

    private void OnLanguage(object sender, RoutedEventArgs e) => Loc.Current.Language = _draft.Language = Japanese.IsChecked == true ? "ja" : Chinese.IsChecked == true ? "zh-Hans" : "en";

    private void OnAdd(object sender, RoutedEventArgs e) { if (PickEngine(_draft, this)) ShowEngines(); }

    /// <summary>MUGENの実行ファイルを選んでもらい、使うものにする。保存はしない。</summary>
    internal static bool PickEngine(AppSettings settings, Window owner)
    {
        var dialog = new OpenFileDialog { Filter = Loc.Current["Settings_EngineFilter"] + " (*.exe)|*.exe", Title = Loc.Current["Settings_AddEngine"] };
        if (dialog.ShowDialog(owner) != true) return false;
        if (!settings.Engines.Contains(dialog.FileName, StringComparer.OrdinalIgnoreCase)) settings.Engines.Add(dialog.FileName);
        settings.Engine = settings.Engines.First(p => p.Equals(dialog.FileName, StringComparison.OrdinalIgnoreCase));
        return true;
    }

    private void ShowEngines()
    {
        NoEngine.Visibility = _draft.Engines.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        Engines.Children.Clear();
        foreach (var path in _draft.Engines)
        {
            var row = new DockPanel { Margin = new Thickness(0, 3, 0, 3) };
            var remove = new Button();
            remove.SetBinding(ContentProperty, Loc.Bind("Settings_Remove"));
            remove.Click += (_, _) =>
            {
                _draft.Engines.Remove(path);
                if (_draft.Engine == path) _draft.Engine = _draft.Engines.FirstOrDefault();
                ShowEngines();
            };
            var (key, note, color) = Describe(path);
            var status = new TextBlock { Margin = new Thickness(8, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center, Foreground = (Brush)FindResource(color) };
            status.SetBinding(TextBlock.TextProperty, Loc.Bind(key));
            if (note is not null) status.SetBinding(ToolTipProperty, Loc.Bind(note));
            var choose = new RadioButton { GroupName = "exe", IsChecked = path == _draft.Engine, ToolTip = path, Margin = new Thickness(),
                Content = new TextBlock { Text = path, TextTrimming = TextTrimming.CharacterEllipsis } };
            choose.Checked += (_, _) => { _draft.Engine = path; ShowRecording(); };
            DockPanel.SetDock(remove, Dock.Right);
            DockPanel.SetDock(status, Dock.Right);
            row.Children.Add(remove);
            row.Children.Add(status);
            row.Children.Add(choose);
            Engines.Children.Add(row);
        }
        ShowRecording();
    }

    internal static (string Key, string? Note, string Color) Describe(string path)
    {
        try
        {
            return MugenSession.SupportedName(path) is not { } name ? ("Settings_EngineUnknown", "Settings_EngineUnknownNote", "Run")
                : MugenSession.IsComplete(name) ? ("Settings_EngineSupported", null, "Green") : ("Settings_EnginePartial", name == "IKEMEN GO" ? "Settings_EngineIkemenNote" : "Settings_EnginePartialNote", "Green");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return ("Settings_EngineMissing", null, "Red"); }
    }
}
