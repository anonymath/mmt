using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Threading;
using Workbench.Formats;

namespace Workbench.App.Sprites;

/// <summary>アニメの一覧。番号と名前で探せる。</summary>
public sealed class AnimListView : DockPanel
{
    private sealed record Row(AirAction Action, int Index)
    {
        public string Number => Action.Number.ToString();
        public string Name => Action.Name;
        public int Count => Action.Frames.Count;
        public string Length => Action.Length?.ToString() ?? "∞";
        public double Shade => Action.IsIgnored ? .5 : 1;
        public string Title => $"{Number} {Name}".TrimEnd();
        public override string ToString() => Title;
    }

    private readonly VisualContext _visual;
    private readonly SpriteListView.Rows _list = Ui.Id(new SpriteListView.Rows { SelectionMode = SelectionMode.Extended, BorderThickness = default, Background = System.Windows.Media.Brushes.Transparent, HorizontalContentAlignment = HorizontalAlignment.Stretch }, "AnimList");
    private readonly TextBox _filter = Ui.Id(new TextBox { Margin = new Thickness(0, 0, 0, 6) }, "AnimFilter");
    private static readonly Column[] Columns =
    [
        new("Air_Number", nameof(Row.Number), 54, Edit: "AnimNumber", IsLeft: true), new("Label", nameof(Row.Name), 0, Edit: "AnimLabel", IsLeft: true),
        new("Anims_Count", nameof(Row.Count), 40), new("Anims_Length", nameof(Row.Length), 50),
    ];
    private readonly TextBlock _problem = Ui.Plain("AnimProblem");
    private bool _isShowing;

    public AnimListView(VisualContext visual, AnimCommands commands)
    {
        (_visual, Margin) = (visual, new Thickness(6));
        _filter.SetBinding(TagProperty, Loc.Bind("Air_Filter"));
        // 隠れて見えないアニメを、選んだまま消したりしないようにする。
        _filter.TextChanged += (_, _) => { if (visual.Anims is { Chosen.Length: > 1 } anims) anims.Select(anims.Index); Fill(); };
        var tools = Ui.Wrap(Ui.Lead(Ui.Button("Air_Add", commands.Add, "Air_AddNote")), Ui.Button("Air_Duplicate", commands.Duplicate), Ui.Button("Air_Delete", commands.Delete),
            Ui.Button("Air_Gif", () => GifExport.Show(visual, this)), Ui.Button("Air_WhereUsed", WhereUsed), Ui.Button("Air_Sort", () => visual.Anims?.Sort(), "Air_SortNote"), Ui.Button("Air_Text", visual.ShowText));
        SetDock(_filter, Dock.Top);
        SetDock(_problem, Dock.Top);
        SetDock(tools, Dock.Bottom);
        tools.Margin = new Thickness(0, 6, 0, 0);
        var head = Table.Head(_list, "AnimsHead", Columns);
        SetDock(head, Dock.Top);
        Ui.Fill(this, _filter, _problem, tools, head, _list);
        ScrollViewer.SetHorizontalScrollBarVisibility(_list, ScrollBarVisibility.Disabled);
        _list.ItemTemplate = Ui.Template(() =>
        {
            var row = Table.Row(Columns);
            row.SetBinding(OpacityProperty, new Binding(nameof(Row.Shade)) { Mode = BindingMode.OneWay });
            return row;
        });
        var style = new Style(typeof(ListBoxItem), (Style)Application.Current.Resources["ListItem"]);
        style.Setters.Add(new Setter(Control.PaddingProperty, default(Thickness))); // 線を隣の行とつなぐ
        style.Setters.Add(new Setter(ToolTipProperty, new Binding(nameof(Row.Title))));
        style.Setters.Add(new Setter(System.Windows.Automation.AutomationProperties.NameProperty, new Binding(nameof(Row.Title))));
        _list.ItemContainerStyle = style;
        _list.SelectionChanged += (_, e) =>
        {
            if (_isShowing || visual.Anims is not { } anims) return;
            var chosen = _list.SelectedItems.Cast<Row>().Select(r => r.Index).ToList();
            if (chosen.Count == 0) { ShowSelection(); return; }
            anims.Select(_list.Newest(e) is Row now ? now.Index : chosen.Contains(anims.Index) ? anims.Index : chosen[^1], chosen);
        };
        Table.OnEdit(_list, (row, name) => Edit((Row)row, name));
        _list.PreviewKeyDown += (_, e) =>
        {
            if (e.OriginalSource is TextBox) return;
            Action? press = (Keyboard.Modifiers, e.Key) switch
            {
                (ModifierKeys.None, Key.F2) => () => EditNow("AnimLabel"), (ModifierKeys.None, Key.Delete) => commands.Delete, (ModifierKeys.Control, Key.X) => commands.Cut, (ModifierKeys.Control, Key.C) => commands.Copy,
                (ModifierKeys.Control, Key.V) => commands.Paste, (ModifierKeys.Control, Key.A) => SelectAll, _ => null,
            };
            if (press is null) return;
            press();
            e.Handled = true;
        };
        _list.ContextMenu = new ContextMenu();
        foreach (var item in new object[]
        {
            Ui.Item("Edit_Cut", commands.Cut, "Ctrl+X"), Ui.Item("Edit_Copy", commands.Copy, "Ctrl+C"), Ui.Item("Spr_Paste", commands.Paste, "Ctrl+V"), Ui.Item("Air_PasteOver", commands.PasteOver), Ui.Item("Air_Delete", commands.Delete, "Del"),
            new Separator(), Ui.Item("Label_Edit", () => EditNow("AnimLabel"), "F2"), Ui.Item("Air_Renumber", () => EditNow("AnimNumber")), Ui.Item("Spr_SelectAll", SelectAll, "Ctrl+A"),
            new Separator(), Ui.Item("Air_Add", commands.Add), Ui.Item("Air_Duplicate", commands.Duplicate), Ui.Item("Air_Tidy", commands.Tidy), Ui.Item("Air_Sort", () => visual.Anims?.Sort()),
            new Separator(), Ui.Item("Air_Gif", () => GifExport.Show(visual, this)), Ui.Item("Air_WhereUsed", WhereUsed), Ui.Item("Air_Text", visual.ShowText),
        }) _list.ContextMenu.Items.Add(item);
        visual.Switched += Fill;
        visual.AnimsChanged += Fill;
        visual.AnimSelected += ShowSelection;
        Loc.Current.PropertyChanged += (_, _) => Fill();
        Loaded += (_, _) => Dispatcher.BeginInvoke(DispatcherPriority.Background, ShowSelection);
        Fill();
    }

