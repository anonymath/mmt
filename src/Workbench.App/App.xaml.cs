using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;

namespace Workbench.App;

public partial class App : Application
{
    private EventWaitHandle? _running;

    private bool _isTelling;

    /// <summary>--settings ファイル で、別の設定を使える (動作確認用)。</summary>
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        EventManager.RegisterClassHandler(typeof(Window), FrameworkElement.LoadedEvent, new RoutedEventHandler((w, _) => AppColors.DressFrame((Window)w)));
        // 言語や設定をたずねる窓も含めて、どの窓からでも効くようにする。
        EventManager.RegisterClassHandler(typeof(Window), UIElement.PreviewKeyDownEvent, new KeyEventHandler((_, k) =>
        {
            switch (Shortcuts.Current.Find(k))
            {
                case "Gather": Gather.All(); break;
                // 再生のバーの近くでだけ働く。ほかの所では、ページを送るキーのまま。
                case Shortcuts.ZoomIn when Views.TimelineView.Near is { } bar: bar.Zoom(1); break;
                case Shortcuts.ZoomOut when Views.TimelineView.Near is { } bar: bar.Zoom(-1); break;
                default: return;
            }
            k.Handled = true;
        }));
        EventManager.RegisterClassHandler(typeof(ScrollBar), UIElement.PreviewMouseLeftButtonDownEvent, new MouseButtonEventHandler(GrabScroll));
        DispatcherUnhandledException += (_, x) =>
        {
            x.Handled = true;
            // 吹き出しを出したウインドウが閉じた直後にマウスが動くと、WPFの中で失敗する (実測)。吹き出しが消えるだけなので、知らせない。
            if (x.Exception is System.ComponentModel.Win32Exception { NativeErrorCode: 1400 } && x.Exception.StackTrace?.Contains("PopupControlService") == true) return;
            // 描くたびに起きる失敗で、知らせの窓を重ね続けると落ちる。
            if (_isTelling) return;
            _isTelling = true;
            try { ShowProblem(new Message("Error_Unexpected", x.Exception.GetBaseException().Message)); }
            finally { _isTelling = false; }
            // 起動の途中で失敗すると、窓のないMMTが残り、次の起動もそちらへ渡して終わってしまう。
            if (!Windows.OfType<Window>().Any(w => w.IsVisible)) Shutdown(1);
        };
        var at = Array.IndexOf(e.Args, "--settings");
        var path = at < 0 || at + 1 >= e.Args.Length ? AppSettings.DefaultPath : Path.GetFullPath(e.Args[at + 1]);
        // 2つ動くと、編集中の控えと設定を上書きし合う。もう動いていれば、そちらの窓を出して終わる。
        var name = "MMT-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(path.ToLowerInvariant())));
        _running = new EventWaitHandle(false, EventResetMode.AutoReset, name, out var isFirst);
        if (!isFirst)
        {
            AllowSetForegroundWindow(-1);
            _running.Set();
            Shutdown();
            return;
        }
        LoadCursors(Path.Combine(Path.GetDirectoryName(path)!, "temp"));
        var settings = AppSettings.Load(path);
        AppColors.Use(settings);
        AppFonts.Use(settings);
        Shortcuts.Current.Use(settings.Keys);
        if (settings.Language is null)
        {
            // たずねる窓を閉じただけでは、アプリを終わらせない。
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            new LanguageWindow(settings).ShowDialog();
            Loc.Current.Language = settings.Language ?? "en";
            if (settings.Language is not null) new TermsWindow().ShowDialog();
            if (settings.Language is not null && settings.Engine is null) new EngineWindow(settings).ShowDialog();
            ShutdownMode = ShutdownMode.OnLastWindowClose;
        }
        Loc.Current.Language = settings.Language ?? "en";
        var window = new MainWindow(settings);
        MainWindow = window;
        window.Show();
        ThreadPool.RegisterWaitForSingleObject(_running, (_, _) => Dispatcher.BeginInvoke(() => BringToFront(window)), null, Timeout.Infinite, executeOnlyOnce: false);
    }

    /// <summary>
    /// 編集欄の行番号と、一覧表の見出しは、マウスの形を読む時に1度だけ、一時ファイルを作って消す (実測)。AppData のTempではなく、渡した場所で先に済ませる。
    /// 一時ファイルの場所はすぐ元に戻し、あとで起動するMUGENやブラウザーには影響させない。
    /// </summary>
    private static void LoadCursors(string folder)
    {
        var usual = Environment.GetEnvironmentVariable("TMP");
        try
        {
            Directory.CreateDirectory(folder);
            Environment.SetEnvironmentVariable("TMP", folder);
            var margin = new ICSharpCode.AvalonEdit.Editing.LineNumberMargin();
            margin.BeginInit();
            margin.EndInit();
            var header = new System.Windows.Controls.GridViewColumnHeader { Width = 50 };
            header.BeginInit();
            header.EndInit();
            header.Measure(new Size(50, 20));
            header.Arrange(new Rect(0, 0, 50, 20));
            Directory.Delete(folder, recursive: true);
        }
        // 一時ファイルに書けない時は、見出しの形の中から XamlParseException で届く (実測)。
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Windows.Markup.XamlParseException) { }
        finally { Environment.SetEnvironmentVariable("TMP", usual); }
    }

    private static void BringToFront(Window window)
    {
        if (window.WindowState == WindowState.Minimized) SystemCommands.RestoreWindow(window);
        // たずねる窓を開いている間は、そちらを前に出す。
        SetForegroundWindow(GetLastActivePopup(new WindowInteropHelper(window).Handle));
    }

    public static void ShowProblem(Message message) => MessageBox.Show(message.ToString(), Loc.Current["AppName"], MessageBoxButton.OK, MessageBoxImage.Warning);

    /// <summary>名前だけで起動すると、開いたばかりのキャラのフォルダーにある同じ名前のファイルが動いてしまう。</summary>
    public static void Explore(string arguments) => System.Diagnostics.Process.Start(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"), arguments);

    /// <summary>「はい」か「いいえ」で答えてもらう。</summary>
    public static bool Ask(Message message) => MessageBox.Show(message.ToString(), Loc.Current["AppName"], MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes;

    /// <summary>スクロールバーの溝を押すと、つまみがそこへ来て、そのまま引ける。</summary>
    private static void GrabScroll(object sender, MouseButtonEventArgs e)
    {
        if (sender is not ScrollBar { Track: { Thumb: { } thumb } track } bar || e.OriginalSource is Visual at && thumb.IsAncestorOf(at)) return;
        var value = track.ValueFromPoint(e.GetPosition(track));
        if (!double.IsFinite(value)) return;
        (bar.Orientation == Orientation.Vertical ? ScrollBar.ScrollToVerticalOffsetCommand : ScrollBar.ScrollToHorizontalOffsetCommand).Execute(value, bar);
        bar.UpdateLayout();
        thumb.RaiseEvent(new MouseButtonEventArgs(e.MouseDevice, e.Timestamp, e.ChangedButton) { RoutedEvent = UIElement.MouseLeftButtonDownEvent });
        e.Handled = true;
    }

    [DllImport("user32")] private static extern bool AllowSetForegroundWindow(int process);
    [DllImport("user32")] private static extern bool SetForegroundWindow(nint window);
    [DllImport("user32")] private static extern nint GetLastActivePopup(nint window);
}
