using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Workbench.Formats;

namespace Workbench.App.Sprites;

/// <summary>パレットの色で絵を見る欄。絵を押すと、その場所の色を選ぶ。</summary>
public sealed class PalettePreview : DockPanel
{
    private enum Mode { One, All, Play }

    private readonly PaletteSession _session;
    private readonly StageLook _look = new() { ShowAxis = false, FitLimit = 4 };
    private readonly SpriteStage _stage;
    private readonly WrapPanel _all = new();
    private readonly ScrollViewer _allScroll;
    private readonly TextBox _number = Ui.Id(AppFonts.Wide(new TextBox { VerticalAlignment = VerticalAlignment.Center }, 74), "PalSprite");
    private readonly NumberBox _anim = Ui.Id(new NumberBox { Minimum = 0, Maximum = 999999 }, "PalAnim");
    private readonly StackPanel _oneBar, _playBar;
    private readonly TextBlock _note = Ui.Plain("PalPreviewNote");
    private readonly Stopwatch _clock = new();
    private Mode _mode;
    private bool _isMarking, _isPlaying;
    private byte[] _pixels = [];
    private Sprite? _shown;
    private OpenCharacter? _fitted;
    private int _tick = -1;

    public PalettePreview(PaletteSession session)
    {
        _session = session;
        _look.Back = session.Visual.Look.Back;
        _stage = Ui.Id(new SpriteStage(_look) { PointPicked = Pick }, "PaletteStage");
        _allScroll = Ui.Scroll(_all);
        _allScroll.Visibility = Visibility.Collapsed;
        _number.LostKeyboardFocus += (_, _) => Jump();
        _number.KeyDown += (_, e) => { if (e.Key == Key.Enter) { Jump(); e.Handled = true; } };
        _anim.Show(0);
        _anim.Entered += _ => { _clock.Restart(); Refresh(); };
        _anim.Stepped += StepAnim;

        var modes = new StackPanel { Orientation = Orientation.Horizontal, Margin = Ui.Gap };
        foreach (var mode in Enum.GetValues<Mode>())
        {
            var button = Ui.Id(new RadioButton { Style = (Style)Application.Current.Resources["ScreenButton"], GroupName = "palette view", IsChecked = mode == Mode.One, Margin = new Thickness(0, 0, 4, 0) }, "PalMode" + mode);
            button.SetBinding(ContentControl.ContentProperty, Loc.Bind("Pal_Mode" + mode));
            button.Checked += (_, _) => { _mode = mode; Switch(); };
            modes.Children.Add(button);
        }
        _oneBar = Ui.Field("Pal_Sprite", _number, Ui.Mark("◀", "Pal_Previous", () => session.StepSample(-1)), Ui.Mark("▶", "Pal_Next", () => session.StepSample(1)));
        foreach (var b in _oneBar.Children.OfType<Button>()) b.Margin = new Thickness(4, 0, 0, 0);
        _playBar = Ui.Field("Pal_Anim", _anim);
        var bar = Ui.Wrap(modes, _oneBar, _playBar, Ui.Check("Pal_Mark", false, on => { _isMarking = on; Refresh(); }, "Pal_MarkNote"));
        foreach (var item in SpriteCanvasView.LookBar(session.Visual, _stage, _look).Skip(1)) bar.Children.Add(item);
        bar.Margin = new Thickness(8, 6, 2, 0);
        _note.Margin = new Thickness(8, 0, 8, 6);
        SetDock(bar, Dock.Top);
        SetDock(_note, Dock.Top);
        Ui.Fill(this, bar, _note, Ui.Fill(new Grid(), _stage, _allScroll));

        // 背景に写真を置いた時は、並べた絵の後ろは色のまま。
        _look.Changed += () => { if (_mode != Mode.One) Refresh(); };
        session.Changed += Refresh;
        session.SelectionChanged += () => { if (_isMarking) Refresh(); };
        Loc.Current.PropertyChanged += (_, _) => Refresh();
        IsVisibleChanged += (_, _) => Switch();
        Switch();
    }

