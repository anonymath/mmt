using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Workbench.App.Sprites;
using Workbench.App.Views;
using Workbench.Debug;
using Workbench.Formats;

namespace Workbench.App;

/// <summary>キャラセレクト画面を整理する窓。保存を押すまで select.def は変えない。</summary>
public sealed class SelectWindow : Window
{
    private static readonly string[] MusicTypes = [".mp3", ".ogg", ".wav", ".mid", ".midi", ".flac", ".mod", ".xm", ".it", ".s3m"];

    private readonly MugenInstall _install;
    private readonly AppSettings _settings;
    private readonly SelectScreen _screen;
    private readonly TextFile _text;
    private SelectFile _file;
    private readonly SelectGrid _grid;
    private readonly CharacterTree _tree = new(hasChecks: false);
    private readonly ScrollViewer _scroll;
    private readonly TextBlock _zoom = AppFonts.Wide(new TextBlock { TextAlignment = TextAlignment.Center, VerticalAlignment = VerticalAlignment.Center }, 50);
    private readonly TextBlock _name = Ui.Plain("SelectName"), _status = Ui.Plain("SelectStatus");
    private readonly ComboBox _stage, _music;
    private readonly NumberBox _order = Ui.Id(new NumberBox { Minimum = 1, Maximum = 99, Width = 44 }, "SelectOrder");
    private readonly Button _save, _undo, _redo, _auto, _clear;
    private readonly Stack<IReadOnlyList<SelectCell>> _past = [], _next = [];
    private readonly CancellationTokenSource _closing = new();
    /// <summary>KeyOf の名前ごとの絵。値が null なら絵がなく、名前だけを出す。</summary>
    private readonly Dictionary<string, BitmapSource?> _pictures = [];
    private readonly HashSet<string> _missing = [];
    private IReadOnlyList<SelectCell> _cells;
    private string _saved;
    private List<string> _characters = [];
    private double _scale = 1;
    private bool _isShowing, _isLoading, _hasSaved;

