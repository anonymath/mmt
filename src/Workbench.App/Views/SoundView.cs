using System.Diagnostics;
using System.IO;
using System.Media;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using Workbench.App.Sprites;
using Workbench.Formats;

namespace Workbench.App.Views;

/// <summary>「音声」の画面。一覧、波形、使っている場所、点検の4つの欄。</summary>
public sealed partial class SoundView
{
    private sealed class Row(Sound sound, string label, string note, string length, Brush color)
    {
        public Sound Sound => sound;
        public string Name => sound.ToString();
        public string Note => note;
        public string Label => label;
        public Visibility HasLabel => label.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        public Visibility HasNote => note.Length > 0 || label.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        public string Length => length;
        public Brush Color => color;
        public bool IsSame(Row o) => ReferenceEquals(sound, o.Sound) && label == o.Label && note == o.Note && length == o.Length && color == o.Color;
    }

    private readonly CodeWorkspace _code;
    private readonly Action<string> _go;
    private readonly AppSettings _settings;
    private readonly Action _save;
    private readonly LabelBox _label = Ui.Id(new LabelBox(), "SoundLabel");
    private readonly SpriteListView.Rows _list = Ui.Id(new SpriteListView.Rows { SelectionMode = SelectionMode.Extended, BorderThickness = default, Background = Brushes.Transparent, HorizontalContentAlignment = HorizontalAlignment.Stretch }, "SoundList");
    private readonly ListBox _used = Lines("SoundUses"), _checks = Lines("SoundChecks");
    private readonly TextBlock _count = Ui.Plain("SoundCount"), _info = Ui.Plain("SoundInfo"), _usedNote = Ui.Plain("SoundUsedNote"), _cutNote = Ui.Plain("SoundCut");
    private readonly NumberBox _group = Ui.Id(new NumberBox { Maximum = int.MaxValue }, "SoundGroup"), _number = Ui.Id(new NumberBox { Maximum = int.MaxValue }, "SoundNumber");
    private readonly Slider _volume = Ui.Id(new Slider { Width = 110, Maximum = 1, Value = .6, SmallChange = .05, LargeChange = .2, VerticalAlignment = VerticalAlignment.Center, Margin = Ui.Gap }, "SoundVolume");
    private readonly Slider _pan = Ui.Id(new Slider { Width = 90, Minimum = -100, Maximum = 100, TickFrequency = 10, IsSnapToTickEnabled = true, SmallChange = 10, LargeChange = 50, AutoToolTipPlacement = System.Windows.Controls.Primitives.AutoToolTipPlacement.TopLeft, VerticalAlignment = VerticalAlignment.Center }, "SoundPan");
    private readonly CheckBox _loop;
    private readonly WavePicture _wave = new() { Margin = new Thickness(0, 4, 0, 6) };
    private readonly Button _add, _replace, _export, _delete, _play, _erase, _split, _trim, _convert, _join, _tidy, _sort;
    private readonly DispatcherTimer _timer = new(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(30) };
    private readonly Stopwatch _clock = new();
    private SoundPlayer? _player;
    /// <summary>鳴らしている所の始まりと長さ (秒)。</summary>
    private (double From, double Length) _played;
    private SoundDocument? _doc;
    private IReadOnlyList<Sound> _before = [];
    private CharacterMap? _map;
    private List<Row> _rows = [];
    private List<SoundUse> _uses = [];
    private bool _isShowing;
    /// <summary>コピーした音。ほかのキャラにも貼れる。</summary>
    private List<Sound> _copied = [];

