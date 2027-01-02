using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;

namespace Workbench.App.Sprites;

/// <summary>選んだ絵を大きく見て、軸を合わせ、点を描く欄。道具は別の欄に出す。</summary>
public sealed class SpriteCanvasView : DockPanel
{
    private enum Tool { Move, Pen, Box, Fill, Pick }

    private readonly VisualContext _visual;
    private readonly SpriteStage _stage;
    private readonly Overlays _overlays;
    private readonly OverlayPanel? _panel;
    private readonly SpriteCommands _commands;
    private readonly PaletteSession _colors;
    private readonly AngleLook _angle;
    private readonly TextBlock _note = Ui.Plain("DrawNote"), _inkName = Ui.Plain("DrawInk");
    private readonly Border _ink = new() { Width = 20, Height = 20, BorderThickness = new Thickness(1), Margin = new Thickness(0, 0, 5, 0) };
    private Tool _tool;
    private bool _drawsCopies = true;
    /// <summary>描いている途中の絵。From は描く相手、Start と Last は押した点と前の点。</summary>
    private (Workbench.Formats.Sprite From, byte[] Before, byte[] Pixels, (int X, int Y) Start, (int X, int Y) Last)? _drawing;

    public SpriteCanvasView(VisualContext visual, SpriteCommands commands, Overlays overlays, PaletteSession colors, AngleLook angle)
    {
        (_visual, _overlays, _commands, _colors, _angle) = (visual, overlays, commands, colors, angle);
        _stage = Ui.Id(new SpriteStage(visual.Look) { CanMovePicture = true }, "SpriteStage");
        var bar = Ui.Wrap(
            Ui.Button("Spr_Crop", commands.Crop, "Spr_CropNote"), Ui.Button("Spr_Pad", () => PadView.Show(visual, commands, this), "Spr_PadNote"), Ui.Button("Spr_FlipX", () => commands.Flip(false)), Ui.Button("Spr_FlipY", () => commands.Flip(true)),
            Ui.Button("Spr_TurnLeft", () => commands.Rotate(false)), Ui.Button("Spr_TurnRight", () => commands.Rotate(true)));
        foreach (var item in LookBar(visual, _stage)) bar.Children.Add(item);
        bar.Margin = new Thickness(8, 0, 2, 0);
        var tools = DrawBar();
        _note.Margin = new Thickness(8, 0, 8, 6);
        Tools = Ui.Scroll(Ui.Stack(tools, bar, _note));
        _panel = new OverlayPanel(_overlays, "Over_AddSprites", Describe, () => visual.Sprites is { } doc ? doc.Selected.Select(i => ((int)doc.Items[i].Group, (int)doc.Items[i].Number)) : [], () => Refresh(), isPane: true);
        var on = Ui.Check("Over_On", overlays.IsOn, isOn => { _overlays.IsOn = isOn; Refresh(); }, "Over_Note");
        on.Margin = new Thickness(8, 8, 8, 0);
        SetDock(on, Dock.Top);
        LayerPanel = Ui.Fill(new DockPanel(), on, _panel);
        Loupe = new LoupeView(_stage);
        Children.Add(_stage);
        _stage.RightPicked += (x, y) => PickColor(x, y);
        colors.SelectionChanged += ShowInk;
        colors.Changed += ShowInk;
        angle.Changed += () => { ShowInk(); Refresh(); };
        Loc.Current.PropertyChanged += (_, _) => ShowInk();
        // 絵を右へ動かすのは、軸を左へ動かすのと同じ。
        _stage.PictureMoved += (dx, dy, isLast) => { if (isLast) { Refresh(); commands.MoveAxis(-dx, -dy); } else Refresh(dx, dy); };
        _stage.Nudged += (dx, dy) => commands.MoveAxis(-dx, -dy);
        _stage.DeletePressed += commands.Delete;
        visual.Switched += () => Refresh();
        visual.SpriteSelected += () => Refresh();
        visual.ActChanged += () => Refresh();
        ShowInk();
        Refresh();
    }

    /// <summary>描く道具と、絵の形、見え方のボタン。</summary>
    public FrameworkElement Tools { get; }
    public FrameworkElement LayerPanel { get; }
    public LoupeView Loupe { get; }

    // ---- 描く ----