    /// <returns>select.def を変えたか。</returns>
    public static bool Show(MugenInstall install, AppSettings settings, Window owner)
    {
        try
        {
            if (install.SelectScreen() is not { } screen || TextFile.Load(screen.Path, other: install.IsIkemen ? TextFile.Utf8Page : null) is not { } text || SelectFile.Parse(text.Text) is not { } file)
            {
                App.ShowProblem(new Message("Sel_NotFound"));
                return false;
            }
            var window = new SelectWindow(install, settings, screen, text, file) { Owner = owner };
            window.ShowDialog();
            return window._hasSaved;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { App.ShowProblem(new Message("Code_OpenFailed", "select.def", e.Message)); return false; }
    }

    private SelectWindow(MugenInstall install, AppSettings settings, SelectScreen screen, TextFile text, SelectFile file)
    {
        (_install, _settings, _screen, _text, _file, _cells, _saved) = (install, settings, screen, text, file, file.Cells, text.Text);
        Style = (Style)Application.Current.Resources["DarkWindow"];
        (Width, Height) = (Math.Min(1180, SystemParameters.WorkArea.Width), Math.Min(780, SystemParameters.WorkArea.Height));
        (MinWidth, MinHeight, WindowStartupLocation, ShowInTaskbar) = (760, 420, WindowStartupLocation.CenterOwner, false);
        SetBinding(TitleProperty, Loc.Bind("Sel_Title"));
        _grid = new SelectGrid(screen) { Picture = c => _pictures.GetValueOrDefault(SelectFile.KeyOf(c.Name)), IsMissing = c => c.Kind == SelectKind.Character && _missing.Contains(SelectFile.KeyOf(c.Name)) };
        (_save, _undo, _redo) = (Ui.Lead(Ui.Button("Tool_Save", () => Save())), Ui.Button("Tool_Undo", () => Step(_past, _next)), Ui.Button("Edit_Redo", () => Step(_next, _past)));
        _auto = Ui.Button("Sel_Auto", Register);
        _clear = Ui.Button("Sel_Clear", Clear, "Sel_ClearNote");
        var zoom = Ui.Fill(new StackPanel { Orientation = Orientation.Horizontal }, Ui.Mark("−", "Stage_Smaller", () => Zoom(-1)), _zoom, Ui.Mark("＋", "Stage_Larger", () => Zoom(1)));
        DockPanel.SetDock(zoom, Dock.Right);
        var bar = Ui.Fill(new DockPanel { Margin = new Thickness(10, 10, 4, 4) }, zoom, Ui.Wrap(_save, _undo, _redo, _auto));

        ComboBox Choice(string id, Func<SelectCell, string, SelectCell> set)
        {
            var box = Ui.Id(new ComboBox { Width = 210, VerticalAlignment = VerticalAlignment.Center, MaxDropDownHeight = 360 }, id);
            box.SelectionChanged += (_, _) => { if (!_isShowing && box.SelectedItem is ComboBoxItem { Tag: string value }) Edit(c => set(c, value)); };
            return box;
        }
        _stage = Choice("SelectStage", (c, v) => c.With(stage: v));
        _music = Choice("SelectMusic", (c, v) => c.With(music: v));
        _order.Entered += v => Edit(c => c.With(order: v));
        _order.Stepped += d => { if (int.TryParse(_order.Text, out var now)) Edit(c => c.With(order: Math.Clamp(now + d, 1, 99))); };
        _order.SetBinding(ToolTipProperty, Loc.Bind("Sel_OrderNote"));
        _name.TextWrapping = TextWrapping.NoWrap;
        _name.TextTrimming = TextTrimming.CharacterEllipsis;
        var fields = new Border { BorderThickness = new Thickness(0, 1, 0, 0), Padding = new Thickness(10, 8, 10, 2), Child = Ui.Stack(_name, Ui.Wrap(Ui.Field("Sel_Stage", _stage), Ui.Field("Sel_Music", _music), Ui.Field("Sel_Order", _order), _clear)) };
        fields.SetResourceReference(Border.BorderBrushProperty, "Line");
        _status.Margin = new Thickness(10, 4, 10, 8);
        _tree.Width = 260;
        _tree.Margin = new Thickness(10, 0, 8, 0);
        _scroll = new ScrollViewer { Content = _grid, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false };
        foreach (var (part, side) in new (UIElement, Dock)[] { (bar, Dock.Top), (_status, Dock.Bottom), (_tree, Dock.Left), (fields, Dock.Bottom) }) DockPanel.SetDock(part, side);
        Content = Ui.Fill(new DockPanel(), bar, _status, _tree, fields, _scroll);

        _tree.Chosen += Put;
        _grid.Dropped += (path, at) => { Use(_file.Put(_cells, at, path)); _grid.Choose([at]); };
        _grid.Swapped += (from, to) => { Use(_file.Swap(_cells, from, to)); _grid.Choose([to]); };
        _grid.Cleared += Clear;
        _grid.SelectionChanged += ShowChosen;
        _scroll.SizeChanged += (_, _) => Fit();
        _scroll.PreviewMouseWheel += (_, e) => { if (Keyboard.Modifiers == ModifierKeys.Control) { Zoom(e.Delta > 0 ? 1 : -1); e.Handled = true; } };
        PreviewKeyDown += OnKey;
        Closing += (_, e) =>
        {
            if (!IsChanged) return;
            var answer = MessageBox.Show(this, Loc.Current.Format("Code_ConfirmClose", "select.def"), Loc.Current["AppName"], MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
            e.Cancel = answer == MessageBoxResult.Cancel || answer == MessageBoxResult.Yes && !Save();
        };
        Closed += (_, _) => _closing.Cancel();
        Loaded += (_, _) => { _grid.Focus(); Search(); };
        FillChoices([]);
        ShowAll();
    }

    private bool IsChanged => _file.Write(_cells) != _saved;

    private void OnKey(object sender, KeyEventArgs e)
    {
        if (Keyboard.Modifiers != ModifierKeys.Control) return;
        // 入力欄の中では、その欄の字を戻す。
        if (e.Key == Key.S) Save();
        else if (e.OriginalSource is TextBox) return;
        else if (e.Key == Key.Z) Step(_past, _next);
        else if (e.Key == Key.Y) Step(_next, _past);
        else return;
        e.Handled = true;
    }

    // ---- 読む ----

    private async void Search()
    {
        _auto.IsEnabled = false;
        _isLoading = true;
        ShowStatus();
        try
        {
            var (characters, stages) = await Task.Run(() => (_install.Characters(), _install.Stages()));
            _characters = [.. characters.Where(SelectFile.IsUsable)];
            _tree.Load(_characters);
            _auto.IsEnabled = true;
            FillChoices(stages);
            ShowChosen();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { App.ShowProblem(new Message("Setup_ReadFailed", e.Message)); }
        _isLoading = false;
        ShowStatus();
        LoadPictures();
    }

    private void FillChoices(List<string> stages)
    {
        void Fill(ComboBox box, string none, IEnumerable<(string Text, string Value)> items)
        {
            box.Items.Clear();
            box.Items.Add(new ComboBoxItem { Content = Loc.Current[none], Tag = "" });
            foreach (var (text, value) in items) box.Items.Add(new ComboBoxItem { Content = text, Tag = value });
        }
        _isShowing = true;
        Fill(_stage, "Sel_None", stages.Where(SelectFile.IsUsable).Select(s => (s, $"stages/{s}.def")).Prepend((Loc.Current["Sel_Random"], "random")));
        List<string> music = [];
        var folder = Path.Combine(_install.Folder, "sound");
        if (Directory.Exists(folder))
            music = [.. Directory.EnumerateFiles(folder, "*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true }).Where(f => MusicTypes.Contains(Path.GetExtension(f).ToLowerInvariant()))
                .Select(f => Path.GetRelativePath(folder, f).Replace('\\', '/')).Where(SelectFile.IsUsable).Order(StringComparer.CurrentCultureIgnoreCase)];
        Fill(_music, "Sel_None", music.Select(m => (m, "sound/" + m)));
        _isShowing = false;
    }

    private bool _isReading;

    /// <summary>まだ読んでいない小さい絵を、後ろで前のマスから順に読む。</summary>
    private async void LoadPictures()
    {
        if (_isReading) return;
        _isReading = true;
        while (!_closing.IsCancellationRequested && _cells.Select(c => c.Name).Where(n => n.Length > 0).DistinctBy(SelectFile.KeyOf).Where(n => !_pictures.ContainsKey(SelectFile.KeyOf(n))).Take(24).ToList() is { Count: > 0 } wanted)
        {
            var found = await Task.Run(() => wanted.AsParallel().WithDegreeOfParallelism(3).Select(Read).ToList());
            foreach (var (key, picture, isThere) in found)
            {
                _pictures[key] = picture;
                if (!isThere) _missing.Add(key);
            }
            _grid.InvalidateVisual();
            ShowStatus();
        }
        _isReading = false;
    }

    private (string Key, BitmapSource? Picture, bool IsThere) Read(string name)
    {
        var key = SelectFile.KeyOf(name);
        if (key.Contains(".zip")) return (key, null, true); // shortcut: zipの中は見ない, zipのキャラに対応する時に読む
        var path = name.Replace('\\', '/').EndsWith(".def", StringComparison.OrdinalIgnoreCase) ? name : key;
        // ネットワークの場所は、調べるだけでも相手につながる。
        if (CharacterFiles.PathIn("", path).Length == 0 || Path.IsPathRooted(path) || !File.Exists(Path.Combine(_install.Folder, "chars", path))) return (key, null, false);
        return (key, PlayerView.Load(_install, path, 1, isSmall: true), true);
    }

    // ---- 変える ----

    private void Use(IReadOnlyList<SelectCell> cells)
    {
        if (cells.SequenceEqual(_cells)) return;
        _past.Push(_cells);
        _next.Clear();
        _cells = cells;
        ShowAll();
    }

    private void Step(Stack<IReadOnlyList<SelectCell>> from, Stack<IReadOnlyList<SelectCell>> to)
    {
        if (!from.TryPop(out var cells)) return;
        to.Push(_cells);
        _cells = cells;
        ShowAll();
    }

    private void Edit(Func<SelectCell, SelectCell> change) { if (_grid.Selected.Count > 0) Use(_file.Change(_cells, _grid.Selected, change)); }
    private void Clear() => Edit(_ => SelectCell.Blank);

    /// <summary>選んでいる空きマスか、最初の空きマスに入れる。</summary>
    private void Put(string path)
    {
        bool IsFree(int i) => i >= _cells.Count || _cells[i].Kind == SelectKind.Blank;
        var at = _grid.Selected.Count == 1 && IsFree(_grid.Selected.First()) ? _grid.Selected.First() : Enumerable.Range(0, _grid.Room).FirstOrDefault(IsFree, -1);
        if (_file.Registered(_cells).Contains(SelectFile.KeyOf(path))) { Reveal(path); return; }
        if (at < 0) { App.ShowProblem(new Message("Sel_Full")); return; }
        Use(_file.Put(_cells, at, path));
        Reveal(path);
    }

    private void Reveal(string path)
    {
        var at = _cells.ToList().FindIndex(c => c.Names.Select(SelectFile.KeyOf).Contains(SelectFile.KeyOf(path)));
        if (at < 0) return;
        _grid.Choose([at]);
        _grid.BringIntoView(_grid.AreaOf(at));
    }

    /// <summary>フォルダーを選んで、まとめて入れる。</summary>
    private void Register()
    {
        var tree = new CharacterTree(hasChecks: true);
        tree.Mark(_file.Registered(_cells));
        tree.Load(_characters);
        var note = Ui.Plain("AutoNote");
        note.Margin = new Thickness(0, 8, 0, 0);
        void ShowNote()
        {
            var chosen = tree.CheckedPaths.ToList();
            var (_, added, left) = _file.Fill(_cells, chosen, _grid.Room);
            note.Text = chosen.Count == 0 ? Loc.Current["Sel_AutoNone"] : Loc.Current.Format("Sel_AutoNote", added, chosen.Count - added - left) + (left > 0 ? "\n" + Loc.Current.Format("Sel_AutoLeft", left) : "");
        }
        tree.Checked += ShowNote;
        ShowNote();
        var ask = Ui.Text("Sel_AutoAsk");
        ask.Margin = new Thickness(0, 0, 0, 8);
        DockPanel.SetDock(ask, Dock.Top);
        DockPanel.SetDock(note, Dock.Bottom);
        Ui.Dialog("Sel_AutoTitle", Ui.Fill(new DockPanel(), ask, note, tree), "Sel_AutoDo", () =>
        {
            var chosen = tree.CheckedPaths.ToList();
            if (chosen.Count == 0) return false;
            Use(_file.Fill(_cells, chosen, _grid.Room).Cells);
            return true;
        }, 520, 600, _grid, "Settings_Cancel").ShowDialog();
    }

    private bool Save()
    {
        // 打っている途中のオーダーも入れる。
        _grid.Focus();
        if (!IsChanged) return true;
        try
        {
            if (_text.IsChangedOutside() && !App.Ask(new Message("Code_ConfirmOverwrite", "select.def"))) return false;
            _text.Save(_file.Write(_cells), new FileBackup(_settings.BackupPlace, _screen.Path), _text.CodePage);
        }
        catch (CannotEncodeException e) { App.ShowProblem(new Message("Sel_CannotEncode", e.Character, e.EncodingName)); return false; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { App.ShowProblem(new Message("Code_SaveFailed", _screen.Path, e.Message)); return false; }
        (_saved, _hasSaved) = (_text.Text, true);
        ShowAll();
        return true;
    }

    // ---- 見せる ----

    private void ShowAll()
    {
        _grid.Show(_cells);
        _tree.Mark(_file.Registered(_cells));
        (_undo.IsEnabled, _redo.IsEnabled, _save.IsEnabled) = (_past.Count > 0, _next.Count > 0, IsChanged);
        ShowChosen();
        ShowStatus();
        if (!_isLoading && IsLoaded) LoadPictures();
    }

    private void ShowChosen()
    {
        var chosen = _grid.Selected.Order().Select(i => i < _cells.Count ? _cells[i] : SelectCell.Blank).ToList();
        var used = chosen.Where(c => c.Kind != SelectKind.Blank).ToList();
        _name.Text = chosen.Count > 1 ? Loc.Current.Format("Sel_Many", chosen.Count) : used.Count == 0 ? Loc.Current["Sel_Blank"] : used[0].Kind == SelectKind.Random ? Loc.Current["Sel_Random"] : string.Join(", ", used[0].Names);
        var characters = used.Where(c => c.Kind == SelectKind.Character).ToList();
        _isShowing = true;
        void Show(ComboBox box, Func<SelectCell, string> get)
        {
            box.IsEnabled = characters.Count > 0;
            var values = characters.Select(get).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            var items = box.Items.Cast<ComboBoxItem>();
            // 一覧にないもの (chars の中のステージや、音量の付いた音楽) も、書いてあるとおりに見せる。
            if (values.Count == 1 && !items.Any(i => values[0].Equals((string)i.Tag, StringComparison.OrdinalIgnoreCase))) box.Items.Add(new ComboBoxItem { Content = values[0], Tag = values[0] });
            box.SelectedItem = values.Count == 1 ? items.First(i => values[0].Equals((string)i.Tag, StringComparison.OrdinalIgnoreCase)) : null;
        }
        Show(_stage, c => c.Stage);
        Show(_music, c => c.Music);
        _order.IsEnabled = characters.Count > 0;
        _order.Show(characters.Select(c => c.Order).Distinct().ToList() is [var one] ? one : null);
        _clear.IsEnabled = used.Count > 0;
        _isShowing = false;
    }

    private void ShowStatus()
    {
        if (_isLoading) { _status.Text = Loc.Current["Setup_Loading"]; return; }
        var used = _cells.Count(c => c.Kind is SelectKind.Character or SelectKind.Group);
        var free = _grid.Room - _cells.Take(_grid.Room).Count(c => c.Kind != SelectKind.Blank);
        var missing = _cells.Count(_grid.IsMissing);
        _status.Text = Loc.Current.Format("Sel_Status", _grid.Room, used, free) + (missing > 0 ? "  " + Loc.Current.Format("Sel_Missing", missing) : "") + (_cells.Count > _grid.Room ? "  " + Loc.Current.Format("Sel_Over", _cells.Count - _grid.Room) : "");
        _status.ToolTip = _screen.Path;
    }

    /// <summary>100%で、横の全部のマスが見える。</summary>
    private void Fit()
    {
        _zoom.Text = $"{_scale * 100:0}%";
        _grid.Resize(Math.Max(6, Math.Floor((_scroll.ActualWidth - SystemParameters.VerticalScrollBarWidth - 2) / _screen.Columns * _scale)));
    }

    private void Zoom(int way) { _scale = Math.Clamp(_scale * (way > 0 ? 1.25 : .8), .5, 8); if (Math.Abs(_scale - 1) < .01) _scale = 1; Fit(); }
}
