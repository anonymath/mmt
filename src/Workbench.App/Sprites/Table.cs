using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;

namespace Workbench.App.Sprites;

/// <param name="Head">見出しの言葉。</param>
/// <param name="Path">行の、見せる値の名前。</param>
/// <param name="Width">0 なら残りの幅。1つの表に1つだけ。</param>
/// <param name="Edit">その場で書き換えられる値なら、入力欄の名前。</param>
internal sealed record Column(string Head, string Path, double Width, string Brush = "Fore", string? Edit = null, bool IsLeft = false);

/// <summary>枠で区切った一覧。見出しと行を、同じ列から作る。</summary>
internal static class Table
{
    private static Brush Edge => (Brush)Application.Current.Resources["Line"];

    private static IEnumerable<(Column Column, Dock Side, Thickness Lines)> Arranged(Column[] columns)
    {
        var rest = Array.FindIndex(columns, c => c.Width == 0);
        foreach (var c in columns[..rest]) yield return (c, Dock.Left, new(0, 0, 1, 0));
        foreach (var c in columns[(rest + 1)..].Reverse()) yield return (c, Dock.Right, new(1, 0, 0, 0));
        yield return (columns[rest], Dock.Left, default);
    }

    /// <summary>一覧そのものが送られたか。中の入力欄も、同じ知らせを出す。</summary>
    private static bool IsOwn(ListBox list, ScrollChangedEventArgs e) => e.OriginalSource is ScrollViewer { TemplatedParent: var owner } && owner == list;

