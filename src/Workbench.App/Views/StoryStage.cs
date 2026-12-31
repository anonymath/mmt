using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Workbench.App.Sprites;
using Workbench.Formats;

namespace Workbench.App.Views;

/// <summary>場面を320x240の画面として見せる欄。値は持たず、動かした量だけを知らせる。</summary>
public sealed class StoryStage : FrameworkElement
{
    private static readonly Pen Frame = new(new SolidColorBrush(Color.FromRgb(0xe8, 0xd8, 0x4a)), 1);
    private readonly WriteableBitmap _picture = new(StoryPicture.Width, StoryPicture.Height, 96, 96, PixelFormats.Bgr32, null);
    private List<(int Layer, int X, int Y, int Width, int Height)> _shown = [];
    private int? _selected;
    private bool _hasPicture;
    private Point? _from;
    private (int X, int Y) _moved;

    public StoryStage()
    {
        (Focusable, ClipToBounds, FocusVisualStyle) = (true, true, null);
        RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.NearestNeighbor);
    }

    public bool CanMove { get; set; }
    public event Action<int?>? Picked;
    /// <summary>押した所から動かした量。</summary>
    public event Action<int, int>? Moved;
    public event Action? Released;
    /// <summary>方向キー。</summary>
    public event Action<int, int>? Nudged;

    /// <param name="screen">null なら何も出さない。</param>
    public void Show(byte[]? screen, List<(int, int, int, int, int)> shown, int? selected)
    {
        (_hasPicture, _shown, _selected) = (screen is not null, shown, selected);
        if (screen is not null) _picture.WritePixels(new Int32Rect(0, 0, StoryPicture.Width, StoryPicture.Height), screen, StoryPicture.Width * 4, 0);
        InvalidateVisual();
    }

    private double Scale => Math.Min(ActualWidth / StoryPicture.Width, ActualHeight / StoryPicture.Height);
    private Point Corner => new((ActualWidth - StoryPicture.Width * Scale) / 2, (ActualHeight - StoryPicture.Height * Scale) / 2);

    protected override Size MeasureOverride(Size available) => new(0, 0);

    protected override void OnRender(DrawingContext dc)
    {
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize));
        if (!_hasPicture || Scale <= 0) return;
        var (scale, corner) = (Scale, Corner);
        var all = new Rect(corner, new Size(StoryPicture.Width * scale, StoryPicture.Height * scale));
        dc.DrawImage(_picture, all);
        dc.DrawRectangle(null, new Pen(AppColors.Brush("Line"), 1), all);
        // 画面の外にはみ出した絵も、どこにあるかは枠で分かる。
        foreach (var s in _shown) if (s.Layer == _selected) dc.DrawRectangle(null, Frame, new Rect(corner.X + s.X * scale, corner.Y + s.Y * scale, s.Width * scale, s.Height * scale));
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        Focus();
        e.Handled = true;
        if (!CanMove || Scale <= 0) return;
        var at = e.GetPosition(this) - Corner;
        var (x, y) = (at.X / Scale, at.Y / Scale);
        var hits = _shown.FindAll(s => x >= s.X && y >= s.Y && x < s.X + s.Width && y < s.Y + s.Height);
        // 選んである層の上なら、その層をつかむ。奥の絵も一覧で選べば動かせる。
        int? hit = hits.Exists(s => s.Layer == _selected) ? _selected : hits.Count > 0 ? hits[^1].Layer : null;
        if (hit != _selected) Picked?.Invoke(hit);
        if (hit is null) return;
        (_from, _moved) = (e.GetPosition(this), default);
        CaptureMouse();
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (_from is not { } from) return;
        var way = (e.GetPosition(this) - from) / Scale;
        var moved = ((int)Math.Round(way.X), (int)Math.Round(way.Y));
        if (moved == _moved) return;
        _moved = moved;
        Moved?.Invoke(moved.Item1, moved.Item2);
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e) => ReleaseMouseCapture();
    protected override void OnLostMouseCapture(MouseEventArgs e) { if (_from is null) return; _from = null; Released?.Invoke(); }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (Keyboard.Modifiers is not (ModifierKeys.None or ModifierKeys.Shift) || e.Key is not (Key.Left or Key.Right or Key.Up or Key.Down)) return;
        var step = Keyboard.Modifiers == ModifierKeys.Shift ? 10 : 1;
        Nudged?.Invoke(e.Key == Key.Left ? -step : e.Key == Key.Right ? step : 0, e.Key == Key.Up ? -step : e.Key == Key.Down ? step : 0);
        e.Handled = true;
    }

    protected override System.Windows.Automation.Peers.AutomationPeer OnCreateAutomationPeer() => new Peer(this);

    private sealed class Peer(StoryStage owner) : System.Windows.Automation.Peers.FrameworkElementAutomationPeer(owner)
    {
        protected override string GetClassNameCore() => nameof(StoryStage);
        protected override System.Windows.Automation.Peers.AutomationControlType GetAutomationControlTypeCore() => System.Windows.Automation.Peers.AutomationControlType.Image;
        protected override bool IsControlElementCore() => true;
        protected override string GetHelpTextCore() => $"layers {string.Join(" ", owner._shown.Select(s => $"{s.Layer}:{s.X},{s.Y}"))}";
    }
}
