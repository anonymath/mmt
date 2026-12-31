using System.Globalization;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Input;
using System.Windows.Media;

namespace Workbench.App.Sprites;

/// <summary>四角の横が鮮やかさ、縦が明るさ、右の帯が色相。</summary>
public sealed class ColorPicker : FrameworkElement
{
    private const double Strip = 18, Space = 8;
    private static readonly Brush Hues = Frozen(new LinearGradientBrush(new GradientStopCollection(Enumerable.Range(0, 7).Select(i => { var (r, g, b) = PaletteEdits.FromHsv(i * 60, 1, 1); return new GradientStop(Color.FromRgb(r, g, b), i / 6.0); })), 90));
    private static readonly Brush White = Frozen(new LinearGradientBrush(Colors.White, Color.FromArgb(0, 255, 255, 255), 0)), Dark = Frozen(new LinearGradientBrush(Color.FromArgb(0, 0, 0, 0), Colors.Black, 90));
    private double _hue, _vivid, _value;
    private bool? _onStrip;

    public ColorPicker() { Height = 130; Focusable = false; }

    /// <summary>動かしている間、続けて知らせる。</summary>
    public event Action<(byte R, byte G, byte B)>? Picked;
    public event Action? Released;

    public void Show((byte R, byte G, byte B) color)
    {
        if (PaletteEdits.FromHsv(_hue, _vivid, _value) == color) return;
        var (h, s, v) = PaletteEdits.ToHsv(color);
        // 灰色や黒では、色相の場所を動かさない。
        if (s > 0 && v > 0) _hue = h;
        if (v > 0) _vivid = s;
        _value = v;
        InvalidateVisual();
    }

    private Rect Square => new(0, 0, Math.Max(1, ActualWidth - Strip - Space), Math.Max(1, ActualHeight));

    protected override void OnRender(DrawingContext dc)
    {
        var (square, strip) = (Square, new Rect(Math.Max(0, ActualWidth - Strip), 0, Strip, ActualHeight));
        var (r, g, b) = PaletteEdits.FromHsv(_hue, 1, 1);
        dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(r, g, b)), null, square);
        dc.DrawRectangle(White, null, square);
        dc.DrawRectangle(Dark, null, square);
        dc.DrawRectangle(Hues, null, strip);
        var at = new Point(_vivid * square.Width, (1 - _value) * square.Height);
        dc.PushClip(new RectangleGeometry(new Rect(-6, -6, ActualWidth + 12, ActualHeight + 12)));
        dc.DrawEllipse(null, new Pen(Brushes.Black, 3), at, 5, 5);
        dc.DrawEllipse(null, new Pen(Brushes.White, 1.5), at, 5, 5);
        var y = _hue / 360 * strip.Height;
        dc.DrawRectangle(null, new Pen(Brushes.Black, 3), new Rect(strip.X - 1, y - 2, Strip + 2, 4));
        dc.DrawRectangle(null, new Pen(Brushes.White, 1.5), new Rect(strip.X - 1, y - 2, Strip + 2, 4));
        dc.Pop();
        if (IsEnabled) return;
        dc.PushOpacity(.7);
        dc.DrawRectangle(AppColors.Brush("PanelBack"), null, new Rect(-6, -6, ActualWidth + 12, ActualHeight + 12));
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        var p = e.GetPosition(this);
        _onStrip = p.X > Square.Right + Space / 2;
        CaptureMouse();
        Move(p);
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs e) { if (_onStrip is not null) Move(e.GetPosition(this)); }
    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e) => ReleaseMouseCapture();
    protected override void OnLostMouseCapture(MouseEventArgs e) { if (_onStrip is null) return; _onStrip = null; Released?.Invoke(); }

    private void Move(Point p)
    {
        if (_onStrip == true) _hue = Math.Clamp(p.Y / ActualHeight, 0, 1) * 359.9;
        else (_vivid, _value) = (Math.Clamp(p.X / Square.Width, 0, 1), 1 - Math.Clamp(p.Y / Square.Height, 0, 1));
        InvalidateVisual();
        Picked?.Invoke(PaletteEdits.FromHsv(_hue, _vivid, _value));
    }

    protected override AutomationPeer OnCreateAutomationPeer() => new Peer(this);

    private sealed class Peer(ColorPicker owner) : FrameworkElementAutomationPeer(owner)
    {
        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Image;
        protected override bool IsControlElementCore() => true;
        protected override string GetHelpTextCore() => string.Create(CultureInfo.InvariantCulture, $"hsv {owner._hue:0} {owner._vivid:0.00} {owner._value:0.00}");
    }

    private static T Frozen<T>(T item) where T : Freezable { item.Freeze(); return item; }
}
