using System.Runtime.InteropServices;

namespace Workbench.Debug;

/// <summary>1ピクセル16ビット (RGB565) の画像。上の行から並ぶ。</summary>
public sealed record ScreenImage(int Width, int Height, byte[] Pixels);

/// <summary>MUGENの窓の中身を写し取る。WinMUGENは16ビット色で描くため、RGB565で足りる。</summary>
internal sealed class ScreenCapture(int pid) : IDisposable
{
    private nint _window, _source, _target, _bitmap, _oldBitmap, _bits;
    private int _width, _height;

    public ScreenImage? Capture()
    {
        if (_window == 0 || !GetClientRect(_window, out var r) || r.Right != _width || r.Bottom != _height)
        {
            Dispose();
            _window = Windows.Find(pid, "#32770", exclude: true);
            if (_window == 0 || !GetClientRect(_window, out r) || r.Right <= 0 || r.Bottom <= 0) { _window = 0; return null; }
            (_width, _height) = (r.Right, r.Bottom);
            _source = GetDC(_window);
            _target = CreateCompatibleDC(_source);
            var info = new BitmapInfo { Size = 40, Width = _width, Height = -_height, Planes = 1, Bits = 16, Compression = 3 /* 色の配置を指定 */, Red = 0xF800, Green = 0x07E0, Blue = 0x001F };
            _bitmap = CreateDIBSection(_source, ref info, 0, out _bits, 0, 0);
            if (_bitmap == 0) { DeleteDC(_target); ReleaseDC(_window, _source); _window = 0; return null; }
            _oldBitmap = SelectObject(_target, _bitmap);
        }
        var pixels = new byte[(_width * 2 + 3) / 4 * 4 * _height];
        if (!BitBlt(_target, 0, 0, _width, _height, _source, 0, 0, 0x00CC0020)) return null;
        GdiFlush();
        Marshal.Copy(_bits, pixels, 0, pixels.Length);
        return new ScreenImage(_width, _height, pixels);
    }

    public void Dispose()
    {
        if (_window == 0) return;
        SelectObject(_target, _oldBitmap);
        DeleteObject(_bitmap);
        DeleteDC(_target);
        ReleaseDC(_window, _source);
        _window = 0;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapInfo
    {
        public int Size, Width, Height;
        public short Planes, Bits;
        public int Compression, ImageSize, XPels, YPels, Used, Important;
        public uint Red, Green, Blue;
    }

    [DllImport("user32")] private static extern bool GetClientRect(nint window, out Rect rect);
    [DllImport("user32")] private static extern nint GetDC(nint window);
    [DllImport("user32")] private static extern int ReleaseDC(nint window, nint dc);
    [DllImport("gdi32")] private static extern nint CreateCompatibleDC(nint dc);
    [DllImport("gdi32")] private static extern nint CreateDIBSection(nint dc, ref BitmapInfo info, uint usage, out nint bits, nint section, uint offset);
    [DllImport("gdi32")] private static extern nint SelectObject(nint dc, nint item);
    [DllImport("gdi32")] private static extern bool DeleteObject(nint item);
    [DllImport("gdi32")] private static extern bool DeleteDC(nint dc);
    [DllImport("gdi32")] private static extern bool GdiFlush();
    [DllImport("gdi32")] private static extern bool BitBlt(nint target, int x, int y, int w, int h, nint source, int sx, int sy, uint operation);
}