    public SoundView(CodeWorkspace code, Action<string> go, AppSettings settings, Action save)
    {
        (_code, _go, _settings, _save) = (code, go, settings, save);
        ScrollViewer.SetHorizontalScrollBarVisibility(_list, ScrollBarVisibility.Disabled);
        _list.ItemTemplate = Ui.Template(() =>
        {
            var row = new FrameworkElementFactory(typeof(DockPanel));
            FrameworkElementFactory Side(string path, double width, Dock side, string? brush = null) { var cell = Ui.TextCell(path, width, brush); cell.SetValue(DockPanel.DockProperty, side); return cell; }
            var length = Side(nameof(Row.Length), 46, Dock.Right, "SubFore");
            length.SetValue(FrameworkElement.MarginProperty, new Thickness(8, 0, 0, 0));
            row.AppendChild(length);
            var name = Side(nameof(Row.Name), 84, Dock.Left);
            name.SetBinding(TextBlock.ForegroundProperty, new Binding(nameof(Row.Color)) { Mode = BindingMode.OneWay });
            row.AppendChild(name);
            var texts = new FrameworkElementFactory(typeof(StackPanel));
            foreach (var (path, shown, brush) in new[] { (nameof(Row.Label), nameof(Row.HasLabel), "Fore"), (nameof(Row.Note), nameof(Row.HasNote), "SubFore") })
            {
                var text = Ui.TextCell(path, brush: brush);
                text.SetBinding(UIElement.VisibilityProperty, new Binding(shown) { Mode = BindingMode.OneWay });
                texts.AppendChild(text);
            }
            row.AppendChild(texts);
            return row;
        });
        var style = new Style(typeof(ListBoxItem), (Style)Application.Current.Resources["ListItem"]);
        style.Setters.Add(new Setter(FrameworkElement.ToolTipProperty, new Binding(nameof(Row.Name)) { Mode = BindingMode.OneWay }));
        style.Setters.Add(new Setter(System.Windows.Automation.AutomationProperties.NameProperty, new Binding(nameof(Row.Name)) { Mode = BindingMode.OneWay }));
        _list.ItemContainerStyle = style;
        _list.SelectionChanged += (_, e) =>
        {
            if (_isShowing || _doc is null || _list.SelectedItems.Count == 0) return;
            var chosen = _list.SelectedItems.Cast<Row>().ToHashSet();
            _doc.Select([.. Enumerable.Range(0, _rows.Count).Where(i => chosen.Contains(_rows[i]))], _rows.IndexOf((Row)(_list.Newest(e) ?? _list.SelectedItems[^1]!)));
            Stop();
            ShowSound();
        };
        _list.MouseDoubleClick += (_, e) => { if (e.OriginalSource is FrameworkElement { DataContext: Row }) Play(); };
        _list.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Space) { if (_player is null) Play(); else Stop(); }
            else if (e.Key == Key.Delete) Delete();
            else if (e.Key == Key.F2) _label.Edit();
            else if (Keyboard.Modifiers == ModifierKeys.Control && e.Key is (Key.X or Key.C or Key.V or Key.A)) (e.Key switch { Key.X => (Action)Cut, Key.C => Copy, Key.V => Paste, _ => SelectAll })();
            else return;
            e.Handled = true;
        };
        _list.AllowDrop = true;
        _list.DragOver += (_, e) => { e.Effects = _doc is not null && Dropped(e).Length > 0 ? DragDropEffects.Copy : DragDropEffects.None; e.Handled = true; };
        _list.Drop += (_, e) =>
        {
            e.Handled = true;
            // 落とした側のソフトを待たせないよう、受け取ってから読む。
            if (Dropped(e) is { Length: > 0 } files) _list.Dispatcher.BeginInvoke(() => Add(files));
        };
        List = Ui.Fill(new DockPanel { Margin = new Thickness(6) }, Top(_count), _list);

        (_add, _replace, _export, _delete) = (Ui.Lead(Ui.Button("Snd_Add", Add, "Snd_AddNote")), Ui.Button("Snd_Replace", Replace, "Snd_ReplaceNote"), Ui.Button("Snd_Export", Export), Ui.Button("Snd_Delete", Delete));
        _play = Ui.Lead(Ui.Button("Snd_Play", Play, "Snd_PlayNote"));
        void Again() { if (_player is not null) Play(); }
        _loop = Ui.Check("Snd_Loop", false, _ => Again(), "Snd_LoopNote");
        var again = Later(Again);
        _volume.ValueChanged += (_, _) => again();
        _pan.ValueChanged += (_, _) => again();
        _pan.MouseDoubleClick += (_, _) => _pan.Value = 0;
        var pan = Ui.Field("Snd_Pan", _pan);
        pan.SetBinding(FrameworkElement.ToolTipProperty, Loc.Bind("Snd_PanNote"));
        (_erase, _split, _trim) = (Ui.Button("Snd_Erase", Erase, "Snd_EraseNote"), Ui.Button("Snd_Split", Split, "Snd_SplitNote"), Ui.Button("Snd_Trim", Trim, "Snd_TrimNote"));
        (_convert, _join, _tidy, _sort) = (Ui.Button("Snd_Convert", Convert, "Snd_ConvertNote"), Ui.Button("Snd_Join", Join, "Snd_JoinNote"), Ui.Button("Snd_Tidy", Tidy, "Snd_TidyNote"), Ui.Button("Snd_Sort", Sort));
        foreach (var box in new[] { _group, _number })
        {
            box.Entered += n => Renumber(box, n);
            box.Stepped += by => { if (int.TryParse(box.Text, out var n)) Renumber(box, Math.Max(0, n + by)); };
        }
        _label.SetBinding(FrameworkElement.ToolTipProperty, Loc.Bind("Snd_LabelNote"));
        _label.Entered += label =>
        {
            if (_doc?.Current is not { } sound || _code.Current is not { } character) return;
            var labels = LabelsOf(character);
            if (label.Length > 0) labels[KeyOf(sound)] = label; else labels.Remove(KeyOf(sound));
            Keep(character, labels);
            // 一覧を作り直すので、ほかの行を押して決めた時は、その行が選ばれた後にする。
            _list.Dispatcher.BeginInvoke(Show);
        };
        var bottom = Ui.Stack(Ui.Wrap(_play, Ui.Button("Snd_Stop", Stop), _loop, Ui.Field("Snd_Volume", _volume), pan, Ui.Field("Snd_Number", _group, _number), Ui.Field("Label", _label)), Ui.Wrap(_erase, _split, _trim, _convert, _join, _tidy, _sort), Ui.Wrap(_add, _replace, _export, _delete));
        DockPanel.SetDock(bottom, Dock.Bottom);
        Wave = Ui.Fill(new DockPanel { Margin = new Thickness(10, 8, 10, 4) }, Top(_info), Top(_cutNote), bottom, _wave);
        Ui.Id(_wave, "SoundWave");
        _wave.Pressed += Play;
        _wave.Chosen += () => { Stop(); ShowCut(); };
        Used = Ui.Fill(new DockPanel { Margin = new Thickness(6) }, Top(_usedNote), _used);
        Checks = _checks;
        _timer.Tick += (_, _) => { if (_doc?.Current?.Wave is { } wave && (_loop.IsChecked == true || _clock.Elapsed.TotalSeconds < _played.Length)) _wave.Position = (_played.From + _clock.Elapsed.TotalSeconds % _played.Length) / wave.Seconds; else Stop(); };

        _list.ContextMenu = new ContextMenu();
        List<(MenuItem Item, Button Same)> same = [];
        MenuItem As(string key, Action press, Button button) { var item = Ui.Item(key, press); same.Add((item, button)); return item; }
        var (paste, over) = (Ui.Item("Spr_Paste", Paste, "Ctrl+V"), Ui.Item("Snd_PasteOver", PasteOver));
        foreach (var item in new object[]
        {
            Ui.Item("Edit_Cut", Cut, "Ctrl+X"), Ui.Item("Edit_Copy", Copy, "Ctrl+C"), paste, over, Ui.Item("Snd_Delete", Delete, "Del"),
            new Separator(), Ui.Item("Label_Edit", _label.Edit, "F2"), Ui.Item("Spr_SelectAll", SelectAll, "Ctrl+A"), Ui.Item("Spr_SelectGroup", SelectGroup),
            new Separator(), As("Snd_Play", Play, _play), As("Snd_Join", Join, _join), As("Snd_Trim", Trim, _trim), As("Snd_Convert", Convert, _convert), As("Snd_Tidy", Tidy, _tidy), As("Snd_Sort", Sort, _sort),
            new Separator(), As("Snd_Add", Add, _add), As("Snd_Replace", Replace, _replace), As("Snd_Export", Export, _export),
        }) _list.ContextMenu.Items.Add(item);
        // 今できないものは、下のボタンと同じく押せなくする。
        _list.ContextMenu.Opened += (_, _) => { foreach (var (item, button) in same) item.IsEnabled = button.IsEnabled; paste.IsEnabled = over.IsEnabled = _copied.Count > 0; };

        code.Changed += Connect;
        code.MapChanged += Connect;
        code.SoundsChanged += Connect;
        Loc.Current.PropertyChanged += (_, _) => Show();
        List.IsVisibleChanged += (_, _) => { if (List.IsVisible) Connect(); else Stop(); };
        Show();
    }

    public FrameworkElement List { get; }
    public FrameworkElement Wave { get; }
    public FrameworkElement Used { get; }
    public FrameworkElement Checks { get; }

    /// <summary>続けて呼ばれたら、落ち着いてから1回だけ動かす。</summary>
    private static Action Later(Action act)
    {
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(150) };
        timer.Tick += (_, _) => { timer.Stop(); act(); };
        return () => { timer.Stop(); timer.Start(); };
    }

    private static Brush Brush(string key) => (Brush)Application.Current.Resources[key];
    private static T Top<T>(T item) where T : UIElement { DockPanel.SetDock(item, Dock.Top); return item; }

    /// <summary>押すと、その行の動きをする一覧。</summary>
    private static ListBox Lines(string id)
    {
        var list = Ui.Id(new ListBox { BorderThickness = default, Background = Brushes.Transparent, HorizontalContentAlignment = HorizontalAlignment.Stretch, ItemContainerStyle = (Style)Application.Current.Resources["ListItem"] }, id);
        ScrollViewer.SetHorizontalScrollBarVisibility(list, ScrollBarVisibility.Disabled);
        list.SelectionChanged += (_, _) => { if (list.SelectedItem is ListBoxItem { Tag: Action press } item) { item.IsSelected = false; press(); } };
        return list;
    }

    private static ListBoxItem Line(string text, string brush, Action? press) => new() { Content = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, Foreground = Brush(brush) }, Tag = press };

    /// <summary>今のキャラのSNDにつなぐ。この画面を見るまでは読まない。</summary>
    private void Connect()
    {
        if (!List.IsVisible) return;
        _code.OpenSounds();
        if (_doc != _code.Current?.Sounds)
        {
            Stop();
            if (_doc is not null) _doc.Changed -= OnChanged;
            _doc = _code.Current?.Sounds;
            if (_doc is not null) _doc.Changed += OnChanged;
            _before = _doc?.Items ?? [];
        }
        if (_map != _code.Map) (_map, _uses) = (_code.Map, _code.Map?.Sounds() ?? []);
        Show();
    }

    private void OnChanged() { Stop(); MoveLabels(); Show(); }

    // ---- ラベル ----

    private static string KeyOf(Sound s) => $"{s.Group},{s.Number}";

    private Dictionary<string, string> LabelsOf(OpenCharacter character) => new(_settings.SoundLabels.FirstOrDefault(l => CodeWorkspace.Same(l.Key, character.DefPath)).Value ?? []);

    private void Keep(OpenCharacter character, Dictionary<string, string> labels)
    {
        var key = _settings.SoundLabels.Keys.FirstOrDefault(k => CodeWorkspace.Same(k, character.DefPath)) ?? character.DefPath;
        if (labels.Count > 0) _settings.SoundLabels[key] = labels; else _settings.SoundLabels.Remove(key);
        _save();
    }

    /// <summary>番号が変わった音に、ラベルを付いて行かせる。元に戻した時も同じ。</summary>
    // shortcut: 消した音のラベルは番号に残る (元に戻せば出る)。同じ番号に別の音を足すと引き継ぐので、困る時は足す側で消す。
    private void MoveLabels()
    {
        var (before, now) = (_before, _doc?.Items ?? []);
        _before = now;
        if (_code.Current is not { } character || character.Sounds != _doc || LabelsOf(character) is not { Count: > 0 } old) return;
        var was = before.ToLookup(s => s.Data);
        var moved = now.Where(s => was[s.Data].Any() && was[s.Data].All(b => KeyOf(b) != KeyOf(s))).Select(s => (From: KeyOf(was[s.Data].First()), To: KeyOf(s))).ToList();
        if (moved.Count == 0) return;
        var labels = new Dictionary<string, string>(old);
        var left = now.Select(KeyOf).ToHashSet();
        foreach (var (from, _) in moved) if (!left.Contains(from)) labels.Remove(from);
        foreach (var (from, to) in moved) if (old.TryGetValue(from, out var label)) labels[to] = label; else labels.Remove(to);
        Keep(character, labels);
    }

    // ---- 見せる ----

    private bool Uses(SoundUse use, Sound sound) => use.Group == sound.Group && (use.Number is null || use.Number == sound.Number);

    /// <summary>コードになくても、倒れた時に本体が鳴らす (実測)。</summary>
    private static bool IsKnockOut(Sound sound) => (sound.Group, sound.Number) == (11, 0);

    /// <summary>番号が重なる時に、実際に鳴る方か。</summary>
    private bool IsFirst(Sound sound) => ReferenceEquals(_doc!.Find(sound.Group, sound.Number), sound);

    private void Show()
    {
        _isShowing = true;
        var items = _doc?.Items ?? [];
        var known = new HashSet<(int, int)>();
        var second = items.Where(s => !known.Add((s.Group, s.Number))).ToHashSet();
        var exact = _uses.Where(u => u is { Group: not null, Number: not null }).GroupBy(u => (u.Group!.Value, u.Number!.Value)).ToDictionary(g => g.Key, g => g.First());
        var wide = _uses.Where(u => u is { Group: not null, Number: null }).GroupBy(u => u.Group!.Value).ToDictionary(g => g.Key, g => g.First());
        SoundUse? UseOf(Sound s) => exact.GetValueOrDefault((s.Group, s.Number)) ?? wide.GetValueOrDefault(s.Group);
        string NameOf(CodePlace place) => place.State is { } n ? $"{n} {_map?.State(n)?.Name}" : "";
        var labels = _code.Current is { } owner ? LabelsOf(owner) : [];
        var rows = items.Select(s =>
        {
            var use = UseOf(s);
            return new Row(s, labels.GetValueOrDefault(KeyOf(s), ""), IsKnockOut(s) ? Loc.Current["Snd_KnockOut"] : use is null ? "" : NameOf(use.Place), s.Wave is { } w ? $"{w.Seconds:0.00}s" : "", Brush(!s.IsReadable || second.Contains(s) ? "Red" : use is null && !IsKnockOut(s) && _map is not null ? "SubFore" : "Fore"));
        }).ToList();
        if (rows.Count != _rows.Count || !rows.Zip(_rows).All(p => p.First.IsSame(p.Second))) _list.ItemsSource = _rows = rows;
        if (_doc is not null && !_list.SelectedItems.Cast<Row>().Select(r => _rows.IndexOf(r)).ToHashSet().SetEquals(_doc.Selected))
        {
            _list.Choose(_doc.Selected.Select(i => (object)_rows[i]));
            if (_doc.Current is not null) _list.ScrollIntoView(_rows[_doc.CurrentIndex]);
        }
        var character = _code.Current;
        _count.Text = character is null ? Loc.Current["Visual_None"] : character.IsReadingSounds ? Loc.Current["Code_Reading"] : _doc is not null ? Loc.Current.Format("Snd_Count", items.Count) : character.SoundProblem is { } problem ? Loc.Current.Format(problem.Key, problem.Values) : "";

        // 点検
        _checks.Items.Clear();
        if (_doc is not null)
        {
            foreach (var s in items.Where(s => !s.IsReadable)) _checks.Items.Add(Line(Loc.Current.Format("Snd_Unreadable", s), "Red", () => Choose(s)));
            foreach (var s in items.Where(second.Contains)) _checks.Items.Add(Line(Loc.Current.Format("Snd_Second", s), "Red", () => Choose(s)));
            foreach (var u in _uses.Where(u => u is { Group: { } g, Number: { } n } && !known.Contains((g, n)) || u is { Group: { } h, Number: null } && !items.Any(s => s.Group == h)))
                // -1 は「鳴らさない」の意味で書かれる。
                if (u.Group >= 0) _checks.Items.Add(Line(Loc.Current.Format("Snd_Missing", NameOf(u.Place).Trim(), $"{u.Group}, {(u.Number is { } n ? n : "?")}", u.Place.File), "Run", () => Open(u.Place)));
            var unused = rows.Count(r => r.Note.Length == 0 && UseOf(r.Sound) is null && !IsKnockOut(r.Sound));
            if (_map is not null && unused > 0) _checks.Items.Add(Line(Loc.Current.Format("Snd_Unused", unused), "SubFore", null));
            if (_uses.Count(u => u.Group is null) is > 0 and var unknown) _checks.Items.Add(Line(Loc.Current.Format("Snd_Unknown", unknown), "SubFore", null));
            if (_checks.Items.Count == 0 && _map is not null) _checks.Items.Add(Line(Loc.Current["Snd_AllGood"], "SubFore", null));
        }
        _isShowing = false;
        ShowSound();
    }

    private void ShowSound()
    {
        var (sound, wave) = (_doc?.Current, _doc?.Current?.Wave);
        (_add.IsEnabled, _replace.IsEnabled, _export.IsEnabled, _delete.IsEnabled, _play.IsEnabled) = (_doc is not null, sound is not null, sound is not null, sound is not null, wave is not null);
        (_group.IsEnabled, _number.IsEnabled) = (sound is not null, sound is not null);
        _group.Show(sound?.Group);
        _number.Show(sound?.Number);
        _label.Show(sound is not null && _code.Current is { } owner ? LabelsOf(owner).GetValueOrDefault(KeyOf(sound), "") : "");
        _label.IsEnabled = sound is not null;
        _wave.Show(wave);
        _info.Text = sound is null ? "" : wave is null ? Loc.Current["Snd_NotWave"]
            : Loc.Current.Format("Snd_Info", sound, wave.Rate, wave.Bits, Loc.Current[wave.Channels == 1 ? "Snd_Mono" : "Snd_Stereo"], wave.Seconds.ToString("0.00"), (sound.Data.Length / 1024.0).ToString("0.0"));
        ShowCut();
        _used.Items.Clear();
        var uses = sound is null ? [] : _uses.Where(u => Uses(u, sound)).ToList();
        _usedNote.Text = sound is null || _map is null ? "" : !IsFirst(sound) ? Loc.Current.Format("Snd_Second", sound) : uses.Count > 0 ? Loc.Current.Format("Snd_UsedCount", uses.Count) : Loc.Current[IsKnockOut(sound) ? "Snd_KnockOutNote" : "Snd_NotUsed"];
        foreach (var u in uses)
        {
            var item = Line($"{PlaceRow.Where(u.Place)}  {(u.Place.State is { } n ? _map?.State(n)?.Name : "")}".TrimEnd() + $"\n{u.Place.Text}", u.Place.Helper is null ? "Fore" : "Run", () => Open(u.Place));
            _used.Items.Add(item);
        }
    }

    /// <summary>波形で選んでいる所と、今できること。</summary>
    private void ShowCut()
    {
        var (wave, chosen) = (_doc?.Current?.Wave, _doc?.Selected.Length ?? 0);
        string At(int frame) => (frame / (double)wave!.Rate).ToString("0.000");
        _cutNote.Text = wave is null ? "" : _wave.Range is { } r ? Loc.Current.Format("Snd_Range", At(r.From), At(r.To), At(r.To - r.From)) : _wave.Mark is { } m ? Loc.Current.Format("Snd_Mark", At(m)) : Loc.Current["Snd_WaveNote"];
        (_erase.IsEnabled, _split.IsEnabled) = (wave is not null && _wave.Range is { } all && all != (0, wave.Length), wave is not null && _wave.Mark is > 0 and var mark && mark < wave.Length);
        (_convert.IsEnabled, _trim.IsEnabled, _join.IsEnabled, _tidy.IsEnabled, _sort.IsEnabled) = (wave is not null, wave is not null, chosen > 1, chosen > 1, _doc?.Items.Count > 1);
    }

    private void Open(CodePlace place)
    {
        _go("code");
        _code.GoToNamed(place.File, place.Line);
    }

    private void Choose(Sound sound)
    {
        if (_rows.Find(r => ReferenceEquals(r.Sound, sound)) is not { } row) return;
        _list.SelectedItem = row;
        _list.ScrollIntoView(row);
    }

    // ---- 鳴らす ----

    private void Play()
    {
        if (_doc?.Current?.Wave is not { Length: > 0 } wave) { Stop(); return; }
        var (from, to) = _wave.Range ?? (_wave.Mark is { } mark && mark < wave.Length ? mark : 0, wave.Length);
        if (!Play(wave.Part(from, to))) return;
        _played = (from / (double)wave.Rate, (to - from) / (double)wave.Rate);
        _clock.Restart();
        _timer.Start();
    }

    private bool Play(Wave wave)
    {
        Stop();
        try
        {
            _player = new SoundPlayer(new MemoryStream(wave.To16(_volume.Value, _pan.Value / 100).ToFile()));
            if (_loop.IsChecked == true) _player.PlayLooping(); else _player.Play();
            return true;
        }
        catch (Exception e) when (e is InvalidOperationException or IOException) { _player = null; VisualContext.Say("Snd_CannotPlay", e.Message); return false; }
    }

    private void Stop()
    {
        _timer.Stop();
        _wave.Position = null;
        _player?.Stop();
        _player?.Dispose();
        _player = null;
    }

    // ---- 変える ----

    private void Renumber(NumberBox box, int value)
    {
        if (_doc?.Current is not { } sound) return;
        var next = box == _group ? new Sound(value, sound.Number, sound.Data) : new Sound(sound.Group, value, sound.Data);
        if (next.Group == sound.Group && next.Number == sound.Number) return;
        var items = _doc.Items.ToList();
        items[_doc.CurrentIndex] = next;
        _doc.Apply(items, [_doc.CurrentIndex], _doc.CurrentIndex, box == _group ? "group" : "number");
    }

    private void Put(Wave wave)
    {
        if (_doc?.Current is not { } sound) return;
        var items = _doc.Items.ToList();
        items[_doc.CurrentIndex] = new(sound.Group, sound.Number, wave.ToFile());
        _doc.Apply(items, [_doc.CurrentIndex], _doc.CurrentIndex);
    }

    private void Erase() { if (_doc?.Current?.Wave is { } wave && _wave.Range is { } r && r != (0, wave.Length)) Put(wave.Without(r.From, r.To)); }

    /// <summary>選んだ音の、前と後ろの無音を除く。</summary>
    private void Trim()
    {
        if (_doc is not { Selected.Length: > 0 } doc) return;
        var items = doc.Items.ToList();
        foreach (var i in doc.Selected)
            if (items[i] is { Wave: { IsPlain: true } wave } s && wave.Trimmed() is var next && next.Length < wave.Length) items[i] = new(s.Group, s.Number, next.ToFile());
        if (items.SequenceEqual(doc.Items)) VisualContext.Say("Snd_NoSilence"); else doc.Apply(items, doc.Selected, doc.CurrentIndex);
    }

    /// <summary>印の後ろを、同じグループの空いている番号の、新しい音にする。</summary>
    private void Split()
    {
        if (_doc is not { Current: { Wave: { } wave } sound } doc || _wave.Mark is not { } mark || mark <= 0 || mark >= wave.Length) return;
        var (items, at) = (doc.Items.ToList(), doc.CurrentIndex);
        var number = Free([.. items.Select(s => (s.Group, s.Number))], sound.Group, sound.Number);
        items[at] = new(sound.Group, sound.Number, wave.Part(0, mark).ToFile());
        items.Insert(at + 1, new(sound.Group, number, wave.Part(mark, wave.Length).ToFile()));
        doc.Apply(items, [at, at + 1], at);
    }

    private static int Free(HashSet<(int, int)> used, int group, int from)
    {
        while (!used.Add((group, from))) from++;
        return from;
    }

    /// <summary>選んだ音を一覧の順につなぎ、最初の音の番号にする。</summary>
    private void Join()
    {
        if (_doc is not { Selected.Length: > 1 } doc) return;
        var chosen = doc.Selected.Select(i => doc.Items[i]).ToList();
        if (chosen.Exists(s => s.Wave is not { } w || chosen[0].Wave is not { } first || !w.IsLike(first))) { VisualContext.Say("Snd_JoinDifferent"); return; }
        var (at, gone) = (doc.Selected[0], doc.Selected.Skip(1).ToHashSet());
        var made = new Sound(chosen[0].Group, chosen[0].Number, chosen.Skip(1).Aggregate(chosen[0].Wave!, (a, s) => a.With(s.Wave!)).ToFile());
        doc.Apply([.. doc.Items.Select((s, i) => i == at ? made : s).Where((_, i) => !gone.Contains(i))], [at], at);
    }

    /// <summary>グループはそのままで、選んだ音の番号を、グループごとに先頭から順に付け直す。選んでいない音の番号は飛ばす。</summary>
    private void Tidy()
    {
        if (_doc is not { Selected.Length: > 1 } doc) return;
        var (items, chosen) = (doc.Items.ToList(), doc.Selected.ToHashSet());
        var used = items.Where((_, i) => !chosen.Contains(i)).Select(s => (s.Group, s.Number)).ToHashSet();
        var next = new Dictionary<int, int>();
        foreach (var i in doc.Selected)
        {
            var s = items[i];
            next[s.Group] = Free(used, s.Group, next.GetValueOrDefault(s.Group, s.Number));
            if (next[s.Group] != s.Number) items[i] = new(s.Group, next[s.Group], s.Data);
        }
        if (!items.SequenceEqual(doc.Items)) doc.Apply(items, doc.Selected, doc.CurrentIndex);
    }

    private void Sort()
    {
        if (_doc is not { Current: { } now } doc) return;
        var items = doc.Items.OrderBy(s => s.Group).ThenBy(s => s.Number).ToList();
        if (!items.SequenceEqual(doc.Items)) doc.Apply(items, [items.IndexOf(now)], items.IndexOf(now));
    }

    /// <summary>選んだ音の大きさを減らす、または音量や高さを変える。</summary>
    private void Convert()
    {
        if (_doc is not { Selected.Length: > 0 } doc) return;
        int[] rates = [int.MaxValue, 22050, 11025, 8000];
        var rate = Ui.Id(new ComboBox { VerticalAlignment = VerticalAlignment.Center, SelectedIndex = 1 }, "ConvertRate");
        foreach (var r in rates) rate.Items.Add(r == int.MaxValue ? Loc.Current["Snd_SameRate"] : $"{r} Hz");
        var (volume, note, percent) = (Ui.Id(new NumberBox { Minimum = 1, Maximum = 1000 }, "ConvertVolume"), Ui.Plain("ConvertSize"), 100);
        List<Sound> made = [];
        CheckBox? isByte = null, isMono = null;
        var freqmul = new SliderBox("Snd_Freqmul", 25, 400, 100, 100, 5);
        void Make()
        {
            if (isMono is null) return;
            made = [.. doc.Selected.Select(i => doc.Items[i]).Select(s => s.Wave is { IsPlain: true } w && w.Convert(rates[rate.SelectedIndex], isByte!.IsChecked == true, isMono.IsChecked == true, percent / 100.0, freqmul.Value / 100.0) is var next && !ReferenceEquals(next, w) ? new(s.Group, s.Number, next.ToFile()) : s)];
            note.Text = Loc.Current.Format("Snd_ConvertSize", made.Count, (doc.Selected.Sum(i => (long)doc.Items[i].Data.Length) / 1024.0).ToString("0.0"), (made.Sum(s => (long)s.Data.Length) / 1024.0).ToString("0.0"));
        }
        (isByte, isMono) = (Ui.Check("Snd_ToByte", true, _ => Make()), Ui.Check("Snd_ToMono", true, _ => Make()));
        rate.SelectionChanged += (_, _) => Make();
        void SetVolume(int v) { volume.Show(percent = Math.Clamp(v, 1, 1000)); Make(); }
        volume.Entered += SetVolume;
        volume.Stepped += by => SetVolume(percent + by * 10);
        SetVolume(100);
        // たくさん選んでいると作るのに時間がかかるので、つまみが落ち着いてから。
        freqmul.Moved += Later(Make);
        void Preview() { Make(); if (made[Math.Max(0, Array.IndexOf(doc.Selected, doc.CurrentIndex))].Wave is { Length: > 0 } wave) Play(wave); }
        var why = Ui.Plain();
        why.SetBinding(TextBlock.TextProperty, Loc.Bind("Snd_ConvertWhy"));
        Ui.Dialog("Snd_Convert", Ui.Stack(Ui.Wrap(Ui.Field("Snd_Rate", rate), isByte, isMono, Ui.Field("Snd_ChangeVolume", volume)), freqmul, Ui.Wrap(Ui.Button("Snd_Preview", Preview, "Snd_PreviewNote"), Ui.Button("Snd_Stop", Stop)), note, why), "Spr_Apply", () =>
        {
            Make();
            var items = doc.Items.ToList();
            foreach (var (i, s) in doc.Selected.Zip(made)) items[i] = s;
            if (!items.SequenceEqual(doc.Items)) doc.Apply(items, doc.Selected, doc.CurrentIndex);
            return true;
        }, 560, 320, Wave).ShowDialog();
        Stop();
    }

    private static string[] Dropped(DragEventArgs e) => e.Data.GetData(DataFormats.FileDrop) is string[] files ? [.. files.Where(f => Path.GetExtension(f).Equals(".wav", StringComparison.OrdinalIgnoreCase)).Order(StringComparer.OrdinalIgnoreCase)] : [];

    /// <summary>読めないものは理由を出して除く。本体が読めない形式は16bitに直す。</summary>
    private static List<(string Name, byte[] Data)> Read(IEnumerable<string> paths)
    {
        List<(string, byte[])> read = [];
        List<string> bad = [], converted = [];
        foreach (var path in paths)
        {
            var name = Path.GetFileName(path);
            try
            {
                if (Formats.Wave.Read(File.ReadAllBytes(path)) is not { Length: > 0 } wave || wave.Tag is not (1 or 3)) { bad.Add(name); continue; }
                if (!wave.IsReadable) { wave = wave.To16(); converted.Add(name); }
                read.Add((Path.GetFileNameWithoutExtension(path), wave.ToFile()));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { VisualContext.Say("Code_OpenFailed", path, e.Message); }
        }
        if (bad.Count > 0) VisualContext.Say("Snd_BadWave", string.Join(", ", bad));
        if (converted.Count > 0) VisualContext.Say("Snd_Converted", string.Join(", ", converted));
        return read;
    }

    private void Add()
    {
        if (_doc is null) return;
        var dialog = new OpenFileDialog { Filter = "WAV|*.wav", Multiselect = true };
        if (dialog.ShowDialog() == true) Add(dialog.FileNames);
    }

    private void Add(IReadOnlyList<string> paths)
    {
        if (_doc is null) return;
        var items = _doc.Items.ToList();
        var taken = items.Select(s => (s.Group, s.Number)).ToHashSet();
        var (group, number) = _doc.Current is { } c ? (c.Group, c.Number) : (0, -1);
        List<Sound> made = [];
        foreach (var (name, data) in Read(paths))
        {
            // 取り出した時の名前なら、その番号へ戻す。
            var at = NumberedName().Match(name) is { Success: true } m && int.TryParse(m.Groups[1].Value, out var g) && int.TryParse(m.Groups[2].Value, out var n) ? (g, n) : (group, number + 1);
            while (!taken.Add(at)) at.Item2++;
            (group, number) = at;
            var sound = new Sound(group, number, data);
            made.Add(sound);
            var before = items.FindIndex(s => (s.Group, s.Number).CompareTo((sound.Group, sound.Number)) > 0);
            items.Insert(before < 0 ? items.Count : before, sound);
        }
        if (made.Count > 0) _doc.Apply(items, [.. made.Select(s => items.IndexOf(s)).Order()], items.IndexOf(made[^1]));
    }

    private void Replace()
    {
        if (_doc is not { Current: not null } doc) return;
        var dialog = new OpenFileDialog { Filter = "WAV|*.wav", Multiselect = doc.Selected.Length > 1 };
        if (dialog.ShowDialog() == true) Replace([.. dialog.FileNames.Order(StringComparer.OrdinalIgnoreCase)]);
    }

    /// <summary>番号は残し、選んだ音を上から順に、ファイル名の順で替える。</summary>
    private void Replace(IReadOnlyList<string> paths)
    {
        // 読めないものがあると、後ろの音がずれるので、全部をやめる。
        if (_doc is not { Current: not null } doc || Read(paths) is var read && read.Count != paths.Count) return;
        var items = doc.Items.ToList();
        foreach (var (i, (_, data)) in doc.Selected.Zip(read)) items[i] = new(items[i].Group, items[i].Number, data);
        doc.Apply(items, doc.Selected, doc.CurrentIndex);
    }

    // ---- 切り貼り ----

    private void Copy() { if (_doc is { Selected.Length: > 0 } doc) _copied = [.. doc.Selected.Select(i => doc.Items[i])]; }
    private void Cut() { Copy(); Delete(); }

    /// <summary>選んだ音の下に入れる。番号がもう使われていれば、同じグループの空いている番号にする。</summary>
    private void Paste()
    {
        if (_doc is not { } doc || _copied.Count == 0) return;
        var items = doc.Items.ToList();
        var used = items.Select(s => (s.Group, s.Number)).ToHashSet();
        var at = doc.Selected.Length > 0 ? doc.Selected[^1] + 1 : items.Count;
        items.InsertRange(at, _copied.Select(s => new Sound(s.Group, Free(used, s.Group, s.Number), s.Data)).ToList());
        doc.Apply(items, [.. Enumerable.Range(at, _copied.Count)], at);
    }

    /// <summary>番号は残し、選んだ音を、コピーした音に替える。1つだけ選んでいれば、そこから下へ順に。</summary>
    private void PasteOver()
    {
        if (_doc is not { Selected.Length: > 0 } doc || _copied.Count == 0) return;
        var items = doc.Items.ToList();
        int[] targets = doc.Selected.Length > 1 ? doc.Selected : [.. Enumerable.Range(doc.Selected[0], _copied.Count).Where(i => i < items.Count)];
        for (var k = 0; k < targets.Length; k++) items[targets[k]] = new(items[targets[k]].Group, items[targets[k]].Number, _copied[k % _copied.Count].Data);
        doc.Apply(items, targets, targets[0]);
    }

    private void SelectAll() => _list.SelectAll();
    private void SelectGroup() { if (_doc?.Current is { } now) _list.Choose(_rows.Where(r => r.Sound.Group == now.Group)); }

    private void Delete()
    {
        if (_doc is not { Selected.Length: > 0 } doc) return;
        var gone = doc.Selected.ToHashSet();
        var items = doc.Items.Where((_, i) => !gone.Contains(i)).ToList();
        var next = Math.Min(gone.Min(), items.Count - 1);
        doc.Apply(items, next < 0 ? [] : [next], next);
    }

    /// <summary>1つなら名前を付けて、いくつもあればフォルダーを選んで、番号の名前で取り出す。</summary>
    private void Export()
    {
        if (_doc is not { Current: { } sound } doc) return;
        static string NameFor(Sound s) => $"{s.Group}_{s.Number}.wav";
        List<(Sound Sound, string Path)> files;
        if (doc.Selected.Length == 1)
        {
            var dialog = new SaveFileDialog { Filter = "WAV|*.wav", FileName = NameFor(sound) };
            if (dialog.ShowDialog() != true) return;
            files = [(sound, dialog.FileName)];
        }
        else
        {
            var dialog = new OpenFolderDialog();
            if (dialog.ShowDialog() != true) return;
            // 番号が重なる音は、鳴る方だけ。
            files = [.. doc.Selected.Select(i => doc.Items[i]).DistinctBy(s => (s.Group, s.Number)).Select(s => (s, Path.Combine(dialog.FolderName, NameFor(s))))];
            if (files.Count(f => File.Exists(f.Path)) is > 0 and var exist && !App.Ask(new Message("Snd_ConfirmOverwrite", exist))) return;
        }
        try { foreach (var (s, path) in files) SafeFile.Write(path, f => f.Write(s.Data.Span), null); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { VisualContext.Say("Code_SaveFailed", files[0].Path, e.Message); }
    }

    [GeneratedRegex(@"^(\d+)[_,\-](\d+)$")] private static partial Regex NumberedName();

    /// <summary>波形と、鳴らしている位置。押すと印、引くと範囲、車輪で拡大、右ボタンで引くと横へ動く。</summary>
    private sealed class WavePicture : FrameworkElement
    {
        private Wave? _wave;
        private (double Low, double High)[] _peaks = [];
        /// <summary>見せている始まりと長さ。</summary>
        private (int From, int Length) _view;
        private Point? _pressed;
        private int _fromPressed;
        private bool _isPanning;

        public WavePicture() { MinHeight = 60; ClipToBounds = true; Cursor = Cursors.IBeam; }

        public double? Position { get; set { if (field == value) return; field = value; InvalidateVisual(); } }
        public (int From, int To)? Range { get; private set; }
        public int? Mark { get; private set; }
        /// <summary>ダブルクリック。</summary>
        public event Action? Pressed;
        public event Action? Chosen;

        public void Show(Wave? wave)
        {
            if (ReferenceEquals(wave, _wave)) return;
            (_wave, _peaks, _view, Range, Mark, _pressed) = (wave, [], (0, wave?.Length ?? 0), null, null, null);
            InvalidateVisual();
        }

        private int FrameAt(double x) => _wave is null || ActualWidth < 1 ? 0 : (int)Math.Clamp(Math.Round(_view.From + x / ActualWidth * _view.Length), 0, _wave.Length);
        private double XOf(double frame) => _view.Length == 0 ? 0 : (frame - _view.From) / _view.Length * ActualWidth;

        private void See(int from, int length)
        {
            length = Math.Clamp(length, Math.Min(32, _wave!.Length), _wave.Length);
            (_view, _peaks) = ((Math.Clamp(from, 0, _wave.Length - length), length), []);
            InvalidateVisual();
        }

        protected override void OnMouseDown(MouseButtonEventArgs e)
        {
            if (_wave is not { Length: > 0 }) return;
            e.Handled = true;
            if (e.ChangedButton == MouseButton.Left && e.ClickCount == 2) { ReleaseMouseCapture(); Pressed?.Invoke(); return; }
            if (e.ChangedButton is not (MouseButton.Left or MouseButton.Right)) return;
            (_pressed, _isPanning) = (e.GetPosition(this), e.ChangedButton == MouseButton.Right);
            _fromPressed = _isPanning ? _view.From : FrameAt(_pressed.Value.X);
            CaptureMouse();
            if (!_isPanning) Choose(null, _fromPressed);
        }

        internal void Choose((int, int)? range, int? mark) { (Range, Mark) = (range, mark); InvalidateVisual(); Chosen?.Invoke(); }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            if (_pressed is not { } from || _wave is null) return;
            var x = e.GetPosition(this).X;
            if (_isPanning) { See(_fromPressed - (int)((x - from.X) / ActualWidth * _view.Length), _view.Length); return; }
            var to = FrameAt(x);
            if (Math.Abs(x - from.X) < 3 || to == _fromPressed) Choose(null, _fromPressed);
            else Choose((Math.Min(to, _fromPressed), Math.Max(to, _fromPressed)), null);
        }

        protected override void OnMouseUp(MouseButtonEventArgs e) => ReleaseMouseCapture();
        protected override void OnLostMouseCapture(MouseEventArgs e) => _pressed = null;

        protected override void OnMouseWheel(MouseWheelEventArgs e)
        {
            if (_wave is not { Length: > 0 }) return;
            e.Handled = true;
            Zoom(e.Delta > 0, e.GetPosition(this).X);
        }

        /// <summary>指している所が動かないように、2倍か半分にする。</summary>
        internal void Zoom(bool isIn, double x)
        {
            var length = Math.Max(1, isIn ? _view.Length / 2 : (int)Math.Min(int.MaxValue, _view.Length * 2L));
            See((int)(FrameAt(x) - x / Math.Max(1, ActualWidth) * length), length);
        }

        protected override void OnRender(DrawingContext d)
        {
            var (w, h) = (ActualWidth, ActualHeight);
            d.DrawRectangle(Brush("Back"), null, new Rect(0, 0, w, h));
            if (Range is { } r && XOf(r.To) > 0 && XOf(r.From) < w) d.DrawRectangle(Brush("Selected"), null, new Rect(new Point(Math.Max(0, XOf(r.From)), 0), new Point(Math.Min(w, XOf(r.To)), h)));
            d.DrawRectangle(Brush("Line"), null, new Rect(0, h / 2, w, 1));
            if (_wave is null) return;
            if (_peaks.Length != (int)w) _peaks = _wave.Peaks((int)w, _view.From, _view.Length);
            var shape = new StreamGeometry();
            using (var g = shape.Open())
                for (var x = 0; x < _peaks.Length; x++)
                {
                    g.BeginFigure(new Point(x + .5, h / 2 * (1 - _peaks[x].High) - .5), false, false);
                    g.LineTo(new Point(x + .5, h / 2 * (1 - _peaks[x].Low) + .5), true, false);
                }
            d.DrawGeometry(null, new Pen(Brush("Accent"), 1), shape);
            if (Mark is { } mark) d.DrawRectangle(Brush("Red"), null, new Rect(XOf(mark), 0, 1, h));
            if (Position is { } at) d.DrawRectangle(Brush("Run"), null, new Rect(XOf(at * _wave.Length), 0, 2, h));
            // 拡大している時は、全体のどこを見ているかを下に出す。
            if (_view.Length < _wave.Length) d.DrawRectangle(Brush("SubFore"), null, new Rect((double)_view.From / _wave.Length * w, h - 3, Math.Max(4, (double)_view.Length / _wave.Length * w), 3));
        }
    }
}
