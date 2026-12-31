using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Workbench.App.Sprites;

namespace Workbench.App;

/// <summary>連続対戦のあとの、Windowsのシャットダウン。</summary>
internal static class PowerOff
{
    /// <summary>Windowsに頼む所。試験では差し替える。/f も秒数も付けないので、保存していないほかのソフトを無理には閉じない。</summary>
    internal static Action Order = () => Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "shutdown.exe"), "/s /t 0") { CreateNoWindow = true, UseShellExecute = false })?.Dispose();

    /// <summary>取り消せるように待つ秒数。</summary>
    internal static int Wait = 60;

    /// <summary>秒読みの窓を出し、取り消されなければシャットダウンを頼む。</summary>
    /// <returns>頼んだら真。</returns>
    public static bool Ask(Window owner)
    {
        var (left, goes) = (Wait, false);
        var text = new TextBlock { TextWrapping = TextWrapping.Wrap };
        void Show() => text.Text = Loc.Current.Format("Off_Counting", left);
        Show();
        var window = Ui.Dialog("League_Shutdown", text, "Off_Now", () => goes = true, 460, 190, owner, "Off_Cancel");
        if (owner.WindowState == WindowState.Minimized) (window.Owner, window.WindowStartupLocation) = (null, WindowStartupLocation.CenterScreen);
        window.Topmost = true;
        var clock = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        clock.Tick += (_, _) =>
        {
            left--;
            Show();
            if (left > 0) return;
            goes = true;
            window.Close();
        };
        clock.Start();
        window.ShowDialog();
        clock.Stop();
        if (!goes) return false;
        try { Order(); return true; }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException) { App.ShowProblem(new Message("Off_Failed", e.Message)); return false; }
    }
}
