using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;

namespace Workbench.App.Sprites;

/// <summary>文字が言語に合わせて変わる部品を、短く書くためのもの。</summary>
internal static class Ui
{
    private static object Resource(string key) => Application.Current.Resources[key];
    /// <summary>画面に出ているか。窓が最小化されていると、IsVisible は真のままになる。</summary>
    public static bool IsSeen(this FrameworkElement view) => view.IsVisible && Window.GetWindow(view) is { WindowState: not WindowState.Minimized };

    public static readonly Thickness Gap = new(0, 0, 6, 6);

    /// <param name="key">文字列の名前。操作の自動確認にも、この名前を使う。</param>
    public static Button Button(string key, Action press, string? note = null)
    {
        var button = new Button { Margin = Gap };
        button.SetBinding(ContentControl.ContentProperty, Loc.Bind(key));
        if (note is not null) button.SetBinding(FrameworkElement.ToolTipProperty, Loc.Bind(note));
        AutomationProperties.SetAutomationId(button, key);
        button.Click += (_, _) => press();
        return button;
    }

    /// <summary>その欄の主な操作 (追加、再生など) のボタンに、強調色を付ける。</summary>
    public static Button Lead(Button button) { button.Style = (Style)Resource("Main"); return button; }

    /// <summary>記号だけのボタン。</summary>
    public static Button Mark(string mark, string key, Action press)
    {
        var button = Button(key, press, key);
        button.ClearValue(ContentControl.ContentProperty);
        button.Content = mark;
        button.Padding = new Thickness(8, 2, 8, 2);
        button.SetBinding(AutomationProperties.NameProperty, Loc.Bind(key));
        return button;
    }

    public static CheckBox Check(string key, bool isOn, Action<bool> changed, string? note = null)
    {
        var check = new CheckBox { IsChecked = isOn, Margin = new Thickness(0, 0, 12, 6), VerticalAlignment = VerticalAlignment.Center };
        check.SetBinding(ContentControl.ContentProperty, Loc.Bind(key));
        if (note is not null) check.SetBinding(FrameworkElement.ToolTipProperty, Loc.Bind(note));
        AutomationProperties.SetAutomationId(check, key);
        check.Checked += (_, _) => changed(true);
        check.Unchecked += (_, _) => changed(false);
        return check;
    }

    public static TextBlock Text(string key, string style = "Sub")
    {
        var text = new TextBlock { Style = (Style)Resource(style), VerticalAlignment = VerticalAlignment.Center };
        text.SetBinding(TextBlock.TextProperty, Loc.Bind(key));
        return text;
    }

