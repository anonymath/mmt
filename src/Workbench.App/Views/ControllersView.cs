using System.Windows;
using System.Windows.Controls;
using Workbench.Formats;

namespace Workbench.App.Views;

/// <summary>コントローラーの一覧。押すと、必要な項目をそろえた形で編集欄に入る。</summary>
public sealed class ControllersView : DockPanel
{
    private readonly ListBox _list = new() { BorderThickness = new Thickness(0), Background = System.Windows.Media.Brushes.Transparent };
    private readonly TextBox _filter = new() { Margin = new Thickness(6) };

    public ControllersView(CodeArea view)
    {
        _filter.SetBinding(TagProperty, Loc.Bind("States_Filter"));
        SetDock(_filter, Dock.Top);
        Children.Add(_filter);
        Children.Add(_list);
        System.Windows.Automation.AutomationProperties.SetAutomationId(_list, "ControllerList");
        _filter.TextChanged += (_, _) => Show();
        Loc.Current.PropertyChanged += (_, _) => Show();
        Words.Changed += Show;
        _list.PreviewMouseLeftButtonUp += (_, e) => { if (e.OriginalSource is FrameworkElement { DataContext: Word word }) view.Active.Insert(word); };
        _list.KeyDown += (_, e) => { if (e.Key == System.Windows.Input.Key.Enter && _list.SelectedItem is Word word) view.Active.Insert(word); };
        _list.DisplayMemberPath = nameof(Word.Name);
        Show();
    }

    private void Show()
    {
        var (word, language) = (_filter.Text.Trim(), Loc.Current.Language);
        var style = new Style(typeof(ListBoxItem), (Style)Application.Current.Resources["ListItem"]);
        style.Setters.Add(new Setter(ToolTipProperty, new System.Windows.Data.Binding(language switch { "ja" => nameof(Word.Japanese), "zh-Hans" => nameof(Word.Chinese), _ => nameof(Word.English) })));
        _list.ItemContainerStyle = style;
        // 名前だけでなく、説明の言葉でも探せる。
        _list.ItemsSource = Words.Current.Controllers.Values.Where(w => w.Name.Contains(word, StringComparison.OrdinalIgnoreCase) || w.Text(language).Contains(word, StringComparison.OrdinalIgnoreCase)).OrderBy(w => w.Name).ToList();
    }
}