    /// <param name="list">見出しを上に付ける一覧。</param>
    public static Border Head(ListBox list, string id, Column[] columns)
    {
        var cells = new DockPanel();
        foreach (var (column, side, lines) in Arranged(columns))
        {
            var text = Ui.Text(column.Head);
            text.TextAlignment = TextAlignment.Center;
            // 言語や書体で長くなっても、列の幅に収める。
            var cell = new Border { BorderBrush = Edge, BorderThickness = lines, Padding = new Thickness(1, 2, 1, 2), Child = new Viewbox { StretchDirection = StretchDirection.DownOnly, Child = text } };
            if (column.Width > 0) AppFonts.Wide(cell, column.Width);
            DockPanel.SetDock(cell, side);
            cells.Children.Add(cell);
        }
        var head = Ui.Id(new Border { BorderBrush = Edge, BorderThickness = new Thickness(1), Child = cells }, id);
        // スクロールバーの分だけ、見出しを行の幅に合わせる。
        list.AddHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler((_, e) => { if (IsOwn(list, e)) head.Margin = new Thickness(1, 0, Math.Max(1, list.ActualWidth - e.ViewportWidth - 1), 0); }));
        return head;
    }

    /// <param name="below">最初の列の右で、ほかの列の下に出す値。</param>
    public static FrameworkElementFactory Row(Column[] columns, string? below = null)
    {
        // 行の余白の分を広げて、線を隣の行とつなぐ。
        var row = new FrameworkElementFactory(typeof(Border));
        row.SetValue(FrameworkElement.MarginProperty, new Thickness(-8, -3, -8, -3));
        row.SetValue(Border.BorderBrushProperty, Edge);
        row.SetValue(Border.BorderThicknessProperty, new Thickness(1, 0, 1, 1));
        var cells = new FrameworkElementFactory(typeof(DockPanel));
        row.AppendChild(cells);
        foreach (var (column, side, lines) in Arranged(columns))
        {
            var text = Ui.TextCell(column.Path, brush: column.Brush);
            text.SetValue(TextBlock.TextAlignmentProperty, column.IsLeft ? TextAlignment.Left : TextAlignment.Center);
            var cell = Cell(text, side, lines, column.IsLeft ? 4 : 1);
            if (column.Width > 0) cell.SetResourceReference(FrameworkElement.WidthProperty, AppFonts.Width(column.Width));
            if (column.Edit is not null)
            {
                cell.SetValue(FrameworkElement.TagProperty, column.Edit);
                cell.SetValue(FrameworkElement.CursorProperty, Cursors.IBeam);
            }
            cells.AppendChild(cell);
            if (below is null || column != columns[0]) continue;
            var note = Ui.TextCell(below, brush: "SubFore");
            note.SetValue(TextBlock.TextWrappingProperty, TextWrapping.Wrap);
            cells.AppendChild(Cell(note, Dock.Bottom, new(0, 1, 0, 0), 4));
        }
        return row;
    }

    private static FrameworkElementFactory Cell(FrameworkElementFactory text, Dock side, Thickness lines, double gap)
    {
        var cell = new FrameworkElementFactory(typeof(Border));
        cell.SetValue(DockPanel.DockProperty, side);
        cell.SetValue(Border.BorderBrushProperty, Edge);
        cell.SetValue(Border.BorderThicknessProperty, lines);
        cell.SetValue(Border.PaddingProperty, new Thickness(gap, 2, gap, 2));
        cell.SetValue(Border.BackgroundProperty, Brushes.Transparent); // 字のない所も押せるように
        cell.AppendChild(text);
        return cell;
    }

    /// <summary>もう選んである行の値を押すと、edit を呼ぶ。行と、入力欄の名前を渡す。</summary>
    public static void OnEdit(ListBox list, Action<object, string> edit)
    {
        (object Row, string Name)? pressed = null;
        (object Row, string Name)? At(MouseEventArgs e)
        {
            string? name = null;
            for (var at = e.OriginalSource as DependencyObject; at is Visual && at != list; at = VisualTreeHelper.GetParent(at))
            {
                if (at is FrameworkElement { Tag: string tag } and Border) name = tag;
                if (at is ListBoxItem { IsSelected: true } row && name is not null) return (row.DataContext, name);
            }
            return null;
        }
        list.PreviewMouseLeftButtonDown += (_, e) => pressed = Keyboard.Modifiers == ModifierKeys.None ? At(e) : null;
        list.PreviewMouseLeftButtonUp += (_, e) =>
        {
            if (pressed is { } cell && At(e) == cell) edit(cell.Row, cell.Name);
            pressed = null;
        };
    }

    /// <summary>行の値の所に、入力欄を出す。Enter か、ほかの所を押すと決まり、Esc でやめる。</summary>
    public static void Edit(ListBox list, object row, string name, string text, Action<string> entered, string? note = null)
    {
        list.ScrollIntoView(row);
        list.UpdateLayout();
        if (list.ItemContainerGenerator.ContainerFromItem(row) is not ListBoxItem item || Find(item, name) is not { } cell || AdornerLayer.GetAdornerLayer(cell) is not { } layer) return;
        var box = new CellBox(cell, text);
        if (note is not null) box.Box.SetBinding(FrameworkElement.ToolTipProperty, Loc.Bind(note));
        AutomationProperties.SetAutomationId(box.Box, name);
        var isOpen = true;
        void Close(bool isKept)
        {
            if (!isOpen) return;
            isOpen = false;
            list.RemoveHandler(ScrollViewer.ScrollChangedEvent, (ScrollChangedEventHandler)OnScroll);
            var typed = box.Box.Text.Trim();
            var hadFocus = box.Box.IsKeyboardFocused;
            layer.Remove(box);
            if (isKept && typed != text) entered(typed);
            // 一覧を作り直した後に、続けて矢印のキーで動けるようにする。
            if (hadFocus) list.Dispatcher.BeginInvoke(() => { if (Keyboard.FocusedElement is not TextBox) (list.ItemContainerGenerator.ContainerFromItem(list.SelectedItem) as UIElement ?? list).Focus(); });
        }
        // 行の入れ物は使い回されるので、送った時は閉じる。
        void OnScroll(object sender, ScrollChangedEventArgs e) { if (e.VerticalChange != 0 && IsOwn(list, e)) Close(true); }
        list.AddHandler(ScrollViewer.ScrollChangedEvent, (ScrollChangedEventHandler)OnScroll);
        box.Box.LostKeyboardFocus += (_, _) => Close(true);
        box.Box.PreviewKeyDown += (_, e) =>
        {
            if (e.Key is not (Key.Enter or Key.Escape)) return;
            Close(e.Key == Key.Enter);
            e.Handled = true;
        };
        layer.Add(box);
        box.UpdateLayout();
        box.Box.Focus();
        box.Box.SelectAll();
    }

    private static Border? Find(DependencyObject root, string name)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if ((child is Border { Tag: string tag } cell && tag == name ? cell : Find(child, name)) is { } found) return found;
        }
        return null;
    }

    /// <summary>値の上に重ねる入力欄。行の中身は変えないので、行が作り直されても残らない。</summary>
    private sealed class CellBox : Adorner
    {
        public TextBox Box { get; }

        public CellBox(FrameworkElement cell, string text) : base(cell)
        {
            Box = new TextBox { Text = text };
            AddVisualChild(Box);
            AddLogicalChild(Box);
        }

        protected override int VisualChildrenCount => 1;
        protected override Visual GetVisualChild(int index) => Box;
        protected override Size MeasureOverride(Size available)
        {
            Box.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            // 狭い列でも、打った数字が見えるようにする。
            return new(Math.Max(AdornedElement.RenderSize.Width, 56 * AppFonts.Scale), Math.Max(AdornedElement.RenderSize.Height, Box.DesiredSize.Height));
        }
        protected override Size ArrangeOverride(Size size) { Box.Arrange(new Rect(size)); return size; }
    }
}
