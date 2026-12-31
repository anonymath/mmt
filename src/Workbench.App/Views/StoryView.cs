using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using ICSharpCode.AvalonEdit;
using ICSharpCode.AvalonEdit.Document;
using Microsoft.Win32;
using Workbench.App.Sprites;
using Workbench.Formats;

namespace Workbench.App.Views;

/// <summary>「演出」の画面。オープニングとエンディングの場面を編集する。どの欄も同じファイルを見ていて、どこで変えても、ほかの欄に出る。</summary>
public sealed class StoryView
{
    private static readonly string[] Keys = ["intro.storyboard", "ending.storyboard"];

    private sealed record LayerRow(int Index, FrameworkElement Body, Image Picture, NumberBox Anim, NumberBox X, NumberBox Y, NumberBox Start);
    private sealed record PickRow(string Name, Func<BitmapSource?> Make, int? Anim, Sprite? Sprite)
    {
        public BitmapSource? Picture => Make();
        public override string ToString() => Name;
    }

    private readonly CodeWorkspace _code;
    private readonly DispatcherTimer _timer;
    private readonly TextEditor _editor = DefView.NewEditor("StoryText");
    private readonly StoryStage _stage = Ui.Id(new StoryStage(), "StoryStage");
    private readonly ComboBox _which;
    private readonly Button _play, _add, _copy, _delete, _make, _chooseSprites, _addLayer, _openAnim;
    private readonly TextBlock _time = Ui.Plain("StoryTime"), _note = Ui.Plain("StoryNote"), _spritesNote = Ui.Plain("StorySprites"), _title = Ui.Plain("StoryScene"), _sceneNote = Ui.Plain("StorySceneNote"), _checkCount = Ui.Plain("StoryCheckCount");
    private readonly Slider _slider = Ui.Id(new Slider { IsMoveToPointEnabled = true, SmallChange = 1, LargeChange = 10, Margin = new Thickness(0, 0, 0, 6) }, "StorySlider");
    private readonly Grid _scenes = new() { Margin = new Thickness(0, 0, 0, 4) };
    private readonly NumberBox _length = Box("StoryLength", 1), _fadeIn = Box("StoryFadeIn", 0), _fadeOut = Box("StoryFadeOut", 0), _x = Box("StoryX"), _y = Box("StoryY");
    private readonly ComboBox _inColor, _outColor;
    private readonly TextBox _back = Ui.Id(new TextBox { Width = 92 }, "StoryBack"), _music = Ui.Id(new TextBox { Width = 180 }, "StoryMusic");
    private readonly Border _swatch = new() { Width = 22, Height = 18, Margin = new Thickness(6, 0, 0, 0), BorderThickness = new Thickness(1), BorderBrush = Brush("Line") };
    private readonly StackPanel _layers = new(), _sceneBody;
    private readonly List<LayerRow> _rows = [];
    private readonly ListBox _checks = Ui.Id(new ListBox { BorderThickness = default, Background = Brushes.Transparent, HorizontalContentAlignment = HorizontalAlignment.Stretch }, "StoryChecks");
    private readonly Stopwatch _clock = new();
    private CodeFile? _file;
    private StoryFile _now = new([]);
    private IReadOnlyList<Sprite> _sprites = [];
    private StoryPicture _picture = new([]);
    private (string? Path, (DateTime, long) Stamp) _spritesFrom;
    private Message? _spriteProblem;
    private int _scene, _tick, _playedFrom;
    private int? _layer;
    private (int X, int Y)? _dragFrom;
    private bool _isShowing, _isEditing, _isPlaying;
    private object? _writing;

    public StoryView(CodeWorkspace code)
    {
        _code = code;
        _timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(250) };
        _timer.Tick += (_, _) => { _timer.Stop(); Read(); };