    private void Switch()
    {
        var plays = _mode == Mode.Play && IsVisible;
        if (plays != _isPlaying)
        {
            _isPlaying = plays;
            if (plays) { _clock.Restart(); CompositionTarget.Rendering += OnRendering; } else CompositionTarget.Rendering -= OnRendering;
        }
        _stage.Visibility = _mode == Mode.All ? Visibility.Collapsed : Visibility.Visible;
        _allScroll.Visibility = _mode == Mode.All ? Visibility.Visible : Visibility.Collapsed;
        _oneBar.Visibility = _mode == Mode.Play ? Visibility.Collapsed : Visibility.Visible;
        _playBar.Visibility = _mode == Mode.Play ? Visibility.Visible : Visibility.Collapsed;
        _stage.PointPicked = _mode == Mode.One ? Pick : null;
        Refresh();
    }

    private void OnRendering(object? sender, EventArgs e)
    {
        var tick = (int)(_clock.Elapsed.TotalSeconds * 60);
        if (tick == _tick) return;
        _tick = tick;
        Refresh();
    }

    private void Jump()
    {
        var parts = _number.Text.Split([',', ' '], StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length > 0 && int.TryParse(parts[0], out var group) && _session.Visual.Sprites is { } sprites)
        {
            if (parts.Length > 1 && int.TryParse(parts[1], out var number)) _session.ShowSample(group, number);
            else if (sprites.Items.FirstOrDefault(s => s.Group == group) is { } first) _session.ShowSample(group, first.Number);
        }
        Refresh();
    }

    private void StepAnim(int by)
    {
        if (_session.Visual.Anims is not { Actions.Count: > 0 } anims || !int.TryParse(_anim.Text, out var now)) return;
        var numbers = anims.Actions.Select(a => a.Number).Distinct().Order().ToList();
        var at = numbers.BinarySearch(now);
        _anim.Show(numbers[Math.Clamp((at < 0 ? ~at - (by > 0 ? 1 : 0) : at) + Math.Sign(by), 0, numbers.Count - 1)]);
        _clock.Restart();
        Refresh();
    }

    /// <summary>押したまま動かすと、通った色をすべて選ぶ。</summary>
    private void Pick(int x, int y, bool isFirst)
    {
        if (_shown is not { } sprite || _pixels.Length != sprite.Image.Width * sprite.Image.Height) return;
        int color = _pixels[y * sprite.Image.Width + x];
        // 透明な所から引っぱり始めた時は、0番を入れない。
        if (!isFirst) { if (color == 0) return; if (_session.Chosen is { Count: 1, Min: 0 }) _session.Choose([color]); else _session.Add(color); }
        else if (Keyboard.Modifiers == ModifierKeys.Shift) _session.ChooseTo(color);
        else if (Keyboard.Modifiers == ModifierKeys.Control) _session.Toggle(color);
        else _session.Choose([color]);
    }

    /// <summary>選んでいない色を暗くする。</summary>
    private SpritePalette Marked(SpritePalette colors)
    {
        if (!_isMarking) return colors;
        return colors.With(Enumerable.Range(0, 256).Where(i => !_session.Chosen.Contains(i)).Select(i => { var (r, g, b) = colors.ColorAt(i); var gray = (byte)((r + g + b) / 12); return (i, (gray, gray, gray)); }));
    }