    private WrapPanel DrawBar()
    {
        var bar = new WrapPanel { Margin = new Thickness(8, 6, 2, 0) };
        foreach (var tool in Enum.GetValues<Tool>())
        {
            var button = Ui.Id(new RadioButton { Style = (Style)Application.Current.Resources["ScreenButton"], GroupName = "draw tool", IsChecked = tool == Tool.Move, Margin = Ui.Gap }, "Draw_" + tool);
            button.SetBinding(ContentControl.ContentProperty, Loc.Bind("Draw_" + tool));
            button.SetBinding(ToolTipProperty, Loc.Bind(tool == Tool.Move ? "Draw_MoveNote" : "Draw_Note"));
            button.Checked += (_, _) =>
            {
                _tool = tool;
                _stage.Drawn = tool == Tool.Move ? null : Draw;
                _stage.Cursor = tool == Tool.Move ? null : Cursors.Cross;
                ShowInk();
            };
            bar.Children.Add(button);
        }
        _ink.SetResourceReference(Border.BorderBrushProperty, "Line");
        _inkName.Margin = new Thickness(0, 0, 12, 0);
        var ink = Ui.Fill(new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(4, 0, 0, 6) }, _ink, _inkName);
        ink.SetBinding(ToolTipProperty, Loc.Bind("Draw_InkNote"));
        return Ui.Fill(bar, ink, Ui.Check("Draw_Copies", true, on => _drawsCopies = on, "Draw_CopiesNote"));
    }

    /// <summary>描く色。何色も選んでいれば、最初の色。</summary>
    private byte Ink => (byte)_colors.Chosen.Min;

    private void ShowInk()
    {
        var (r, g, b) = _visual.Sprites?.CurrentSprite is { } now ? _visual.ColorsOf(now).ColorAt(Ink) : default;
        _ink.Background = new SolidColorBrush(Color.FromRgb(r, g, b));
        _inkName.Text = Loc.Current.Format(Ink == 0 ? "Pal_IsClear" : "Pal_One", Ink);
        _note.Text = _tool != Tool.Move && _angle.IsOn ? Loc.Current["Draw_NotWhileAngle"] : "";
        _note.Visibility = _note.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        _stage.CanMovePicture = !_angle.IsOn;
    }

    private bool PickColor(int x, int y)
    {
        if (_angle.IsOn || _visual.Sprites?.CurrentSprite is not { Image: { IsBroken: false } image } || x < 0 || y < 0 || x >= image.Width || y >= image.Height) return false;
        _colors.Choose([image.Pixels()[y * image.Width + x]]);
        return true;
    }

    private void Draw(int x, int y, DrawStep step)
    {
        if (_tool == Tool.Pick) { if (step is DrawStep.First or DrawStep.Next) PickColor(x, y); return; }
        if (step == DrawStep.First)
        {
            if (_angle.IsOn || _visual.Sprites?.CurrentSprite is not { Image.IsBroken: false } now) return;
            var before = now.Image.Pixels();
            _drawing = (now, before, (byte[])before.Clone(), (x, y), (x, y));
        }
        if (_drawing is not { } d) return;
        var (w, h) = (d.From.Image.Width, d.From.Image.Height);
        if (step is DrawStep.Last or DrawStep.Cancelled)
        {
            _drawing = null;
            // 描いている間に、絵を選び直したり元に戻したりしていたら、なかったことにする。
            if (step == DrawStep.Last && ReferenceEquals(_visual.Sprites?.CurrentSprite, d.From) && !d.Pixels.AsSpan().SequenceEqual(d.Before)) _commands.Paint(d.Pixels, _drawsCopies);
            Refresh();
            return;
        }
        if (_tool == Tool.Pen)
        {
            // 速く動かしても、点が飛ばないようにつなぐ。
            var steps = Math.Max(1, Math.Max(Math.Abs(x - d.Last.X), Math.Abs(y - d.Last.Y)));
            for (var i = 0; i <= steps; i++) Put(d.Last.X + (int)Math.Round((x - d.Last.X) * i / (double)steps), d.Last.Y + (int)Math.Round((y - d.Last.Y) * i / (double)steps));
        }
        else if (_tool == Tool.Box)
        {
            d.Before.CopyTo(d.Pixels, 0);
            var (left, right) = (Math.Max(0, Math.Min(x, d.Start.X)), Math.Min(w - 1, Math.Max(x, d.Start.X)));
            for (var row = Math.Max(0, Math.Min(y, d.Start.Y)); row <= Math.Min(h - 1, Math.Max(y, d.Start.Y)); row++) if (right >= left) d.Pixels.AsSpan(row * w + left, right - left + 1).Fill(Ink);
        }
        else if (step == DrawStep.First && x >= 0 && y >= 0 && x < w && y < h) SpriteEdits.Flood(d.Pixels, w, x, y, Ink);
        _drawing = d with { Last = (x, y) };
        Refresh();

        void Put(int px, int py) { if (px >= 0 && py >= 0 && px < w && py < h) d.Pixels[py * w + px] = Ink; }
    }

    /// <summary>背景と拡大。アニメの画面でも使う。</summary>
    internal static IEnumerable<UIElement> LookBar(VisualContext visual, SpriteStage stage, StageLook? own = null, params MenuItem[] more)
    {
        var look = own ?? visual.Look;
        var axis = Ui.Check("Stage_Axis", look.ShowAxis, on => { look.ShowAxis = on; look.Notify(); });
        yield return axis;
        var colors = new StackPanel { Orientation = Orientation.Horizontal, Margin = Ui.Gap };
        foreach (var hex in new[] { "#1b5a34", "#1e2024", "#ffffff", "#ff00ff", "#3a6ea8" })
        {
            var color = (Color)ColorConverter.ConvertFromString(hex);
            var button = new Button { Background = new SolidColorBrush(color), BorderBrush = AppColors.Brush("SubFore"), Width = 22, Height = 22, Padding = default, Margin = new Thickness(0, 0, 3, 0) };
            button.SetBinding(ToolTipProperty, Loc.Bind("Stage_Back"));
            button.SetBinding(System.Windows.Automation.AutomationProperties.NameProperty, Loc.Bind("Stage_Back"));
            button.Click += (_, _) => { look.Back = color; look.Picture = null; look.Notify(); visual.RefreshLook(); };
            colors.Children.Add(button);
        }
        yield return colors;
        yield return Ui.Button("Stage_BackPicture", () =>
        {
            var dialog = new OpenFileDialog { Filter = $"{Loc.Current["Spr_Pictures"]}|*.png;*.bmp;*.gif;*.jpg;*.jpeg" };
            if (dialog.ShowDialog() != true) return;
            try
            {
                var picture = new BitmapImage();
                picture.BeginInit();
                (picture.CacheOption, picture.UriSource) = (BitmapCacheOption.OnLoad, new Uri(dialog.FileName));
                picture.EndInit();
                // 画像のdpiに関係なく、1点を1点として出す。
                look.Picture = new FormatConvertedBitmap(picture, PixelFormats.Bgra32, null, 0);
                look.Notify();
            }
            catch (Exception e) when (e is IOException or NotSupportedException or FileFormatException) { VisualContext.Say("Code_OpenFailed", dialog.FileName, e.Message); }
        });
        var zoom = AppFonts.Wide(new TextBlock { TextAlignment = TextAlignment.Center, VerticalAlignment = VerticalAlignment.Center }, 46);
        void Show() { zoom.Text = $"{look.Zoom * 100:0}%"; axis.IsChecked = look.ShowAxis; }
        look.Changed += Show;
        Show();
        var tools = new StackPanel { Orientation = Orientation.Horizontal };
        yield return Ui.Fill(tools, Ui.Mark("−", "Stage_Smaller", () => stage.ZoomBy(-1)), zoom, Ui.Mark("＋", "Stage_Larger", () => stage.ZoomBy(1)), Ui.Button("Stage_Center", () => { look.Shift = look.PictureShift = default; look.Notify(); }));
        yield return LookMenu(visual, stage, look, more);
    }

    /// <summary>たまに使う見え方を、1つのボタンにまとめたもの。</summary>
    private static Button LookMenu(VisualContext visual, SpriteStage stage, StageLook look, MenuItem[] more)
    {
        var menu = new ContextMenu();
        List<(MenuItem Item, Func<bool> IsOn)> marks = [];
        void Add(string key, Func<bool> isOn, Action set)
        {
            var item = Ui.Id(Ui.Item(key, () => { set(); look.Notify(); }), key);
            marks.Add((item, isOn));
            menu.Items.Add(item);
        }
        foreach (var line in Enum.GetValues<AxisLine>()) Add("Line_" + line, () => look.ShowAxis && look.Line == line, () => (look.Line, look.ShowAxis) = (line, !look.ShowAxis || look.Line != line));
        menu.Items.Add(new Separator());
        Add("Look_Grid", () => look.ShowGrid, () => look.ShowGrid = !look.ShowGrid);
        var depth = Ui.Id(Ui.Item("Look_GridDepth", () => { }), "Look_GridDepth");
        for (var percent = 10; percent <= 100; percent += 10)
        {
            var value = percent;
            // 絵を見ながら選び直せるよう、押しても閉じない。
            var item = Ui.Id(new MenuItem { Header = $"{value}%", StaysOpenOnClick = true }, "Look_Grid" + value);
            item.Click += (_, _) => { (look.GridPercent, look.ShowGrid) = (value, true); look.Notify(); Mark(); };
            marks.Add((item, () => look.GridPercent == value));
            depth.Items.Add(item);
        }
        menu.Items.Add(depth);
        menu.Items.Add(new Separator());
        foreach (var way in Enum.GetValues<BackWay>()) Add("Back_" + way, () => look.Way == way, () => (look.Way, look.PictureShift) = (way, default));
        Add("Back_Half", () => look.IsHalf, () => look.IsHalf = !look.IsHalf);
        Add("Back_Front", () => look.IsFront, () => look.IsFront = !look.IsFront);
        menu.Items.Add(new Separator());
        Add("Look_Clear", () => look.ShowsClear, () => look.ShowsClear = !look.ShowsClear);
        if (look == visual.Look) Add("Look_Blend", () => look.ShowsBlend, () => { look.ShowsBlend = !look.ShowsBlend; visual.RefreshLook(); });
        foreach (var item in more) menu.Items.Add(item);
        menu.Items.Add(new Separator());
        menu.Items.Add(Ui.Item("Look_Save", () => SaveView(stage)));
        // 開くたびに、もう一方の画面で変えた分も合わせる。
        menu.Opened += (_, _) => Mark();
        void Mark()
        {
            foreach (var (item, isOn) in marks) { item.IsChecked = isOn(); if (AutomationProperties.GetAutomationId(item).StartsWith("Back_", StringComparison.Ordinal)) item.IsEnabled = look.Picture is not null; }
        }
        var button = Ui.Button("Look_More", () => { }, "Look_MoreNote");
        button.ContextMenu = menu;
        button.Click += (_, _) => (menu.PlacementTarget, menu.Placement, menu.IsOpen) = (button, System.Windows.Controls.Primitives.PlacementMode.Bottom, true);
        return button;
    }

    private static void SaveView(SpriteStage stage)
    {
        var picture = stage.Snapshot();
        var dialog = new SaveFileDialog { Filter = "PNG|*.png|BMP|*.bmp" };
        if (dialog.ShowDialog() != true) return;
        BitmapEncoder encoder = Path.GetExtension(dialog.FileName).Equals(".bmp", StringComparison.OrdinalIgnoreCase) ? new BmpBitmapEncoder() : new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(new FormatConvertedBitmap(picture, PixelFormats.Bgr24, null, 0)));
        using var memory = new MemoryStream();
        encoder.Save(memory);
        try { Workbench.Formats.SafeFile.Write(dialog.FileName, f => f.Write(memory.ToArray()), null); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { VisualContext.Say("Code_SaveFailed", dialog.FileName, e.Message); }
    }

    private void Refresh(int dx = 0, int dy = 0)
    {
        List<StageLayer> layers = [];
        StageLayer? main = null;
        if (_visual.Sprites is { CurrentSprite: { } now } doc)
        {
            foreach (var o in _overlays.ToDraw())
            {
                var isMain = o.Kind == OverlayKind.Current;
                if ((isMain ? now : SpriteOf(o)) is not { } s || (isMain && _drawing is { } d && ReferenceEquals(d.From, s) ? Pictures.Make(d.Pixels, s.Image.Width, s.Image.Height, _visual.ColorsOf(s)) : Pictures.Of(s.Image, _visual.ColorsOf(s))) is not { } picture) continue;
                layers.Add(new(picture, isMain ? dx : 0, isMain ? dy : 0, s.AxisX, s.AxisY, Opacity: o.Percent / 100.0));
                if (isMain) main = layers[^1] = _angle.IsOn && VisualContext.Turned(s, _visual.ColorsOf(s), _angle) is { } turned ? turned with { Opacity = o.Percent / 100.0 } : layers[^1];
            }
        }
        (_stage.Layers, _stage.Main) = (layers, main);
        _stage.InvalidateVisual();
        _panel?.Show();
    }

    /// <summary>重ねる絵。編集中の絵と同じものは、二重に描かないよう外す。</summary>
    private Workbench.Formats.Sprite? SpriteOf(Overlay o)
    {
        if (_visual.Sprites is not { } doc) return null;
        // shortcut: 同じ番号の絵が複数あると最初の1枚になる。区別が要るなら、並びの場所も持たせる。
        var at = o.Kind == OverlayKind.Near ? doc.Current + o.A : doc.IndexOf(o.A, o.B);
        return at >= 0 && at < doc.Items.Count && at != doc.Current ? doc.Items[at] : null;
    }

    private (string, bool) Describe(Overlay o)
    {
        if (o.Kind == OverlayKind.Current) return (Loc.Current["Over_Current"], true);
        var sprite = SpriteOf(o);
        var number = sprite is null ? "" : $"  {sprite.Group}, {sprite.Number}";
        return (o.Kind == OverlayKind.Fixed ? $"{o.A}, {o.B}" : Loc.Current.Format(o.A < 0 ? "Over_Before" : "Over_After", Math.Abs(o.A)) + number, sprite is not null);
    }
}
