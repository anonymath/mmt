using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using Workbench.App.Sprites;

namespace Workbench.App;

/// <summary>ライトとダークを選び、色を1つずつ変える欄。選ぶとすぐに、開いている画面にも反映する。</summary>
internal static class ColorsView
{
    internal const string Sample = """
        [State 200, 1] ; comment
        type = HitDef
        trigger1 = Time = 3 && command = "x"
        damage = 25, 0
        """;

    /// <param name="settings">AppColors が今使っているもの。</param>
    public static FrameworkElement Make(AppSettings settings)
    {
        var name = "";
        var picker = Ui.Id(new ColorPicker { Margin = new Thickness(0, 0, 0, 8) }, "ColorPick");
        var code = Ui.Id(AppFonts.Wide(new TextBox(), 90), "ColorCode");
        var list = Ui.Id(new ListBox { Width = 290, Margin = new Thickness(0, 0, 14, 0) }, "ColorList");
        VirtualizingPanel.SetIsVirtualizing(list, false);
        void ShowOne()
        {
            var color = AppColors.Of(name);
            picker.Show((color.R, color.G, color.B));
            // 打っている途中の文字は、同じ色なら書き直さない。
            if (AppColors.Parse(code.Text) != AppColors.Code(name)) code.Text = AppColors.Code(name);
        }
        void Set(string? value) { AppColors.Set(name, value); ShowOne(); }
        foreach (var (group, items) in AppColors.Groups.Where(g => g.Group.Length > 0))
        {
            var title = Ui.Section(group);
            title.Foreground = AppColors.Brush("Fore");
            list.Items.Add(new ListBoxItem { Content = title, IsEnabled = false, ToolTip = null });
            foreach (var (key, _, _) in items)
            {
                var swatch = new Border { Width = 26, Height = 14, BorderThickness = new Thickness(1), Background = AppColors.Brush(key), BorderBrush = AppColors.Brush("SubFore"), Margin = new Thickness(6, 0, 10, 0) };
                var text = new TextBlock();
                text.SetBinding(TextBlock.TextProperty, Loc.Bind("Color_" + key));
                var row = Ui.Id(new ListBoxItem { Content = Ui.Fill(new StackPanel { Orientation = Orientation.Horizontal }, swatch, text), Tag = key, ToolTip = null }, "Color_" + key);
                row.SetBinding(System.Windows.Automation.AutomationProperties.NameProperty, Loc.Bind("Color_" + key));
                list.Items.Add(row);
            }
        }
        list.SelectionChanged += (_, _) => { if (list.SelectedItem is ListBoxItem { Tag: string key }) { name = key; ShowOne(); } };
        picker.Picked += c => Set($"#{c.R:x2}{c.G:x2}{c.B:x2}");
        code.TextChanged += (_, _) => { if (AppColors.Parse(code.Text) is { } typed && typed != AppColors.Code(name)) Set(typed); };
        code.LostKeyboardFocus += (_, _) => ShowOne();
        var editor = Views.DefView.NewEditor("ColorSample");
        (editor.Text, editor.IsReadOnly, editor.Height) = (Sample, true, 100);
        var note = Ui.Plain();
        note.SetBinding(TextBlock.TextProperty, Loc.Bind("Color_Note"));
        note.Margin = new Thickness(0, 10, 0, 0);
        var button = Ui.Lead(Ui.Id(new Button { HorizontalAlignment = HorizontalAlignment.Left }, "ColorMainSample"));
        button.SetBinding(ContentControl.ContentProperty, Loc.Bind("Color_MainSample"));
        var right = Ui.Stack(picker, Ui.Field("Color_Code16", code), Ui.Wrap(Ui.Button("Color_Reset", () => Set(null)), Ui.Button("Color_ResetAll", () =>
        {
            foreach (var (key, _, _) in AppColors.Groups.SelectMany(g => g.Items)) AppColors.Set(key, null);
            ShowOne();
        })), Ui.Section("Color_Sample"), editor, note);
        button.Margin = new Thickness(0, 0, 0, 8);
        right.Children.Insert(right.Children.IndexOf(editor), button);

        RadioButton Mode(string key, bool isLight)
        {
            var mode = Ui.Id(new RadioButton { GroupName = "theme", IsChecked = settings.IsLight == isLight }, key);
            mode.SetBinding(ContentControl.ContentProperty, Loc.Bind(key));
            mode.Checked += (_, _) => { settings.IsLight = isLight; AppColors.Use(settings); ShowOne(); };
            return mode;
        }
        var modes = Ui.Field("Color_Mode", Mode("Theme_Dark", false), Mode("Theme_Light", true));
        modes.Margin = new Thickness(0, 0, 0, 10);
        DockPanel.SetDock(modes, Dock.Top);
        DockPanel.SetDock(list, Dock.Left);
        list.SelectedIndex = 1;
        return Ui.Fill(new DockPanel(), modes, list, right);
    }
}