    private void Refresh()
    {
        var visual = _session.Visual;
        var (sprite, colors) = (_session.Sample, _session.Colors);
        if (!_number.IsKeyboardFocused || sprite is not null) _number.Text = sprite is null ? "" : $"{sprite.Group},{sprite.Number}";
        _note.Text = "";
        List<StageLayer> layers = [];
        if (sprite is { Image.IsBroken: false } && colors is not null && _mode != Mode.Play)
        {
            var isFixed = _session.Act is not null && !visual.Sprites!.ShowsAct(sprite);
            _note.Text = Loc.Current[isFixed ? "Pal_FixedSprite" : _mode == Mode.All ? "Pal_AllNote" : "Pal_PickNote"];
            if (_mode == Mode.All) ShowAll(sprite, isFixed);
            else
            {
                if (!ReferenceEquals(_shown?.Image, sprite.Image)) _pixels = sprite.Image.Pixels();
                _shown = sprite;
                // 軸が絵から離れているキャラもあるので、軸ではなく絵の下の中央を合わせる。
                layers.Add(new(Pictures.Make(_pixels, sprite.Image.Width, sprite.Image.Height, Marked(isFixed ? sprite.Palette : colors)), 0, 0, sprite.Image.Width / 2, sprite.Image.Height));
            }
            if (visual.Character != _fitted) (_fitted, _look.FitHeight) = (visual.Character, sprite.Image.Height);
        }
        else if (_mode == Mode.Play && visual.Anims?.Actions.FirstOrDefault(a => a.Number.ToString() == _anim.Text) is { Frames.Count: > 0 } action)
        {
            var e = action.Frames[action.FrameAt(Math.Max(0, _tick))].Element;
            // 透過は色の確かめの邪魔になるので、かけない。
            if (visual.Sprites?.Find(e.Group, e.Number) is { } s && Pictures.Of(s.Image, Marked(visual.ColorsOf(s))) is { } picture) layers.Add(new(picture, e.X, e.Y, s.AxisX, s.AxisY, e.FlipX, e.FlipY));
        }
        else if (_mode == Mode.All) _all.Children.Clear();
        if (_mode == Mode.Play && layers.Count == 0) _note.Text = visual.Character is null ? "" : Loc.Current["Pal_NoAnim"];
        _stage.Layers = layers;
        _stage.InvalidateVisual();
    }

    /// <summary>12個までを並べる。押すと、そのパレットを選ぶ。</summary>
    private void ShowAll(Sprite sprite, bool isFixed)
    {
        var slots = _session.Visual.Character!.Palettes.Where(p => p.Act is not null).ToList();
        _allScroll.Background = new SolidColorBrush(_look.Back);
        while (_all.Children.Count > slots.Count) _all.Children.RemoveAt(_all.Children.Count - 1);
        while (_all.Children.Count < slots.Count)
        {
            var image = new Image { Stretch = Stretch.Fill };
            RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.NearestNeighbor);
            var name = new TextBlock { HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 4, 0, 0) };
            var button = new Button { Content = Ui.Stack(image, name), Margin = new Thickness(6), Padding = new Thickness(6) };
            button.Click += (_, _) => _session.Visual.UseAct((string)button.Tag);
            _all.Children.Add(button);
        }
        var pixels = sprite.Image.Pixels();
        for (var i = 0; i < slots.Count; i++)
        {
            var button = (Button)_all.Children[i];
            var (image, name) = ((Image)((StackPanel)button.Content).Children[0], (TextBlock)((StackPanel)button.Content).Children[1]);
            image.Source = Pictures.Make(pixels, sprite.Image.Width, sprite.Image.Height, Marked(isFixed ? sprite.Palette : slots[i].Act!.Colors));
            (image.Width, image.Height) = (sprite.Image.Width * _look.Zoom, sprite.Image.Height * _look.Zoom);
            name.Text = $"{slots[i].Name}  {slots[i].Act!.Name}";
            (button.Tag, button.Background) = (slots[i].Name, slots[i].Number == _session.Visual.Slot?.Number ? (Brush)Application.Current.Resources["Selected"] : new SolidColorBrush(_look.Back));
            name.Foreground = slots[i].Number == _session.Visual.Slot?.Number ? AppColors.Brush("Fore") : _look.Back is { R: var r, G: var g, B: var b } && r * 3 + g * 6 + b > 1200 ? Brushes.Black : Brushes.White;
            Ui.Id(button, "PalAll" + slots[i].Number);
        }
    }
}
