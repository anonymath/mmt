using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using Workbench.App.Sprites;
using Workbench.Formats;

namespace Workbench.App;

/// <summary>chars の中のキャラを、フォルダーごとにまとめた一覧。</summary>
public sealed class CharacterTree : DockPanel
{
    public sealed class Node(string name, string? path, Node? parent) : INotifyPropertyChanged
    {
        public event PropertyChangedEventHandler? PropertyChanged;
        /// <summary>chars から見たDEFの場所。フォルダーなら null。</summary>
        public string? Path => path;
        public Node? Parent => parent;
        public List<Node> Children { get; } = [];
        public bool IsOpen { get; set; }
        public bool IsRegistered { get; set; }
        /// <summary>一部だけにチェックがあれば null。</summary>
        public bool? IsChecked { get; private set; } = false;
        public IEnumerable<Node> Leaves => path is not null ? [this] : Children.SelectMany(c => c.Leaves);
        private int Depth => parent is null ? 0 : parent.Depth + 1;
        public Thickness Indent => new(Depth * 16, 0, 4, 0);
        public string Label => (path is not null ? "" : IsOpen ? "▼ " : "▶ ") + name;
        public string Detail => path is null ? Loc.Current.Format("Sel_Count", Leaves.Count()) : IsRegistered ? Loc.Current["Sel_Registered"] : "";
        public string Note => path ?? name;
        public override string ToString() => path ?? name;
        public void Notify() => PropertyChanged?.Invoke(this, new(null));

        public void Check(bool isOn)
        {
            void Down(Node node) { node.IsChecked = isOn; node.Notify(); foreach (var child in node.Children) Down(child); }
            Down(this);
            for (var up = parent; up is not null; up = up.Parent)
            {
                up.IsChecked = up.Children.TrueForAll(c => c.IsChecked == true) ? true : up.Children.TrueForAll(c => c.IsChecked == false) ? false : null;
                up.Notify();
            }
        }
    }

    public const string Dragged = "MMT character";
    private readonly ListBox _list = Ui.Id(new ListBox { BorderThickness = default, HorizontalContentAlignment = HorizontalAlignment.Stretch }, "SelectTree");
    private readonly TextBox _search = Ui.Id(new TextBox { Margin = new Thickness(0, 0, 0, 6) }, "SelectSearch");
    private readonly ObservableCollection<Node> _rows = [];
    private readonly bool _hasChecks;
    private List<Node> _roots = [];
    private HashSet<string> _registered = [];

    /// <param name="hasChecks">フォルダーごと選ぶチェックを付ける。なければ、名前で探せて、キャラを引いて出せる。</param>
    public CharacterTree(bool hasChecks)
    {
        _hasChecks = hasChecks;
        _search.SetBinding(TagProperty, Loc.Bind("Setup_Search"));
        _search.SetBinding(AutomationProperties.NameProperty, Loc.Bind("Setup_Search"));
        _search.TextChanged += (_, _) => Fill();
        SetDock(_search, Dock.Top);
        if (!hasChecks) Children.Add(_search);
        Children.Add(_list);
        VirtualizingPanel.SetScrollUnit(_list, ScrollUnit.Item);
        ScrollViewer.SetHorizontalScrollBarVisibility(_list, ScrollBarVisibility.Disabled);
        _list.ItemTemplate = Ui.Template(Row);
        var style = new Style(typeof(ListBoxItem), (Style)Application.Current.Resources["ListItem"]);
        style.Setters.Add(new Setter(ToolTipProperty, new Binding(nameof(Node.Note)) { Mode = BindingMode.OneWay }));
        style.Setters.Add(new Setter(AutomationProperties.NameProperty, new Binding(nameof(Node.Note)) { Mode = BindingMode.OneWay }));
        _list.ItemContainerStyle = style;
        _list.ItemsSource = _rows;
        Point? from = null;
        _list.PreviewMouseLeftButtonDown += (_, e) => from = NodeAt(e) is null ? null : e.GetPosition(this);
        _list.PreviewMouseMove += (_, e) =>
        {
            if (e.LeftButton != MouseButtonState.Pressed || from is not { } start || _hasChecks || _list.SelectedItem is not Node { Path: { } path }) return;
            var far = e.GetPosition(this) - start;
            if (Math.Abs(far.X) < SystemParameters.MinimumHorizontalDragDistance && Math.Abs(far.Y) < SystemParameters.MinimumVerticalDragDistance) return;
            from = null;
            DragDrop.DoDragDrop(_list, new DataObject(Dragged, path), DragDropEffects.Copy);
        };
        _list.PreviewMouseLeftButtonUp += (_, e) => { if (from is not null && NodeAt(e) is { Path: null } node) Toggle(node); from = null; };
        _list.MouseDoubleClick += (_, e) => { if (NodeAt(e) is { Path: { } path }) Chosen?.Invoke(path); };
        _list.PreviewKeyDown += (_, e) =>
        {
            if (_list.SelectedItem is not Node node) return;
            if (e.Key == Key.Enter && node.Path is { } path && Chosen is not null) Chosen(path);
            else if (e.Key == Key.Space && _hasChecks) Check(node);
            else if (node.Path is null && e.Key == (node.IsOpen ? Key.Left : Key.Right)) Toggle(node);
            else return;
            e.Handled = true;
        };
    }