    private void Fill()
    {
        _problem.Text = _visual.Character is null ? Loc.Current["Visual_None"] : _visual.Character.AnimProblem?.ToString() ?? "";
        _problem.Visibility = _problem.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        var word = _filter.Text.Trim();
        _isShowing = true;
        _list.ItemsSource = (_visual.Anims?.Actions ?? []).Select((a, i) => new Row(a, i)).Where(r => word.Length == 0 || r.Title.Contains(word, StringComparison.OrdinalIgnoreCase)).ToList();
        _isShowing = false;
        ShowSelection();
    }

    private void ShowSelection()
    {
        _isShowing = true;
        var rows = _list.ItemsSource as List<Row> ?? [];
        var chosen = (_visual.Anims?.Chosen ?? []).ToHashSet();
        var wanted = rows.Where(r => chosen.Contains(r.Index)).ToList();
        if (!_list.SelectedItems.Cast<Row>().ToHashSet().SetEquals(wanted)) _list.Choose(wanted);
        if (rows.Find(r => r.Index == _visual.Anims?.Index) is { } now && !_list.IsMouseCaptureWithin) _list.ScrollIntoView(now);
        _isShowing = false;
    }

    /// <summary>メニューから開いた時は、メニューが閉じてから。先に出すと、閉じる時に入力欄から外れる。</summary>
    private void EditNow(string name) => Dispatcher.BeginInvoke(DispatcherPriority.Input, () =>
    {
        if ((_list.ItemsSource as List<Row>)?.Find(r => r.Index == _visual.Anims?.Index) is { } row) Edit(row, name);
    });

    private void Edit(Row row, string name)
    {
        if (_visual.Anims is not { File.IsReadOnly: false } anims) return;
        // 一覧を作り直すので、ほかの行を押して決めた時は、その行が選ばれた後にする。相手は今のうちに控える。
        var chosen = anims.Chosen;
        if (name == "AnimLabel") Table.Edit(_list, row, name, row.Name, label => Dispatcher.BeginInvoke(() => { if (!anims.Label(row.Index, label)) VisualContext.Say("Air_LabelBad", label); }), "Air_LabelNote");
        else Table.Edit(_list, row, name, row.Number, text => { if (int.TryParse(text, out var number)) Dispatcher.BeginInvoke(() => anims.Renumber((k, _) => number + k, chosen)); });
    }

    /// <summary>探している時は、見えているものだけ。</summary>
    private void SelectAll()
    {
        if (_visual.Anims is not { } anims || _list.ItemsSource is not List<Row> { Count: > 0 } rows) return;
        anims.Select(rows.Exists(r => r.Index == anims.Index) ? anims.Index : rows[0].Index, rows.Select(r => r.Index));
    }

    private void WhereUsed()
    {
        if (_visual.Anims?.Current is { } a) new ReferencesWindow(_visual.Code, ReferenceKind.Anim, a.Number.ToString(), () => _visual.Go("code")) { Owner = Window.GetWindow(this) }.Show();
    }
}