        // 見る欄
        _which = Ui.Combo("StoryWhich", Keys.Select(k => "Def_" + k), 0, _ => Connect());
        _play = Ui.Lead(Ui.Button("Air_Play", Toggle));
        (_add, _copy, _delete) = (Ui.Lead(Ui.Button("Story_Add", () => AddScene(null))), Ui.Button("Story_Copy", () => AddScene(Current)), Ui.Button("Story_Delete", DeleteScene));
        (_make, _chooseSprites) = (Ui.Lead(Ui.Button("Story_Make", Make)), Ui.Button("Def_Choose", ChooseSprites, "Story_ChooseNote"));
        _make.HorizontalAlignment = HorizontalAlignment.Left;
        _spritesNote.Margin = new Thickness(0, 0, 6, 6);
        _time.Margin = new Thickness(0, 0, 12, 6);
        Preview = new DockPanel { Margin = new Thickness(8, 6, 8, 2) };
        foreach (var (item, side) in new (FrameworkElement, Dock)[] { (Ui.Wrap(_which, _play, _time, _add, _copy, _delete), Dock.Top), (Ui.Wrap(_spritesNote, _chooseSprites), Dock.Top), (_note, Dock.Top), (_make, Dock.Top), (_scenes, Dock.Bottom), (_slider, Dock.Bottom) })
        {
            DockPanel.SetDock(item, side);
            Preview.Children.Add(item);
        }
        Preview.Children.Add(_stage);
        _slider.ValueChanged += (_, _) => { if (_isShowing) return; Stop(); _tick = (int)_slider.Value; Draw(); };
        _slider.SetBinding(System.Windows.Automation.AutomationProperties.NameProperty, Loc.Bind("Story_Time"));
        _stage.Picked += Pick;
        _stage.Moved += (dx, dy) => { if (Layer is not { } l) return; _dragFrom ??= (l.X, l.Y); Keep(_stage, () => MoveLayer(_dragFrom.Value.X + dx, _dragFrom.Value.Y + dy)); };
        _stage.Released += () => { _dragFrom = null; EndTyping(); };
        _stage.Nudged += (dx, dy) => { if (Layer is { } l) MoveLayer(l.X + dx, l.Y + dy); };

        // 場面の欄
        Number(_length, () => Current?.Length ?? 0, n => Set("end.time", n));
        Number(_fadeIn, () => Current?.FadeIn.Time ?? 0, n => Set("fadein.time", n));
        Number(_fadeOut, () => Current?.FadeOut.Time ?? 0, n => Set("fadeout.time", n));
        Number(_x, () => Current?.Position.X ?? 0, n => Set("layerall.pos", $"{n},{Current?.Position.Y}"));
        Number(_y, () => Current?.Position.Y ?? 0, n => Set("layerall.pos", $"{Current?.Position.X},{n}"));
        (_inColor, _outColor) = (FadeColor("StoryInColor", "fadein.col"), FadeColor("StoryOutColor", "fadeout.col"));
        _back.TextChanged += (_, _) =>
        {
            // 数字でない値を書くとMUGENが落ちるので、形が整った時だけ書く。
            if (!_isShowing && _back.Text.Split(',') is { Length: 3 } parts && Array.TrueForAll(parts, p => byte.TryParse(p.Trim(), out var _))) Keep(_back, () => Set("clearcolor", string.Join(",", parts.Select(p => p.Trim()))));
        };
        _music.TextChanged += (_, _) => { if (!_isShowing) Keep(_music, () => Set("bgm", new string([.. _music.Text.Where(c => c != ';' && !char.IsControl(c))]).Trim())); };
        foreach (var box in new[] { _back, _music }) box.LostKeyboardFocus += (_, _) => EndTyping();
        (_addLayer, _openAnim) = (Ui.Button("Story_AddLayer", () => PickPicture(null)), Ui.Button("Story_OpenAnim", () => { if (Layer?.Anim is { } n && _now.Action(n) is { } a) ShowLine(a.Line); }, "Story_OpenAnimNote"));
        _sceneBody = Ui.Stack(_title, _sceneNote, Ui.Field("Story_Length", _length), Ui.Wrap(Ui.Field("Story_FadeIn", _fadeIn), _inColor), Ui.Wrap(Ui.Field("Story_FadeOut", _fadeOut), _outColor),
            Ui.Field("Story_Back", _back, _swatch), Noted(Ui.Field("Story_Position", _x, _y), "Story_PositionNote"), Ui.Field("Story_Music", _music), Ui.Section("Story_Layers"), LayerHead(), _layers, Ui.Wrap(_addLayer, _openAnim));
        _y.Margin = new Thickness(4, 0, 0, 0);
        _sceneBody.Margin = new Thickness(10, 8, 8, 8);
        Scene = Ui.Scroll(_sceneBody);

