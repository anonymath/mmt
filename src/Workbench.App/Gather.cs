using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace Workbench.App;

/// <summary>画面の外へ出た窓も含めて、全部の窓をメインモニターの中央へ集める。分離したウインドウは、ツールの中へ戻す。</summary>
internal static class Gather
{
    private const uint NoSize = 1, NoActivate = 0x10;
    private const int Step = 32;

    public static void All()
    {
        // 見ていた窓を一番手前にする。
        var windows = Application.Current.Windows.Cast<Window>().Where(w => w.IsVisible && w is not Views.FloatWindow).OrderBy(w => w.IsActive).ToList();
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        // メインモニターの左上は、いつも (0, 0)。
        if (!GetMonitorInfo(MonitorFromPoint(default, 1), ref info)) return;
        var area = info.Work;
        for (var i = 0; i < windows.Count; i++)
        {
            var window = windows[i];
            window.WindowState = WindowState.Normal;
            var handle = new WindowInteropHelper(window).Handle;
            // 拡大率の違うモニターから移ると大きさが変わるので、先に移してから測る。
            SetWindowPos(handle, 0, area.Left, area.Top, 0, 0, NoSize | NoActivate);
            GetWindowRect(handle, out var now);
            var (width, height) = (Math.Min(now.Right - now.Left, area.Right - area.Left), Math.Min(now.Bottom - now.Top, area.Bottom - area.Top));
            // 同じ大きさの窓が重なって隠れないよう、少しずつずらす。
            var shift = (2 * i - windows.Count + 1) * Step / 2;
            SetWindowPos(handle, 0, Place(area.Left, area.Right, width, shift), Place(area.Top, area.Bottom, height, shift), width, height, NoActivate);
        }
        foreach (var window in Application.Current.Windows.OfType<Views.FloatWindow>()) window.ComeIn();
        windows.LastOrDefault()?.Activate();
    }

    private static int Place(int from, int to, int size, int shift) => Math.Clamp((from + to - size) / 2 + shift, from, to - size);

    [StructLayout(LayoutKind.Sequential)] private struct Box { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] private struct Spot { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] private struct MonitorInfo { public int Size; public Box Monitor, Work; public uint Flags; }
    [DllImport("user32")] private static extern nint MonitorFromPoint(Spot point, uint flags);
    [DllImport("user32", EntryPoint = "GetMonitorInfoW")] private static extern bool GetMonitorInfo(nint monitor, ref MonitorInfo info);
    [DllImport("user32")] private static extern bool GetWindowRect(nint window, out Box box);
    [DllImport("user32")] private static extern bool SetWindowPos(nint window, nint after, int x, int y, int width, int height, uint flags);
}