    /// <summary>キャラを二度押ししたか、Enter を押した。</summary>
    public event Action<string>? Chosen;
    public event Action? Checked;

    public IEnumerable<string> CheckedPaths => _roots.SelectMany(r => r.Leaves).Where(n => n.IsChecked == true).Select(n => n.Path!);

    private static Node? NodeAt(RoutedEventArgs e) => (e.OriginalSource as FrameworkElement)?.DataContext as Node;

    private FrameworkElementFactory Row()
    {
        var row = new FrameworkElementFactory(typeof(DockPanel));
        row.SetValue(Panel.BackgroundProperty, Brushes.Transparent);
        row.SetBinding(MarginProperty, new Binding(nameof(Node.Indent)) { Mode = BindingMode.OneWay });
        var detail = Ui.TextCell(nameof(Node.Detail), brush: "SubFore");
        detail.SetValue(DockProperty, Dock.Right);
        row.AppendChild(detail);
        if (_hasChecks)
        {
            var check = new FrameworkElementFactory(typeof(CheckBox));
            check.SetBinding(System.Windows.Controls.Primitives.ToggleButton.IsCheckedProperty, new Binding(nameof(Node.IsChecked)) { Mode = BindingMode.OneWay });
            check.SetBinding(AutomationProperties.NameProperty, new Binding(nameof(Node.Note)) { Mode = BindingMode.OneWay });
            check.SetValue(FocusableProperty, false);
            check.SetValue(VerticalAlignmentProperty, VerticalAlignment.Center);
            check.SetValue(MarginProperty, new Thickness(0, 0, 4, 0));
            // 押しても自分では変えさせず、下のフォルダーまでまとめて変える。
            check.AddHandler(PreviewMouseLeftButtonDownEvent, new MouseButtonEventHandler((s, e) => { Check((Node)((FrameworkElement)s).DataContext); e.Handled = true; }));
            row.AppendChild(check);
        }
        row.AppendChild(Ui.TextCell(nameof(Node.Label)));
        return row;
    }

    private void Check(Node node) { node.Check(node.IsChecked != true); Checked?.Invoke(); }

    /// <param name="characters">chars から見たDEFの場所。</param>
    public void Load(IEnumerable<string> characters)
    {
        // 「その他/kfm/kfm.def」は、「その他」の中の「kfm」として見せる。
        var all = new Node(Loc.Current["Sel_All"], null, null) { IsOpen = true };
        var folders = new Dictionary<string, Node>(StringComparer.OrdinalIgnoreCase) { [""] = all };
        Node Folder(string path)
        {
            if (folders.TryGetValue(path, out var known)) return known;
            var cut = path.LastIndexOf('/');
            var parent = Folder(cut < 0 ? "" : path[..cut]);
            var made = new Node(path[(cut + 1)..], null, parent);
            parent.Children.Add(made);
            return folders[path] = made;
        }
        foreach (var path in characters)
        {
            var parts = path.Split('/');
            var file = parts[^1][..^4];
            var parent = Folder(string.Join('/', parts.SkipLast(2)));
            parent.Children.Add(new Node(parts.Length < 2 ? parts[0] : file.Equals(parts[^2], StringComparison.OrdinalIgnoreCase) ? parts[^2] : $"{parts[^2]} ({parts[^1]})", path, parent));
        }
        foreach (var folder in folders.Values) folder.Children.Sort((a, b) => a.Path is null != b.Path is null ? a.Path is null ? -1 : 1 : string.Compare(a.Label, b.Label, StringComparison.CurrentCultureIgnoreCase));
        _roots = [all];
        Mark(_registered);
    }

    /// <summary>登録してあるキャラの印を付け直す。</summary>
    public void Mark(HashSet<string> registered)
    {
        _registered = registered;
        foreach (var leaf in _roots.SelectMany(r => r.Leaves))
            if (registered.Contains(SelectFile.KeyOf(leaf.Path!)) is var isIn && isIn != leaf.IsRegistered) { leaf.IsRegistered = isIn; leaf.Notify(); }
        if (_rows.Count == 0) Fill();
    }

    private static IEnumerable<Node> Seen(Node node) => node.IsOpen ? node.Children.SelectMany(Seen).Prepend(node) : [node];

    private void Fill()
    {
        _rows.Clear();
        var word = _search.Text.Trim();
        foreach (var node in word.Length == 0 ? _roots.SelectMany(Seen) : _roots.SelectMany(r => r.Leaves).Where(n => n.Path!.Contains(word, StringComparison.CurrentCultureIgnoreCase))) _rows.Add(node);
    }

    private void Toggle(Node node)
    {
        var at = _rows.IndexOf(node);
        if (at < 0) return;
        if (node.IsOpen) for (var count = Seen(node).Count() - 1; count > 0; count--) _rows.RemoveAt(at + 1);
        node.IsOpen = !node.IsOpen;
        if (node.IsOpen) foreach (var inside in Seen(node).Skip(1)) _rows.Insert(++at, inside);
        node.Notify();
    }
}