    public static TextBlock Plain(string id = "")
    {
        var text = new TextBlock { Style = (Style)Resource("Sub"), VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 6) };
        if (id.Length > 0) AutomationProperties.SetAutomationId(text, id);
        return text;
    }

    public static TextBlock Section(string key)
    {
        var text = Text(key, "Section");
        text.Margin = new Thickness(0, 8, 0, 6);
        return text;
    }

    public static WrapPanel Wrap(params UIElement[] items) => Fill(new WrapPanel(), items);
    public static StackPanel Stack(params UIElement[] items) => Fill(new StackPanel(), items);

    public static T Fill<T>(T panel, params UIElement[] items) where T : Panel
    {
        foreach (var item in items) panel.Children.Add(item);
        return panel;
    }

    /// <summary>名前と欄。</summary>
    public static StackPanel Field(string key, params UIElement[] items)
    {
        var name = Text(key);
        name.Margin = new Thickness(0, 0, 6, 0);
        var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 12, 6) };
        row.Children.Add(name);
        foreach (var item in items) row.Children.Add(item);
        return row;
    }

    public static T Id<T>(T element, string id) where T : DependencyObject
    {
        AutomationProperties.SetAutomationId(element, id);
        return element;
    }

    public static ComboBox Combo(string id, IEnumerable<string> keys, int selected, Action<int>? changed = null)
    {
        var combo = Id(new ComboBox { Margin = Gap, VerticalAlignment = VerticalAlignment.Center }, id);
        foreach (var key in keys)
        {
            var item = new ComboBoxItem();
            item.SetBinding(ContentControl.ContentProperty, Loc.Bind(key));
            combo.Items.Add(item);
        }
        combo.SelectedIndex = selected;
        combo.SelectionChanged += (_, _) => { if (combo.SelectedIndex >= 0) changed?.Invoke(combo.SelectedIndex); };
        return combo;
    }

    public static MenuItem Item(string key, Action press, string shortcut = "", string? note = null)
    {
        var item = new MenuItem { InputGestureText = shortcut };
        item.SetBinding(HeaderedItemsControl.HeaderProperty, Loc.Bind(key));
        if (note is not null) item.SetBinding(FrameworkElement.ToolTipProperty, Loc.Bind(note));
        item.Click += (_, _) => press();
        return item;
    }

    public static ScrollViewer Scroll(UIElement content) => new() { Content = content, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Focusable = false };

    /// <summary>設定や点検に使う、小さな窓。</summary>
    /// <param name="ok">決定のボタン。閉じてよければ true を返す。</param>
    public static Window Dialog(string title, UIElement body, string? okKey, Func<bool>? ok, double width, double height, FrameworkElement owner, string closeKey = "Settings_Close")
    {
        var window = new Window { Style = (Style)Resource("DarkWindow"), Width = width * AppFonts.Scale, Height = height * AppFonts.Scale, MaxHeight = SystemParameters.WorkArea.Height, WindowStartupLocation = WindowStartupLocation.CenterOwner, ShowInTaskbar = false, Owner = Window.GetWindow(owner) ?? Application.Current.MainWindow };
        window.SetBinding(Window.TitleProperty, Loc.Bind(title));
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
        if (okKey is not null)
        {
            var button = Lead(Button(okKey, () => { if (ok!()) window.Close(); }));
            button.IsDefault = true;
            button.Margin = new Thickness(0, 0, 6, 0);
            Id(button, "DialogOk");
            buttons.Children.Add(button);
        }
        var close = Button(closeKey, window.Close);
        close.IsCancel = true;
        close.Margin = default;
        buttons.Children.Add(close);
        var panel = new DockPanel { Margin = new Thickness(14) };
        DockPanel.SetDock(buttons, Dock.Bottom);
        window.Content = Fill(panel, buttons, body);
        return window;
    }

    /// <summary>言葉で作る一覧の行。</summary>
    public static DataTemplate Template(Func<FrameworkElementFactory> build) { var template = new DataTemplate { VisualTree = build() }; template.Seal(); return template; }

    public static FrameworkElementFactory TextCell(string path, double width = double.NaN, string? brush = null, bool isBold = false)
    {
        var text = new FrameworkElementFactory(typeof(TextBlock));
        text.SetBinding(TextBlock.TextProperty, new Binding(path) { Mode = BindingMode.OneWay });
        text.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        text.SetValue(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis);
        if (!double.IsNaN(width)) text.SetResourceReference(FrameworkElement.WidthProperty, AppFonts.Width(width));
        if (brush is not null) text.SetValue(TextBlock.ForegroundProperty, Resource(brush));
        if (isBold) text.SetValue(TextBlock.FontWeightProperty, FontWeights.SemiBold);
        return text;
    }

    public static FrameworkElementFactory PictureCell(string path, double size)
    {
        var picture = new FrameworkElementFactory(typeof(Image));
        picture.SetBinding(Image.SourceProperty, new Binding(path) { Mode = BindingMode.OneWay });
        picture.SetValue(FrameworkElement.WidthProperty, size);
        picture.SetValue(FrameworkElement.HeightProperty, size);
        picture.SetValue(Image.StretchDirectionProperty, StretchDirection.DownOnly);
        picture.SetValue(FrameworkElement.MarginProperty, new Thickness(0, 0, 8, 0));
        return picture;
    }
}
