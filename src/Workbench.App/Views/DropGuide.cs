using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Workbench.App.Views;

/// <summary>重ねる相手の欄に色を付ける。試合の映像より手前に出すため、透明な別の窓にする。</summary>
public sealed class DropGuide : Window
{
    /// <param name="box">作業場所の左上から数えた、相手の場所。</param>
    public DropGuide(Window owner, FrameworkElement area, Rect box)
    {
        Owner = owner;
        Style = (Style)Application.Current.Resources["DarkWindow"];
        (WindowStyle, AllowsTransparency, Background, ShowInTaskbar, ShowActivated, IsHitTestVisible, ResizeMode, WindowStartupLocation) = (WindowStyle.None, true, null, false, false, false, ResizeMode.NoResize, WindowStartupLocation.Manual);
        Content = new Border { CornerRadius = new CornerRadius(5), BorderThickness = new Thickness(2), BorderBrush = AppColors.Brush("Accent"), Background = new SolidColorBrush(AppColors.Of("Accent")) { Opacity = .3 } };
        var from = PresentationSource.FromVisual(area)!.CompositionTarget.TransformFromDevice.Transform(area.PointToScreen(box.TopLeft));
        (Left, Top, Width, Height) = (from.X, from.Y, box.Width, box.Height);
        Show();
    }
}
