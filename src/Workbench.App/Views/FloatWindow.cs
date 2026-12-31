using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shell;
using Workbench.App.Sprites;

namespace Workbench.App.Views;

/// <summary>ウインドウの控え。場所はツールの作業場所の左上から数える。</summary>
/// <param name="IsStored">しまってあるか。</param>
/// <param name="IsOutside">ツールの外に置いてある。場所は、画面のドットで数える。</param>
public sealed record FloatPlace(SplitLayout Layout, double X, double Y, double Width, double Height, bool IsPinned = false, bool IsStored = false, bool IsOutside = false);

/// <summary>
/// 分離した欄のウインドウ。試合の映像はWindowsが描き、同じ窓の表示は必ずその下に隠れるので、枠のない別の窓にする。
/// ツールの窓の持ち物にして、タスクバーに出さない。作業場所の中に置いたものはツールの窓と一緒に動き、外へ出したものは画面の同じ所に残る。
/// </summary>
public sealed class FloatWindow : Window
{
    private readonly FrameworkElement _area;
    private readonly TextBlock _title = new() { FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
    private readonly Button _pin;
    private Rect _place;
    /// <summary>ツールの外に置いた時の、画面のドットで数えた左上。中にあれば null。</summary>
    private Point? _outside;

    /// <param name="area">ツールの作業場所。</param>
    public FloatWindow(Window owner, FrameworkElement area, Splits splits, Action pin, Action store, Action back, Action placed)
    {
        (Owner, _area, Splits) = (owner, area, splits);
        Style = (Style)Application.Current.Resources["DarkWindow"];
        (ShowInTaskbar, WindowStyle, ResizeMode, WindowStartupLocation, MinWidth, MinHeight) = (false, WindowStyle.None, ResizeMode.CanResize, WindowStartupLocation.Manual, 200, 130);
        SetResourceReference(BackgroundProperty, "Around");
        WindowChrome.SetWindowChrome(this, new WindowChrome { CaptionHeight = 0, ResizeBorderThickness = new Thickness(6), GlassFrameThickness = new Thickness(1), CornerRadius = default });

        _pin = Mark("Float_Pin", new System.Windows.Shapes.Path { Data = Geometry.Parse("M4.5,1.5 L9.5,1.5 M5.5,1.5 L5.5,6.5 L3,8.5 L11,8.5 L8.5,6.5 L8.5,1.5 M7,8.5 L7,13"), Stroke = AppColors.Brush("Fore"), StrokeThickness = 1.5, Width = 14, Height = 14 }, pin);
        var buttons = Ui.Fill(new StackPanel { Orientation = Orientation.Horizontal }, _pin, Mark("Float_Store", "−", store), Mark("Float_Back", "×", back));
        DockPanel.SetDock(buttons, Dock.Right);
        Bar = new Border { Padding = new Thickness(10, 3, 4, 3), Child = Ui.Fill(new DockPanel(), buttons, _title) };
        Bar.SetResourceReference(Border.BackgroundProperty, "PanelHead");
        Bar.SetResourceReference(System.Windows.Documents.TextElement.ForegroundProperty, "PanelText");
        DockPanel.SetDock(Bar, Dock.Top);
        var frame = new Border { BorderThickness = new Thickness(1), Child = Ui.Fill(new DockPanel(), Bar, splits.Fit()) };
        // 今触っているウインドウが分かるようにする。
        void Dress() => frame.SetResourceReference(Border.BorderBrushProperty, IsActive ? "Accent" : "PanelLine");
        Activated += (_, _) => Dress();
        Deactivated += (_, _) => Dress();
        Dress();
        Content = frame;
        // Windowsのキー操作で最大化すると、画面全体を覆ってしまう。
        StateChanged += (_, _) => { if (WindowState != WindowState.Normal) WindowState = WindowState.Normal; };
        SourceInitialized += (_, _) => HwndSource.FromHwnd(Handle).AddHook((nint _, int message, nint _, nint _, ref bool _) =>
        {
            if (message == 0x0232 /* WM_EXITSIZEMOVE */) { ReadPlace(); placed(); }
            return 0;
        });
    }

    private static Button Mark(string key, object mark, Action press)
    {
        var button = Ui.Mark("", key, press);
        (button.Content, button.Margin, button.Padding) = (mark, new Thickness(4, 0, 0, 0), new Thickness(6, 1, 6, 1));
        return button;
    }

    public Splits Splits { get; }
    public Border Bar { get; }
    public IEnumerable<TabPane> Panes => Splits.Leaves.OfType<TabPane>();
    private nint Handle => new WindowInteropHelper(this).Handle;

    public bool IsPinned
    {
        get;
        set { field = value; if (value) _pin.Background = AppColors.Brush("Selected"); else _pin.ClearValue(BackgroundProperty); }
    }

    /// <summary>しまってあるか。</summary>
    public bool IsStored { get; set; }

    /// <summary>引いている間は、カーソルから離れない。</summary>
    public bool IsMoving { get; set; }

    /// <summary>利用者が決めた場所。ツールの窓が狭い間は、収まる所まで寄せて出す。</summary>
    public Rect Place { get => _place; set { _place = value; Follow(); } }

    public void ShowTitle(string title) => _title.Text = Title = title;

    public void Raise() { if (Handle != 0) SetWindowPos(Handle, 0, 0, 0, 0, 0, NoSize | NoMove | NoActivate); }

    /// <summary>今の場所を控える形にする。</summary>
    public FloatPlace Keep(SplitLayout layout)
    {
        var (x, y) = _outside is { } at ? (at.X, at.Y) : (_place.X, _place.Y);
        return new(layout, x, y, _place.Width, _place.Height, IsPinned, IsStored, _outside is not null);
    }

    /// <summary>控えた場所のうち、ツールの外の分を戻す。</summary>
    public void PutOutside(Point at) { _outside = at; Follow(); }

    /// <summary>今の場所に置く。少しでもツールの外へ出ていれば、そこに残す。</summary>
    public void Land()
    {
        IsMoving = false;
        _outside = null;
        // 中と比べる時の、計算の端数は見ない。
        if (_place != default && !Rect.Inflate(new Rect(_area.RenderSize), 1, 1).Contains(_place)) _outside = _area.PointToScreen(_place.TopLeft);
        _place = Shown();
        Follow();
    }

    /// <summary>ツールの中へ戻す。</summary>
    public void ComeIn() { _outside = null; _place = Shown(); Follow(); }

    /// <summary>作業場所の左上から数えた、出す場所。</summary>
    public Rect Shown()
    {
        if (IsMoving) return _place;
        if (_outside is { } outside) return new(_area.PointFromScreen(Reachable(outside)), new Size(Math.Max(MinWidth, _place.Width), Math.Max(MinHeight, _place.Height)));
        var (width, height) = (Math.Min(Math.Max(MinWidth, _place.Width), Math.Max(MinWidth, _area.ActualWidth)), Math.Min(Math.Max(MinHeight, _place.Height), Math.Max(MinHeight, _area.ActualHeight)));
        return new(Math.Clamp(_place.X, 0, Math.Max(0, _area.ActualWidth - width)), Math.Clamp(_place.Y, 0, Math.Max(0, _area.ActualHeight - height)), width, height);
    }

    /// <summary>ツールの窓が動いた時に、同じ所へ付いていく。</summary>
    public void Follow()
    {
        if (Owner is not { WindowState: not WindowState.Minimized } || PresentationSource.FromVisual(_area)?.CompositionTarget is not { } target) return;
        // 拡大率の違うモニターへ出していることがあるので、大きさは自分のいるモニターで数える。
        var (shown, scale) = (Shown(), Handle == 0 ? target.TransformToDevice.M11 : VisualTreeHelper.GetDpi(this).DpiScaleX);
        var at = _area.PointToScreen(shown.TopLeft);
        if (Handle == 0)
        {
            var corner = target.TransformFromDevice.Transform(at);
            (Left, Top, Width, Height) = (corner.X, corner.Y, shown.Width, shown.Height);
        }
        else SetWindowPos(Handle, 0, (int)Math.Round(at.X), (int)Math.Round(at.Y), (int)Math.Round(shown.Width * scale), (int)Math.Round(shown.Height * scale), NoZOrder | NoActivate);
    }

    /// <summary>縁を引いて変えた大きさを控える。</summary>
    private void ReadPlace()
    {
        if (PresentationSource.FromVisual(_area) is null || !GetWindowRect(Handle, out var now)) return;
        var scale = VisualTreeHelper.GetDpi(this).DpiScaleX;
        _place = new(_area.PointFromScreen(new Point(now.Left, now.Top)), new Size((now.Right - now.Left) / scale, (now.Bottom - now.Top) / scale));
        Land();
    }

    /// <summary>モニターを外した後でも、見出しをつかめる所に出す。</summary>
    private Point Reachable(Point at)
    {
        var scale = VisualTreeHelper.GetDpi(this).DpiScaleX;
        var (width, head, hold) = (Math.Max(MinWidth, _place.Width) * scale, 30 * scale, 80 * scale);
        var title = new Box { Left = (int)at.X, Top = (int)at.Y, Right = (int)(at.X + width), Bottom = (int)(at.Y + head) };
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        if (!GetMonitorInfo(MonitorFromRect(ref title, Nearest), ref info)) return at;
        var work = info.Work;
        return new(Math.Clamp(at.X, work.Left - width + hold, work.Right - hold), Math.Clamp(at.Y, work.Top, work.Bottom - head));
    }

    private const uint NoSize = 1, NoMove = 2, NoZOrder = 4, NoActivate = 0x10, Nearest = 2;
    [StructLayout(LayoutKind.Sequential)] private struct Box { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] private struct MonitorInfo { public int Size; public Box Monitor, Work; public uint Flags; }
    [DllImport("user32")] private static extern nint MonitorFromRect(ref Box box, uint flags);
    [DllImport("user32", EntryPoint = "GetMonitorInfoW")] private static extern bool GetMonitorInfo(nint monitor, ref MonitorInfo info);
    [DllImport("user32")] private static extern bool GetWindowRect(nint window, out Box box);
    [DllImport("user32")] private static extern bool SetWindowPos(nint window, nint after, int x, int y, int width, int height, uint flags);
}
