using System.Runtime.InteropServices;
using System.Text;

namespace Workbench.Debug;

/// <summary>対象プロセスの窓を探す。</summary>
internal static class Windows
{
    private delegate bool EnumProc(nint window, nint data);

    /// <summary>表示中の窓のうち、指定した種類のもの。exclude なら指定した種類以外。</summary>
    public static nint Find(int pid, string className, bool exclude = false)
    {
        nint found = 0;
        EnumWindows((w, _) =>
        {
            GetWindowThreadProcessId(w, out var owner);
            if (owner != pid || !IsWindowVisible(w)) return true;
            if (ClassName(w) == className == exclude) return true;
            found = w;
            return false;
        }, 0);
        return found;
    }

    /// <summary>エラー画面の文面。出ていなければ null。</summary>
    public static string? ErrorDialogText(int pid)
    {
        var dialog = Find(pid, "#32770");
        if (dialog == 0) return null;
        List<string> texts = [Text(dialog)];
        EnumChildWindows(dialog, (w, _) => { if (ClassName(w) != "Button") texts.Add(Text(w).Trim()); return true; }, 0);
        return string.Join(" / ", texts.Where(t => t.Length > 0));
    }

    /// <summary>窓が5秒以上応答していないか。</summary>
    public static bool IsHung(int pid) => Find(pid, "#32770", exclude: true) is not 0 and var window && IsHungAppWindow(window);

    private static string ClassName(nint window)
    {
        var name = new StringBuilder(64);
        GetClassName(window, name, name.Capacity);
        return name.ToString();
    }

    private static string Text(nint window)
    {
        var text = new StringBuilder(2048);
        SendMessageTimeout(window, 0x000D /* WM_GETTEXT */, text.Capacity, text, 2, 500, out _);
        return text.ToString();
    }

    [DllImport("user32")] private static extern bool EnumWindows(EnumProc callback, nint data);
    [DllImport("user32")] private static extern bool EnumChildWindows(nint parent, EnumProc callback, nint data);
    [DllImport("user32")] private static extern bool IsHungAppWindow(nint window);
    [DllImport("user32")] private static extern bool IsWindowVisible(nint window);
    [DllImport("user32")] private static extern uint GetWindowThreadProcessId(nint window, out int pid);
    [DllImport("user32", CharSet = CharSet.Unicode, EntryPoint = "GetClassNameW")]
    private static extern int GetClassName(nint window, StringBuilder name, int length);
    [DllImport("user32", CharSet = CharSet.Unicode, EntryPoint = "SendMessageTimeoutW")]
    private static extern nint SendMessageTimeout(nint window, uint message, nint w, StringBuilder text, uint flags, uint ms, out nint result);
}
