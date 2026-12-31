using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Workbench.App.Sprites;
using Workbench.Formats;

namespace Workbench.App.Views;

/// <summary>開いているキャラの全部のステート。キャラを開いていない間は、開くためのボタンを出す。</summary>
public partial class StateListView : UserControl
{
    public sealed class Row(StateEntry entry) : INotifyPropertyChanged
    {
        private static readonly PropertyChangedEventArgs All = new(null);
        public event PropertyChangedEventHandler? PropertyChanged;
        public StateEntry Entry => entry;
        public int Number => entry.Number;
        public string Type => entry.Type.Length > 0 ? entry.Type[..1] : "";
        public string Name => entry.Name;
        public string Title => $"{entry.Number} {entry.Name}";
        public bool IsIgnored => entry.IsIgnored;
        public bool IsRunning { get; private set; }
        public bool IsChosenRunning { get; private set; }
        public string Tip => Title + "\n" + Loc.Current.Format("Err_Place", entry.File, entry.Line) + (entry.IsIgnored ? "\n" + Loc.Current["States_Ignored"] : "");

        public void SetRunning(bool running, bool chosen)
        {
            if (running == IsRunning && chosen == IsChosenRunning) return;
            (IsRunning, IsChosenRunning) = (running, chosen);
            PropertyChanged?.Invoke(this, All);
        }
    }

    private readonly CodeWorkspace _code;
    private readonly MatchHost _match;
    private readonly AppSettings _settings;
    private readonly CodeArea _view;
    private readonly Action _open;
    private List<Row> _rows = [];
    private CharacterMap? _map;
    private string _choices = "";
    private bool _isShowing;

    public StateListView(CodeWorkspace code, MatchHost match, AppSettings settings, CodeArea view, Action open)
    {
        InitializeComponent();
        (_code, _match, _settings, _view, _open) = (code, match, settings, view, open);
        code.Changed += Refresh;
        code.MapChanged += Refresh;
        view.CaretMoved += ShowCaret;
        List.ContextMenu = new ContextMenu { Items = { Ui.Id(Ui.Item("Code_FileWindow", () => { if (List.SelectedItem is Row row && PathOf(row) is { } path) _view.OpenWindow(_code.Current!, path); }), "Code_FileWindow") } };
        List.ContextMenuOpening += (_, e) => e.Handled = List.SelectedItem is null;
        match.Changed += () => { if (!this.IsSeen()) return; ShowRunning(); if (_code.Current is null) ShowChoices(); };
        IsVisibleChanged += (_, _) => { if (IsVisible) { Refresh(); ShowRunning(); } };
        Loc.Current.PropertyChanged += (_, _) => { _choices = ""; Refresh(); };
        Refresh();
    }

    private string? PathOf(Row row) => _map?.Files.Find(row.Entry.File) is { } path ? Path.GetFullPath(path) : null;

    /// <summary>行を引き出すと、そのステートのファイルだけのウインドウになる。</summary>
    public Docks Docks
    {
        set => value.LetDrag(List, at => at is FrameworkElement { DataContext: Row row } && PathOf(row) is { } path ? Docks.FileId(_code.Current!.DefPath, path) : null, this);
    }

    private void Refresh()
    {
        var isOpen = _code.Current is not null;
        Body.Visibility = isOpen ? Visibility.Visible : Visibility.Collapsed;
        Start.Visibility = isOpen ? Visibility.Collapsed : Visibility.Visible;
        if (!isOpen) ShowChoices();
        Reading.Visibility = _code.Map is null ? Visibility.Visible : Visibility.Collapsed;
        if (_map == _code.Map) return;
        _map = _code.Map;
        _rows = _map?.States.ConvertAll(s => new Row(s)) ?? [];
        ShowRows();
    }

    private void ShowRows()
    {
        var word = Filter.Text.Trim();
        _isShowing = true;
        List.ItemsSource = word.Length == 0 ? _rows : _rows.FindAll(r => r.Title.Contains(word, StringComparison.OrdinalIgnoreCase));
        _isShowing = false;
        ShowRunning();
        ShowCaret();
    }

    /// <summary>編集欄のカーソルがあるステートを選んだ状態にする。</summary>
    private void ShowCaret()
    {
        if (_isShowing || _map is null || List.ItemsSource is not List<Row> shown) return;
        var now = _view.Active.CaretState;
        if ((List.SelectedItem as Row)?.Entry == now) return;
        _isShowing = true;
        List.SelectedItem = shown.Find(r => r.Entry == now);
        if (List.SelectedItem is not null) List.ScrollIntoView(List.SelectedItem);
        _isShowing = false;
    }

    private void ShowRunning()
    {
        if (_map is null) return;
        var (all, selected) = RunningStates.Of(_match, _code, _code.Current);
        foreach (var row in _rows) row.SetRunning(!row.IsIgnored && all.Contains(row.Number), !row.IsIgnored && row.Number == selected);
    }

    private void ShowChoices()
    {
        var folder = _code.DataFolder is { } data ? Path.GetDirectoryName(Path.GetFullPath(data)) : null;
        // 今MUGENが読み込んでいるキャラと、最近開いたキャラ。
        var loaded = folder is null ? [] : _match.Characters.Select(c => (Path.GetFullPath(Path.Combine(folder, c.Def.Replace('/', '\\'))), c.Name)).Where(c => File.Exists(c.Item1)).DistinctBy(c => c.Item1).ToList();
        var recent = _settings.RecentCharacters.Where(r => !loaded.Exists(l => CodeWorkspace.Same(l.Item1, r)) && File.Exists(r)).ToList();
        var key = string.Join('|', loaded.Select(l => l.Item1).Append("").Concat(recent));
        if (key == _choices) return;
        _choices = key;
        Choices.Children.Clear();
        Add("States_InMatch", loaded.Select(l => (l.Item1, $"{l.Name}  {Path.GetFileName(l.Item1)}")));
        Add("States_Recent", recent.Select(r => (r, Path.GetFileName(Path.GetDirectoryName(r)) + "/" + Path.GetFileName(r))));
    }

    private void Add(string title, IEnumerable<(string Path, string Text)> items)
    {
        var list = items.ToList();
        if (list.Count == 0) return;
        Choices.Children.Add(new TextBlock { Text = Loc.Current[title], Style = (Style)FindResource("Sub"), Margin = new Thickness(0, 4, 0, 4) });
        foreach (var (path, text) in list)
        {
            var button = new Button { Content = new TextBlock { Text = text, TextTrimming = TextTrimming.CharacterEllipsis }, ToolTip = path, Margin = new Thickness(0, 0, 0, 4) };
            System.Windows.Automation.AutomationProperties.SetName(button, text);
            button.Click += (_, _) => _code.Open(path);
            Choices.Children.Add(button);
        }
    }

    private void Go()
    {
        if (List.SelectedItem is not Row row) return;
        _view.StopFollowing();
        _code.GoToNamed(row.Entry.File, row.Entry.Line, focus: false);
    }

    private void OnSelect(object sender, SelectionChangedEventArgs e) { if (!_isShowing) Go(); }

    /// <summary>もう選ばれているステートを押した時も、見出しへ戻る。</summary>
    private void OnClick(object sender, MouseButtonEventArgs e) { if (e.OriginalSource is FrameworkElement { DataContext: Row }) Go(); }
    private void OnFilter(object sender, TextChangedEventArgs e) => ShowRows();
    private void OnOpen(object sender, RoutedEventArgs e) => _open();
}
