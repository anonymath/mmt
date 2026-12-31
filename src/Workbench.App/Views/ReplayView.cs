using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Workbench.App.Sprites;

namespace Workbench.App.Views;

/// <summary>記録した試合の画面。</summary>
public sealed class ReplayView : Grid
{
    private readonly MatchHost _match;
    private readonly Image _picture = new();
    private readonly TextBlock _notice = Ui.Plain("ReplayNotice");

    public ReplayView(MatchHost match)
    {
        _match = match;
        RenderOptions.SetBitmapScalingMode(_picture, BitmapScalingMode.HighQuality);
        (_notice.TextAlignment, _notice.MaxWidth, _notice.HorizontalAlignment) = (TextAlignment.Center, 420, HorizontalAlignment.Center);
        _notice.Foreground = CodeColors.Frozen("#a4abb5"); // 黒い画面の上に出す
        Background = Brushes.Black;
        Ui.Fill(this, _picture, _notice);
        match.Changed += () => { if (this.IsSeen()) Refresh(); };
        IsVisibleChanged += (_, _) => { if (IsVisible) Refresh(); };
        Loc.Current.PropertyChanged += (_, _) => Refresh();
        Refresh();
    }

    private void Refresh()
    {
        var replay = _match.Replay;
        _picture.Source = replay?.Screen;
        _notice.Text = replay is null ? Loc.Current["Replay_Pick"] : replay.Screen is not null ? "" : Loc.Current[replay.HasScreens ? "Replay_NoScreenYet" : "Replay_NoScreens"];
    }
}
