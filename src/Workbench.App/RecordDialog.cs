using System.Windows;
using System.Windows.Controls;
using Workbench.App.Sprites;

namespace Workbench.App;

/// <summary>記録を始める前と終える前に確かめる窓。</summary>
internal static class RecordDialog
{
    private static Window? _open;

    public static bool IsOpen => _open is not null;

    /// <summary>開いている間にもう一度キーを押された時は、重ねずに前へ出す。</summary>
    public static bool Raise() => _open?.Activate() is not null;

    /// <param name="mode">始める時に、最初に選んでおく方式。終える時は None。</param>
    /// <param name="isHeld">確かめる間、MUGENを止めているか。</param>
    /// <param name="fromGame">MUGENの窓から呼ばれた。</param>
    /// <returns>選んだ方式。終える時は None。やめたら null。</returns>
    public static RecordingMode? Ask(MatchHost match, RecordingMode mode, bool isHeld, bool fromGame, Window owner)
    {
        RecordingMode? answer = null;
        var body = new StackPanel();
        if (mode == RecordingMode.None) body.Children.Add(Line("Rec_AskStop", "Body"));
        else
            foreach (var kind in new[] { RecordingMode.Values, RecordingMode.Full, RecordingMode.Whole })
            {
                var choose = Ui.Id(new RadioButton { GroupName = "record", IsChecked = kind == mode, Margin = new Thickness(0, 0, 0, 10) }, "RecordAs_" + kind);
                choose.SetBinding(ContentControl.ContentProperty, Loc.Bind("Rec_Choose" + kind));
                choose.SetBinding(FrameworkElement.ToolTipProperty, Loc.Bind("Rec_About" + kind));
                ToolTipService.SetShowDuration(choose, 60_000);
                if (kind == RecordingMode.Values) Allow(choose, match.CanRebuild);
                choose.Checked += (_, _) => mode = kind;
                body.Children.Add(choose);
            }
        if (isHeld) body.Children.Add(Line("Rec_Held", "Sub"));
        var isStart = mode != RecordingMode.None;
        var window = Ui.Dialog(isStart ? "Rec_StartTitle" : "Rec_StopTitle", body, isStart ? "Rec_StartOk" : "Rec_StopOk", () => { answer = mode; return true; }, 520, 0, owner, "Settings_Cancel");
        Show(window, match, fromGame, owner);
        return answer;
    }

    /// <summary>「再現式」を、できないMUGENでは選べないようにする。</summary>
    internal static void Allow(ContentControl rebuild, bool can)
    {
        if (rebuild.IsEnabled == can) return;
        rebuild.IsEnabled = can;
        rebuild.SetBinding(ContentControl.ContentProperty, Loc.Bind(can ? "Rec_ChooseValues" : "Rec_ValuesOff"));
        ToolTipService.SetShowOnDisabled(rebuild, true);
    }

    /// <summary>記録の合計が上限を超えそうな時に、続けるかをたずねる。</summary>
    /// <returns>続けるなら真、記録を終えるなら偽。閉じただけなら、古い記録を消さずに済む方にする。</returns>
    public static bool AskLimit(MatchHost match, bool fromGame, Window owner)
    {
        var goesOn = false;
        var window = Ui.Dialog("Rec_LimitTitle", Ui.Stack(Line("Rec_AskLimit", "Body"), Line("Rec_AskLimitNote", "Sub")), "Rec_LimitGoOn", () => goesOn = true, 520, 0, owner, "Rec_StopOk");
        // 試合の操作のキーを押している最中に出るので、少しの間は受け付けない。
        window.PreviewKeyDown += Block;
        var wait = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        wait.Tick += (_, _) => { wait.Stop(); window.PreviewKeyDown -= Block; };
        window.ContentRendered += (_, _) => wait.Start();
        Show(window, match, fromGame, owner);
        return goesOn;

        static void Block(object sender, System.Windows.Input.KeyEventArgs e) => e.Handled = true;
    }

    private static void Show(Window window, MatchHost match, bool fromGame, Window owner)
    {
        window.Height = double.NaN;
        window.SizeToContent = SizeToContent.Height;
        window.ResizeMode = ResizeMode.NoResize;
        // 最小化した窓に付けると、一緒に隠れてしまう。
        if (owner.WindowState == WindowState.Minimized) (window.Owner, window.WindowStartupLocation) = (null, WindowStartupLocation.CenterScreen);
        window.Topmost = fromGame;
        // 開いている間に試合が終わったら、たずねることがなくなる。
        var wasIdle = match.State == MatchState.Idle;
        void Check() { if (match.State == MatchState.Idle != wasIdle) window.Close(); }
        match.Changed += Check;
        _open = window;
        try { window.ShowDialog(); }
        finally
        {
            _open = null;
            match.Changed -= Check;
        }
    }

    private static TextBlock Line(string key, string style)
    {
        var text = style == "Body" ? new TextBlock() : Ui.Text(key, style);
        if (style == "Body") text.SetBinding(TextBlock.TextProperty, Loc.Bind(key));
        text.TextWrapping = TextWrapping.Wrap;
        text.Margin = new Thickness(0, 0, 0, 10);
        return text;
    }
}