        // 点検
        var checks = new DockPanel { Margin = new Thickness(8, 6, 2, 2) };
        DockPanel.SetDock(_checkCount, Dock.Top);
        ScrollViewer.SetHorizontalScrollBarVisibility(_checks, ScrollBarVisibility.Disabled);
        Checks = Ui.Fill(checks, _checkCount, _checks);
        _checks.SelectionChanged += (_, _) => { if (_checks.SelectedItem is ListBoxItem { Tag: int line }) ShowLine(line); };

        code.Changed += Connect;
        code.MapChanged += Connect;
        Loc.Current.PropertyChanged += (_, _) => Show();
        Preview.IsVisibleChanged += (_, _) => { if (Preview.IsVisible) { Connect(); LoadSprites(); } else Stop(); };
        Show();
    }

    public DockPanel Preview { get; }
    public FrameworkElement Scene { get; }
    public FrameworkElement Checks { get; }
    public FrameworkElement Text => _editor;
    public CodeFile? File => _file;

    private TextDocument Document => _file!.Document;
    private StoryScene? Current => _scene < _now.Scenes.Count ? _now.Scenes[_scene] : null;
    private StoryLayer? Layer => Current?.Layers.FirstOrDefault(l => l.Index == _layer);
    private string Key => Keys[Math.Max(0, _which.SelectedIndex)];
    private bool CanEdit => _file is { IsReadOnly: false };
    private static Brush Brush(string key) => (Brush)Application.Current.Resources[key];
    private static NumberBox Box(string id, int minimum = short.MinValue) => Ui.Id(new NumberBox { Minimum = minimum, Width = 52 }, id);
    private static T Noted<T>(T item, string note) where T : FrameworkElement { item.SetBinding(FrameworkElement.ToolTipProperty, Loc.Bind(note)); return item; }

    private void Number(NumberBox box, Func<int> now, Action<int> set)
    {
        box.Entered += n => { if (!_isShowing) set(n); };
        box.Stepped += by => set(Math.Clamp(now() + by, box.Minimum, box.Maximum));
    }

    private ComboBox FadeColor(string id, string key) => Ui.Combo(id, ["Story_Black", "Story_White"], 0, at => { if (!_isShowing) Set(key, at == 1 ? "255,255,255" : "0,0,0"); });

    // ---- つなぐ、読む ----

    public void Open(string key) => _which.SelectedIndex = Array.IndexOf(Keys, key);

    /// <summary>今のキャラの、選んでいる方のファイルにつなぐ。この画面を見るまでは読まない。</summary>
    private void Connect()
    {
        if (!Preview.IsVisible) return;
        var file = _code.Current is { } c && CodeWorkspace.NowFiles(c).Named(Key) is { } name ? _code.FileOf(c, name) : null;
        if (file == _file && file is not null) return;
        Stop();
        if (_file is not null) _file.Document.Changed -= OnText;
        _timer.Stop();
        (_file, _scene, _layer) = (file, 0, null);
        _editor.Document = file?.Document ?? new TextDocument();
        _editor.IsReadOnly = !CanEdit;
        if (file is not null) file.Document.Changed += OnText;
        Read();
        Rest();
    }

    private void OnText(object? sender, EventArgs e) { if (_isEditing) return; _timer.Stop(); _timer.Start(); }

    private void Read()
    {
        _now = new(_file is null ? [] : CharacterFiles.Split(Document.Text));
        _scene = Math.Clamp(_scene, 0, Math.Max(0, _now.Scenes.Count - 1));
        if (Layer is null) _layer = null;
        LoadSprites();
        Show();
    }

    /// <summary>絵のファイルが替わった時と、ほかのソフトで書き換えられた時だけ読む。</summary>
    private async void LoadSprites()
    {
        var name = _now.Sprites;
        var path = name is null || _file is null ? null : new[] { Path.GetDirectoryName(_file.Path)!, _code.Current?.DataFolder ?? "" }.Select(f => CharacterFiles.PathIn(f, name)).FirstOrDefault(System.IO.File.Exists);
        (string? Path, (DateTime, long) Stamp) from = (path ?? name, path is null ? default : SafeFile.Stamp(path));
        if (from == _spritesFrom) return;
        _spritesFrom = from;
        IReadOnlyList<Sprite> sprites = [];
        Message? problem = name is null || path is not null ? null : new("Visual_Missing", name);
        if (path is not null)
        {
            try { sprites = await Task.Run(() => SpriteFile.Read(System.IO.File.ReadAllBytes(path)).Sprites); }
            catch (SpriteFileException e) { problem = new(e.Problem == SpriteFileProblem.NewVersion ? "Visual_NewVersion" : "Visual_NotSprites", Path.GetFileName(path)); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or OutOfMemoryException) { problem = new("Code_OpenFailed", path, e.Message); }
            // 読んでいる間に、別のファイルへ替わった。
            if (_spritesFrom != from) return;
        }
        (_sprites, _picture, _spriteProblem) = (sprites, new(sprites), problem);
        Show();
    }

    /// <summary>1回の「元に戻す」で戻る、1つの変更。</summary>
    private void Edit(Action change)
    {
        if (!CanEdit) return;
        // 本文で打ったばかりの分を先に読む。行がずれていると、別の行を書き換えてしまう。
        if (_timer.IsEnabled) { _timer.Stop(); Read(); }
        _isEditing = true;
        if (_isKeeping) Document.UndoStack.StartContinuedUndoGroup(); else Document.UndoStack.StartUndoGroup();
        try { using (Document.RunUpdate()) change(); }
        finally { Document.UndoStack.EndUndoGroup(); _isEditing = false; }
        Read();
    }

    private void Set(string key, object value) => Edit(() => { if (Current is { } s && s.Block.Value(key) != value.ToString()) StoryEdits.Set(Document, s.Block, key, value.ToString()); });

    private bool _isKeeping;

    /// <summary>1つの欄に続けて打った分と、絵を引っぱっている間の分は、まとめて戻せる。</summary>
    private void Keep(object from, Action write)
    {
        _isKeeping = _writing == from;
        _writing = from;
        write();
        _isKeeping = false;
    }

    private void EndTyping() { _writing = null; Show(); }

    // ---- 見せる ----

    private void Show()
    {
        _isShowing = true;
        var scene = Current;
        var none = _code.Current is null ? Loc.Current["Visual_None"] : _file is null ? NoFile() : _now.Scenes.Count == 0 ? Loc.Current["Story_NoScenes"] : _spriteProblem?.ToString() ?? "";
        (_note.Text, _note.Visibility) = (none, none.Length > 0 ? Visibility.Visible : Visibility.Collapsed);
        _make.Visibility = _file is null && _code.Current is not null ? Visibility.Visible : Visibility.Collapsed;
        _spritesNote.Text = _file is null ? "" : Loc.Current.Format("Story_Sprites", _now.Sprites ?? "―", _sprites.Count);
        (_chooseSprites.Visibility, _chooseSprites.IsEnabled) = (_file is null ? Visibility.Collapsed : Visibility.Visible, CanEdit);
        (_play.IsEnabled, _slider.Visibility) = (scene is not null, scene is null ? Visibility.Collapsed : Visibility.Visible);
        (_add.IsEnabled, _copy.IsEnabled, _delete.IsEnabled) = (CanEdit, CanEdit && scene is not null, CanEdit && scene is not null);

        // 長さに合わせた幅で並べる。
        _scenes.Children.Clear();
        _scenes.ColumnDefinitions.Clear();
        for (var i = 0; i < _now.Scenes.Count; i++)
        {
            var (at, s) = (i, _now.Scenes[i]);
            _scenes.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(1, s.Length ?? 1), GridUnitType.Star), MinWidth = 26 });
            var button = Ui.Id(new Button { Content = new TextBlock { Text = $"{s.Title} {s.Name}", TextTrimming = TextTrimming.CharacterEllipsis }, ToolTip = $"[{s.Title}] {s.Name}  {s.Length}F", Padding = new Thickness(4, 2, 4, 2), Margin = new Thickness(0, 0, 2, 0) }, "Scene_" + i);
            System.Windows.Automation.AutomationProperties.SetName(button, s.Title);
            if (i == _scene) button.Background = Brush("Selected");
            // 始まる場面より前は流れない。
            if (i < _now.Start) button.Opacity = .5;
            button.Click += (_, _) => Choose(at);
            Grid.SetColumn(button, i);
            _scenes.Children.Add(button);
        }

        (_sceneBody.IsEnabled, _sceneBody.Visibility) = (CanEdit, scene is null ? Visibility.Hidden : Visibility.Visible);
        if (scene is not null)
        {
            _title.Text = $"{Loc.Current.Format("Story_Scene", scene.Title)}  {scene.Name}";
            var back = scene.Block.Value("bg.name");
            (_sceneNote.Text, _sceneNote.Visibility) = (back is null ? "" : Loc.Current.Format("Story_HasBack", back), back is null ? Visibility.Collapsed : Visibility.Visible);
            _length.Show(scene.Length);
            _fadeIn.Show(scene.FadeIn.Time);
            _fadeOut.Show(scene.FadeOut.Time);
            (_inColor.SelectedIndex, _outColor.SelectedIndex) = (scene.FadeIn.IsWhite ? 1 : 0, scene.FadeOut.IsWhite ? 1 : 0);
            _x.Show(scene.Position.X);
            _y.Show(scene.Position.Y);
            if (_writing != _back) _back.Text = $"{scene.Back.R},{scene.Back.G},{scene.Back.B}";
            _swatch.Background = new SolidColorBrush(Color.FromRgb(scene.Back.R, scene.Back.G, scene.Back.B));
            if (_writing != _music) _music.Text = scene.Block.Value("bgm") ?? "";
            _addLayer.IsEnabled = scene.Layers.Count < StoryScene.MaxLayers && _sprites.Count > 0;
        }
        ShowLayers();
        ShowChecks();
        _isShowing = false;
        Draw();
    }

    private string NoFile() => CodeWorkspace.NowFiles(_code.Current!).Named(Key) is { } name ? Loc.Current.Format("Visual_Missing", name) : Loc.Current["Story_NoFile"];

    private static Grid LayerGrid(params UIElement?[] cells)
    {
        var grid = new Grid { Margin = new Thickness(0, 0, 0, 4) };
        var widths = new[] { 22, 46, 56, 56, 56, 56, 30 };
        for (var i = 0; i < widths.Length; i++)
        {
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(widths[i]) });
            if (cells[i] is not { } cell) continue;
            Grid.SetColumn(cell, i);
            grid.Children.Add(cell);
        }
        return grid;
    }

    private static Grid LayerHead() => LayerGrid(null, null, Ui.Text("Story_Anim"), Ui.Text("Story_LayerX"), Ui.Text("Story_LayerY"), Noted(Ui.Text("Story_Start"), "Story_StartNote"), null);

    private void ShowLayers()
    {
        var layers = Current?.Layers ?? [];
        if (!layers.Select(l => l.Index).SequenceEqual(_rows.Select(r => r.Index)))
        {
            _rows.Clear();
            _layers.Children.Clear();
            foreach (var layer in layers) { var row = Row(layer.Index); _rows.Add(row); _layers.Children.Add(row.Body); }
        }
        for (var i = 0; i < _rows.Count; i++)
        {
            var (row, layer) = (_rows[i], layers[i]);
            row.Anim.Show(layer.Anim);
            row.X.Show(layer.X);
            row.Y.Show(layer.Y);
            row.Start.Show(layer.Start);
            row.Picture.Source = layer.Anim is { } n ? PictureOf(_now.Action(n)) : null;
        }
        ShowPicked();
    }

    private void ShowPicked()
    {
        foreach (var row in _rows) ((Panel)row.Body).Background = row.Index == _layer ? Brush("Selected") : Brushes.Transparent;
        _openAnim.IsEnabled = Layer?.Anim is { } n && _now.Action(n) is not null;
    }

    private BitmapSource? PictureOf(AirAction? action) => action?.Frames.Select(f => Find(f.Element.Group, f.Element.Number)).FirstOrDefault(s => s is not null) is { } sprite ? Pictures.Of(sprite.Image, sprite.Palette) : null;
    private Sprite? Find(int group, int number) => _sprites.FirstOrDefault(s => s.Group == group && s.Number == number);

    private LayerRow Row(int index)
    {
        var (anim, x, y, start) = (Box("LayerAnim_" + index), Box("LayerX_" + index), Box("LayerY_" + index), Box("LayerStart_" + index, 0));
        StoryLayer? Mine() => Current?.Layers.FirstOrDefault(l => l.Index == index);
        Number(anim, () => Mine()?.Anim ?? 0, n => Set($"layer{index}.anim", n));
        Number(x, () => Mine()?.X ?? 0, n => Set($"layer{index}.offset", $"{n},{Mine()?.Y}"));
        Number(y, () => Mine()?.Y ?? 0, n => Set($"layer{index}.offset", $"{Mine()?.X},{n}"));
        Number(start, () => Mine()?.Start ?? 0, n => Set($"layer{index}.starttime", n));
        var picture = new Image { MaxWidth = 34, Height = 26 };
        var swap = Ui.Id(new Button { Content = picture, Padding = new Thickness(2), Width = 42 }, "LayerPicture_" + index);
        swap.SetBinding(FrameworkElement.ToolTipProperty, Loc.Bind("Story_SwapNote"));
        swap.SetBinding(System.Windows.Automation.AutomationProperties.NameProperty, Loc.Bind("Story_SwapNote"));
        swap.Click += (_, _) => PickPicture(index);
        var delete = Ui.Id(Ui.Mark("×", "Story_DeleteLayer", () => Edit(() => { if (Current is { } s) StoryEdits.RemoveLayer(Document, s, index); })), "LayerDelete_" + index);
        delete.Margin = default;
        var body = LayerGrid(new TextBlock { Text = index.ToString(), VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center }, swap, anim, x, y, start, delete);
        body.PreviewMouseLeftButtonDown += (_, _) => Pick(index);
        body.GotKeyboardFocus += (_, _) => Pick(index);
        return new(index, body, picture, anim, x, y, start);
    }

    private void ShowChecks()
    {
        var found = _file is null ? [] : _now.Check();
        // 絵は、読み終えてから調べる。
        if (_file is not null && _sprites.Count > 0)
            foreach (var action in _now.Actions.Where(a => _now.Scenes.Exists(s => s.Layers.Any(l => l.Anim == a.Number))))
                if (action.Frames.FirstOrDefault(f => f.Element.Group >= 0 && Find(f.Element.Group, f.Element.Number) is null) is { } lost) found.Add(new(lost.Line, "NoPicture", false, action.Number, lost.Element.Group, lost.Element.Number));
        _checkCount.Text = _file is null ? "" : found.Count == 0 ? Loc.Current["Story_NoProblem"] : Loc.Current.Format("Story_CheckCount", found.Count);
        _checks.Items.Clear();
        foreach (var p in found.OrderByDescending(p => p.Stops))
            _checks.Items.Add(new ListBoxItem
            {
                Style = (Style)Application.Current.Resources["ListItem"], Tag = p.Line,
                Content = new TextBlock { TextWrapping = TextWrapping.Wrap, Foreground = Brush(p.Stops ? "Red" : "Fore"), Text = (p.Line is { } line ? Loc.Current.Format("Def_Line", line) + "  " : "") + Loc.Current.Format("Story_" + p.Rule, p.Values) },
            });
    }

    private void ShowLine(int line)
    {
        if (_file is null) return;
        var at = Document.GetLineByNumber(Math.Clamp(line, 1, Document.LineCount));
        _editor.CaretOffset = at.Offset;
        _editor.TextArea.ClearSelection();
        _editor.ScrollToVerticalOffset(Math.Max(0, _editor.TextArea.TextView.GetVisualTopByDocumentLine(at.LineNumber) - 30));
    }

    // ---- 絵と時間 ----

    private void Draw()
    {
        var scene = Current;
        _isShowing = true;
        var length = Math.Max(1, scene?.Length ?? 1);
        _tick = Math.Clamp(_tick, 0, length - 1);
        (_slider.Maximum, _slider.Value) = (length - 1, _tick);
        _isShowing = false;
        _stage.CanMove = CanEdit && !_isPlaying;
        var shown = scene is null ? [] : _picture.Draw(_now, scene, _tick);
        _stage.Show(scene is null ? null : _picture.Screen, shown, _isPlaying ? null : _layer);
        _time.Text = scene is null ? "" : Loc.Current.Format("Story_Now", _tick, scene.Length, _now.Scenes.Skip(Math.Max(0, _now.Start)).Sum(s => s.Length ?? 0));
    }

    /// <summary>フェードが終わり、すべての絵が出そろった所を見せる。</summary>
    private void Rest()
    {
        if (Current is { } s) _tick = Math.Max(0, Math.Min(Math.Max(s.FadeIn.Time, s.Layers.Select(l => l.Start).DefaultIfEmpty().Max()), (s.Length ?? 1) - s.FadeOut.Time - 1));
        Draw();
    }

    private void Choose(int scene)
    {
        Stop();
        (_scene, _layer) = (scene, null);
        Show();
        Rest();
        if (Current is { } s) ShowLine(s.Block.Line);
    }

    private void Pick(int? layer)
    {
        if (_layer == layer) return;
        _layer = layer;
        ShowPicked();
        Draw();
    }

    /// <summary>見ている場面の始めから、最後の場面まで流す。</summary>
    private void Toggle()
    {
        if (_isPlaying) { Stop(); Draw(); return; }
        if (Current is null) return;
        // 動かした時は、その場面の始めから。フェードの途中から始めると見え方が分からない。
        (_isPlaying, _playedFrom, _tick) = (true, 0, 0);
        _clock.Restart();
        CompositionTarget.Rendering += OnRendering;
        _play.SetBinding(ContentControl.ContentProperty, Loc.Bind("Air_Stop"));
    }

    private void Stop()
    {
        if (!_isPlaying) return;
        _isPlaying = false;
        CompositionTarget.Rendering -= OnRendering;
        _play.SetBinding(ContentControl.ContentProperty, Loc.Bind("Air_Play"));
    }

    private void OnRendering(object? sender, EventArgs e)
    {
        var tick = (int)(_clock.Elapsed.TotalSeconds * 60) - _playedFrom;
        if (tick == _tick) return;
        var before = _scene;
        while (tick >= (Current?.Length ?? 0))
        {
            if (_scene + 1 >= _now.Scenes.Count) { Stop(); Rest(); return; }
            tick -= Math.Max(0, Current?.Length ?? 0);
            _playedFrom += Math.Max(0, Current?.Length ?? 0);
            _scene++;
        }
        _tick = tick;
        if (_scene != before) { _layer = null; Show(); } else Draw();
    }

    // ---- 変える ----

    private void MoveLayer(int x, int y) { if (_layer is { } index) Set($"layer{index}.offset", $"{x},{y}"); }

    private void AddScene(StoryScene? like)
    {
        var next = _now.Scenes.Count == 0 ? 0 : _scene + 1;
        Edit(() => StoryEdits.AddScene(Document, _now, _scene, like is null ? null : Current));
        Choose(Math.Min(next, Math.Max(0, _now.Scenes.Count - 1)));
    }

    private void DeleteScene()
    {
        Stop();
        Edit(() => { if (Current is not null) StoryEdits.RemoveScene(Document, _now, _scene); });
        Rest();
    }

    /// <summary>アニメか絵を選んで、層に置く。絵を選ぶと、その絵だけのアニメを作る。</summary>
    /// <param name="layer">替える層。null なら手前に足す。</param>
    private void PickPicture(int? layer)
    {
        if (Current is null) return;
        Stop();
        var list = Ui.Id(new ListBox { HorizontalContentAlignment = HorizontalAlignment.Stretch }, "StoryPick");
        list.ItemTemplate = Ui.Template(() =>
        {
            var row = new FrameworkElementFactory(typeof(StackPanel));
            row.SetValue(StackPanel.OrientationProperty, Orientation.Horizontal);
            row.AppendChild(Ui.PictureCell(nameof(PickRow.Picture), 56));
            row.AppendChild(Ui.TextCell(nameof(PickRow.Name)));
            return row;
        });
        var anims = _now.Actions.Where(a => !a.IsIgnored).Select(a => new PickRow($"{a.Number}  {a.Name}", () => PictureOf(a), a.Number, null)).ToList();
        var sprites = _sprites.Select(s => new PickRow($"{s.Group}, {s.Number}   {s.Image.Width}×{s.Image.Height}", () => Pictures.Of(s.Image, s.Palette), null, s)).ToList();
        var kind = Ui.Combo("StoryPickKind", ["Story_PickAnim", "Story_PickSprite"], -1, at => list.ItemsSource = at == 0 ? anims : sprites);
        kind.SelectedIndex = anims.Count > 0 ? 0 : 1;
        DockPanel.SetDock(kind, Dock.Top);
        var window = Ui.Dialog(layer is null ? "Story_AddLayer" : "Story_SwapNote", Ui.Fill(new DockPanel(), kind, list), "Story_Use", () => list.SelectedItem is PickRow row && Use(row), 380, 520, Preview);
        list.MouseDoubleClick += (_, e) => { if (e.OriginalSource is FrameworkElement { DataContext: PickRow row } && Use(row)) window.Close(); };
        window.ShowDialog();

        bool Use(PickRow row)
        {
            int? target = layer;
            Edit(() =>
            {
                if (Current is not { } scene) return;
                // 空きがあれば一番手前。なければ、途中の空いている番号。
                target ??= scene.Layers.Count == 0 ? 0 : scene.Layers[^1].Index + 1 < StoryScene.MaxLayers ? scene.Layers[^1].Index + 1 : Enumerable.Range(0, StoryScene.MaxLayers).First(i => scene.Layers.All(l => l.Index != i));
                var number = row.Anim ?? StoryEdits.AnimOf(Document, _now, row.Sprite!);
                if (layer is not null) StoryEdits.Set(Document, scene.Block, $"layer{layer}.anim", number.ToString());
                else
                {
                    // 画面の真ん中に置く。
                    var (x, y) = (row.Sprite ?? (_now.Action(number)?.Frames is [var f, ..] ? Find(f.Element.Group, f.Element.Number) : null)) is { } s
                        ? (s.AxisX + (StoryPicture.Width - s.Image.Width) / 2 - scene.Position.X, s.AxisY + (StoryPicture.Height - s.Image.Height) / 2 - scene.Position.Y) : (0, 0);
                    StoryEdits.AddLayer(Document, scene, target.Value, number, x, y);
                }
            });
            _layer = target;
            Show();
            return true;
        }
    }

    // ---- ファイル ----

    /// <summary>新しい場面のファイルを作り、DEFに書く。絵は、まずキャラのSFFを使う。</summary>
    private void Make()
    {
        if (_code.Current is not { } character || _code.DefOf(character) is not { IsReadOnly: false } def) return;
        var files = CodeWorkspace.NowFiles(character);
        // DEFに名前だけが書かれている時は、その名前で作る。
        var name = files.Named(Key) is { } written && CharacterFiles.IsUsableName(written) ? written
            : Enumerable.Range(1, 999).Select(i => Key.Split('.')[0] + (i == 1 ? "" : i) + ".def").First(n => !System.IO.File.Exists(Path.Combine(files.Folder, n)));
        var path = Path.Combine(files.Folder, name);
        if (!App.Ask(new Message("Story_ConfirmMake", name))) return;
        try
        {
            var sprites = files.Named("sprite") is { } sff && files.Find(sff) is { } at ? at : null;
            Sprite? first = null;
            if (sprites is not null)
                try { first = SpriteFile.Read(System.IO.File.ReadAllBytes(sprites)).Sprites is var all ? all.FirstOrDefault(s => (s.Group, s.Number) == (9000, 1)) ?? all.FirstOrDefault(s => !s.Image.IsBroken) : null; }
                catch (SpriteFileException) { } // 絵は後から選べる
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            using var text = new StreamWriter(new FileStream(path, FileMode.CreateNew));
            text.Write(StoryEdits.NewFile(sprites is null ? "" : Path.GetRelativePath(Path.GetDirectoryName(path)!, sprites).Replace('\\', '/'), first));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { VisualContext.Say("Code_SaveFailed", path, e.Message); return; }
        DefEdits.Set(def.Document, Key, name);
        Connect();
    }

    private void ChooseSprites()
    {
        if (_file is not { IsReadOnly: false } file) return;
        var folder = Path.GetDirectoryName(file.Path)!;
        var dialog = new OpenFileDialog { Filter = "*.sff|*.sff", InitialDirectory = folder };
        if (dialog.ShowDialog() != true) return;
        var name = DefView.NameFrom(folder, dialog.FileName) ?? Path.GetFileName(dialog.FileName);
        if (!CharacterFiles.IsUsableName(name)) { VisualContext.Say("Pal_BadName"); return; }
        if (DefView.NameFrom(folder, dialog.FileName) is null)
        {
            var path = Path.Combine(folder, name);
            if (System.IO.File.Exists(path)) { VisualContext.Say("Pal_NameTaken", name); return; }
            if (!App.Ask(new Message("Def_ConfirmCopy", name))) return;
            try { System.IO.File.Copy(dialog.FileName, path); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { VisualContext.Say("Code_SaveFailed", path, e.Message); return; }
        }
        Edit(() =>
        {
            if (_now.Head is { } head) StoryEdits.Set(Document, head, "spr", name);
            else CommandEdits.Insert(Document, 0, $"[SceneDef]\nspr = {name}\n");
        });
    }
}
