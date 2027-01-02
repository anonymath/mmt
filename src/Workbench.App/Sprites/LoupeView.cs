using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Workbench.App.Sprites;

/// <summary>作業欄の一部を大きく見る欄。普段はマウスの所を、範囲を決めたらそこを映す。</summary>
public sealed class LoupeView : DockPanel
{
    private static readonly double[] Powers = [1, 2, 3, 4, 6, 8, 12, 16, 24, 32, 48, 64];

    private sealed class Glass(SpriteStage stage, LoupeView owner) : FrameworkElement
    {
        protected override Size MeasureOverride(Size available) => default;
        protected override void OnRender(DrawingContext dc) => stage.PaintLoupe(dc, RenderSize, owner.Power, owner.Range is { } r ? r.TopLeft + (Vector)r.Size / 2 : stage.Spot);
    }

    private readonly SpriteStage _stage;
    private readonly Glass _glass;
    private readonly TextBlock _power = AppFonts.Wide(new TextBlock { TextAlignment = TextAlignment.Center, VerticalAlignment = VerticalAlignment.Center }, 50);
    private readonly CheckBox _pick;
    private readonly Button _follow;

    public LoupeView(SpriteStage stage)
    {
        _stage = stage;
        _glass = Ui.Id(new Glass(stage, this) { ClipToBounds = true }, "LoupeGlass");
        RenderOptions.SetBitmapScalingMode(_glass, BitmapScalingMode.NearestNeighbor);
        _pick = Ui.Check("Loupe_Pick", false, on => stage.BoxDrawn = on ? box => Look(new(box.Left, box.Top, box.Right - box.Left, box.Bottom - box.Top)) : null, "Loupe_PickNote");
        _follow = Ui.Button("Loupe_Follow", () => Look(null));
        var bar = Ui.Wrap(Ui.Mark("−", "Loupe_Less", () => Step(-1)), _power, Ui.Mark("＋", "Loupe_More", () => Step(1)), _pick, _follow);
        bar.Margin = new Thickness(6, 6, 0, 0);
        SetDock(bar, Dock.Top);
        Ui.Fill(this, bar, _glass);
        stage.Seen += _glass.InvalidateVisual;
        _glass.MouseWheel += (_, e) => { Step(e.Delta > 0 ? 1 : -1); e.Handled = true; };
        Show();
    }

    /// <summary>絵の1点を、何点で見せるか。</summary>
    public double Power { get; private set; } = 8;
    /// <summary>決めた範囲。軸から数える。null ならマウスを追う。</summary>
    public Rect? Range { get; private set; }

    private void Look(Rect? range)
    {
        Range = _stage.Marked = range;
        _pick.IsChecked = false;
        if (range is { } r && _glass.ActualWidth > 0 && _glass.ActualHeight > 0) Power = Math.Clamp(Math.Min(_glass.ActualWidth / r.Width, _glass.ActualHeight / r.Height), .25, Powers[^1]);
        Show();
        _stage.InvalidateVisual();
    }

    private void Step(int way)
    {
        Power = way > 0 ? Powers.FirstOrDefault(p => p > Power + .001, Powers[^1]) : Powers.LastOrDefault(p => p < Power - .001, Math.Min(Power, Powers[0]));
        Show();
    }

    private void Show()
    {
        _power.Text = $"{Power * 100:0}%";
        _follow.IsEnabled = Range is not null;
        _glass.InvalidateVisual();
    }
}
