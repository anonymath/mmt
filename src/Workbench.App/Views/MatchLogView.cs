using System.Windows;
using System.Windows.Controls;

namespace Workbench.App.Views;

/// <summary>対戦履歴の欄。一番下を見ている時だけ、新しい行を追って動く。</summary>
public sealed class MatchLogView : ListBox
{
    public MatchLogView(MatchLog log)
    {
        SetResourceReference(StyleProperty, typeof(ListBox));
        BorderThickness = new Thickness();
        ItemsSource = log.Items;
        // 行は種類と値で持っているので、言語が変わったら文を作り直す。
        Loc.Current.PropertyChanged += (_, _) => Items.Refresh();
        AddHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler((_, e) =>
        {
            if (e.ExtentHeightChange > 0 && e.VerticalOffset + e.ViewportHeight >= e.ExtentHeight - e.ExtentHeightChange - 1)
                ((ScrollViewer)e.OriginalSource).ScrollToEnd();
        }));
    }
}
