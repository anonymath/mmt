using System.Windows;

namespace Workbench.App;

/// <summary>窓の場所。IsOpen と Layout は、β5までの切り離した窓だけが使う。</summary>
/// <param name="IsOpen">アプリを閉じた時に、切り離したままだったか。</param>
/// <param name="Layout">この窓に並べていた画面。1つだけなら null。</param>
public sealed record ScreenPlace(double Left, double Top, double Width, double Height, bool IsMaximized, bool IsOpen, Views.SplitLayout? Layout = null)
{
    /// <summary>画面を外したあとでも、つかんで動かせる場所に出るか。</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsReachable => Left + Width > SystemParameters.VirtualScreenLeft + 80 && Left < SystemParameters.VirtualScreenLeft + SystemParameters.VirtualScreenWidth - 80
        && Top >= SystemParameters.VirtualScreenTop - 10 && Top < SystemParameters.VirtualScreenTop + SystemParameters.VirtualScreenHeight - 60;
}
