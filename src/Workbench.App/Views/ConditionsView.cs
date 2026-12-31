using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Workbench.App.Sprites;
using Workbench.Debug;

namespace Workbench.App.Views;

/// <summary>試合を止める条件の一覧と、足す欄。どの画面に出しても、同じ条件を見せる。</summary>
public sealed class ConditionsView : UserControl
{
    private readonly MatchHost _match;
    private readonly AppSettings _settings;
    private readonly Action _save;
    private readonly StackPanel _list = new() { Margin = new Thickness(0, 0, 0, 8) };
    private readonly ComboBox _target = Ui.Id(new ComboBox { ItemsSource = Enum.GetValues<ConditionTarget>(), SelectedIndex = 0, Margin = Ui.Gap }, "CondTarget");
    private readonly ComboBox _operator = Ui.Id(new ComboBox { ItemsSource = StopCondition.Operators, SelectedIndex = 0, Margin = Ui.Gap }, "CondOperator");
    private readonly ComboBox _trigger = TriggerBox("CondTrigger");
    private readonly TextBox _id = Ui.Id(new TextBox { Tag = "id", IsEnabled = false, Margin = new Thickness(0, 0, 0, 6) }, "CondId"), _value = Ui.Id(new TextBox { Margin = new Thickness(0, 0, 0, 6) }, "CondValue");
    private readonly TextBlock _problem = new() { TextWrapping = TextWrapping.Wrap };

    public ConditionsView(MatchHost match, AppSettings settings, Action save)
    {
        (_match, _settings, _save) = (match, settings, save);
        _problem.Foreground = (Brush)FindResource("Red");
        _trigger.Text = "stateno";
        _target.SelectionChanged += (_, _) => _id.IsEnabled = _target.SelectedItem is ConditionTarget.Helper or ConditionTarget.PlayerId;
        var form = new Grid();
        form.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        form.ColumnDefinitions.Add(new());
        form.ColumnDefinitions.Add(new() { Width = new GridLength(110) });
        void Row(string key, UIElement field, UIElement? second)
        {
            var row = form.RowDefinitions.Count;
            form.RowDefinitions.Add(new() { Height = GridLength.Auto });
            void Put(UIElement e, int column) { Grid.SetRow(e, row); Grid.SetColumn(e, column); form.Children.Add(e); }
            Put(Ui.Text(key, "FieldName"), 0);
            Put(field, 1);
            if (second is null) Grid.SetColumnSpan(field, 2); else Put(second, 2);
        }
        Row("Cond_Target", _target, _id);
        Row("Cond_Trigger", _trigger, null);
        Row("Cond_Compare", _operator, _value);
        var add = Ui.Lead(Ui.Button("Cond_Add", Add));
        add.HorizontalAlignment = HorizontalAlignment.Left;
        var note = Ui.Text("Cond_Note");
        note.TextWrapping = TextWrapping.Wrap;
        Content = Ui.Scroll(Ui.Stack(_list, form, add, _problem, note));
        match.ConditionsChanged += ShowList;
        Loc.Current.PropertyChanged += (_, _) => ShowList();
        ShowList();
    }

    /// <summary>値の名前を、一覧から選ぶか、自分で打つ欄。</summary>
    internal static ComboBox TriggerBox(string id) => Ui.Id(new ComboBox
    {
        IsEditable = true, ItemsSource = TriggerNames.Value, MaxDropDownHeight = 320, Margin = new Thickness(0, 0, 0, 6),
    }, id);

    private static readonly Lazy<string[]> TriggerNames = new(() => [StopCondition.Command, .. EntityValue.Names]);

    private void Add()
    {
        var target = (ConditionTarget)_target.SelectedItem;
        var id = 0;
        var typed = _trigger.Text.Trim();
        var name = typed.Equals(StopCondition.Command, StringComparison.OrdinalIgnoreCase) ? StopCondition.Command : EntityValue.Normalize(typed);
        if (name is null) { _problem.Text = Loc.Current.Format("Cond_BadName", typed); return; }
        var condition = new StopCondition(true, target, 0, name, (string)_operator.SelectedItem, _value.Text.Trim().Trim('"'));
        if (!condition.IsValid || _id.IsEnabled && !int.TryParse(_id.Text, out id)) { _problem.Text = Loc.Current["Cond_Bad"]; return; }
        _settings.Conditions.Add(condition with { Id = id });
        Apply();
    }

    private void Apply()
    {
        _match.SetConditions(_settings.Conditions.Where(c => c.Enabled));
        _save();
    }

    private void ShowList()
    {
        _problem.Text = "";
        _list.Children.Clear();
        if (_settings.Conditions.Count == 0) _list.Children.Add(new TextBlock { Text = Loc.Current["Cond_None"], Style = (Style)FindResource("Sub"), TextWrapping = TextWrapping.Wrap });
        for (var i = 0; i < _settings.Conditions.Count; i++)
        {
            var index = i;
            var condition = _settings.Conditions[i];
            var row = new DockPanel { Margin = new Thickness(0, 3, 0, 3) };
            var remove = new Button { Content = Loc.Current["Cond_Remove"], Margin = new Thickness(6, 0, 0, 0) };
            remove.Click += (_, _) => { _settings.Conditions.RemoveAt(index); Apply(); };
            var use = new CheckBox { Content = new TextBlock { Text = condition.ToString(), TextTrimming = TextTrimming.CharacterEllipsis }, IsChecked = condition.Enabled, ToolTip = condition.ToString() };
            void Switch(object sender, RoutedEventArgs e) { _settings.Conditions[index] = condition with { Enabled = use.IsChecked == true }; Apply(); }
            use.Checked += Switch;
            use.Unchecked += Switch;
            DockPanel.SetDock(remove, Dock.Right);
            row.Children.Add(remove);
            row.Children.Add(use);
            _list.Children.Add(row);
        }
    }
}
