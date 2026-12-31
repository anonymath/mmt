using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace Workbench.App.Views;

/// <summary>
/// MUGENの窓の中身を、縦横比を保って映す。描くのはWindowsなので、映像がツールの処理を通ることはない。
/// 映像はこの窓のほかの表示より手前に出る。重ねたい文字は映像の外に置く。
/// </summary>
public sealed class EnginePicture : FrameworkElement
{
    private nint _source, _thumbnail;
    private Int32Rect _shown;

    public EnginePicture()
    {
        LayoutUpdated += (_, _) => Place();
        IsVisibleChanged += (_, _) => Place();
        Unloaded += (_, _) => Release();
    }

    /// <summary>映す窓。0なら何も映さない。</summary>
    public nint Source
    {
        get => _source;
        set
        {
            if (_source == value) return;
            Release();
            _source = value;
            Place();
        }
    }

    // 押せるように、面として塗っておく。
    protected override void OnRender(DrawingContext drawing) => drawing.DrawRectangle(Brushes.Black, null, new Rect(RenderSize));

    private void Place()
    {
        if (_source == 0 || !IsVisible || PresentationSource.FromVisual(this) is not HwndSource host) { Release(); return; }
        if (_thumbnail == 0 && DwmRegisterThumbnail(host.Handle, _source, out _thumbnail) != 0) { _thumbnail = 0; return; }
        if (DwmQueryThumbnailSourceSize(_thumbnail, out var size) != 0 || size.Width <= 0 || size.Height <= 0) return;

        var toPixels = host.CompositionTarget.TransformToDevice;
        var area = new Rect(toPixels.Transform(TranslatePoint(new Point(), (UIElement)host.RootVisual)),
            toPixels.Transform(TranslatePoint(new Point(ActualWidth, ActualHeight), (UIElement)host.RootVisual)));
        // 引いて見る欄に入っている時は、見えている所に収める。映像はほかの欄の上にも出てしまうため。
        for (DependencyObject? at = VisualTreeHelper.GetParent(this); at is not null; at = VisualTreeHelper.GetParent(at))
            if (at is System.Windows.Controls.ScrollContentPresenter seen)
                area.Intersect(new Rect(toPixels.Transform(seen.TranslatePoint(new Point(), (UIElement)host.RootVisual)), toPixels.Transform(seen.TranslatePoint(new Point(seen.ActualWidth, seen.ActualHeight), (UIElement)host.RootVisual))));
        if (area.IsEmpty || area.Width < 8 || area.Height < 8) { Release(); return; }
        // MUGENは4:3。窓の枠の分だけ元の大きさはずれるので、元の大きさからは求めない。
        var width = Math.Min(area.Width, area.Height * 4 / 3);
        var height = width * 3 / 4;
        var shown = new Int32Rect((int)(area.X + (area.Width - width) / 2), (int)(area.Y + (area.Height - height) / 2), (int)width, (int)height);
        if (shown == _shown) return;
        var properties = new ThumbnailProperties
        {
            Flags = 0x01 | 0x08 | 0x10, // 位置、表示、窓の中身だけ
            Left = shown.X, Top = shown.Y, Right = shown.X + shown.Width, Bottom = shown.Y + shown.Height,
            Visible = 1, ClientOnly = 1,
        };
        if (DwmUpdateThumbnailProperties(_thumbnail, ref properties) == 0) _shown = shown;
    }

    private void Release()
    {
        if (_thumbnail != 0) DwmUnregisterThumbnail(_thumbnail);
        (_thumbnail, _shown) = (0, default);
    }

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    private struct ThumbnailProperties
    {
        public int Flags, Left, Top, Right, Bottom, SourceLeft, SourceTop, SourceRight, SourceBottom;
        public byte Opacity;
        public int Visible, ClientOnly;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PixelSize { public int Width, Height; }

    [DllImport("dwmapi")] private static extern int DwmRegisterThumbnail(nint target, nint source, out nint thumbnail);
    [DllImport("dwmapi")] private static extern int DwmUnregisterThumbnail(nint thumbnail);
    [DllImport("dwmapi")] private static extern int DwmQueryThumbnailSourceSize(nint thumbnail, out PixelSize size);
    [DllImport("dwmapi")] private static extern int DwmUpdateThumbnailProperties(nint thumbnail, ref ThumbnailProperties properties);
}
