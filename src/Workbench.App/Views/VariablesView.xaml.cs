using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Workbench.App.Sprites;
using Workbench.Debug;

namespace Workbench.App.Views;

/// <summary>選んだ相手の全部の値。前のフレームから変わった値に色を付ける。</summary>
public partial class VariablesView : UserControl
{
    private const double MinCellWidth = 124;
    private static readonly Brush ChangedBack = AppColors.Brush("ChangedBack"), ChangedFore = AppColors.Brush("ChangedText"), ZeroFore = AppColors.Brush("Faint");

    private readonly MatchHost _match;
    private readonly MatchValues _values;
    private readonly Func<EntitySnapshot, string, string?> _nameOf;
    private readonly List<(Border Box, TextBlock Text)> _cells = [];
    private readonly AppSettings _settings;
    private readonly Action _save;
    private readonly ComboBox _add = ConditionsView.TriggerBox("WatchName");
    private readonly TextBlock _problem = new() { TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed };
    private readonly TextBlock _note = new() { TextWrapping = TextWrapping.Wrap };
    private string _filter = "all";

    /// <param name="nameOf">利用者が変数に付けた名前。なければ null。</param>
    public VariablesView(MatchHost match, MatchValues values, AppSettings settings, Action save, Func<EntitySnapshot, string, string?> nameOf)
    {
        (_match, _values, _settings, _save, _nameOf) = (match, values, settings, save, nameOf);
        InitializeComponent();
        _problem.Foreground = (Brush)FindResource("Red");
        _add.Text = "";
        var row = new DockPanel();
        var button = Ui.Lead(Ui.Button("Vars_WatchAdd", () => AddWatch(_add.Text)));
        DockPanel.SetDock(button, Dock.Right);
        _note.Style = (Style)FindResource("Sub");
        Ui.Fill(WatchForm, Ui.Fill(row, button, _add), _problem, _note);
        match.ConditionsChanged += () => { if (this.IsSeen()) Show(); };
        Loc.Current.PropertyChanged += (_, _) => Show();
        // 見えていない画面の分は作らない。
        _match.Changed += () => { if (this.IsSeen()) Show(); };
        IsVisibleChanged += (_, _) => { if (IsVisible) Show(); };
    }

    private void OnFilter(object sender, RoutedEventArgs e)
    {
        _filter = (string)((RadioButton)sender).Tag;
        if (Cells is not null) Show();
    }

    private void OnBinary(object sender, RoutedEventArgs e) => Show();

    private void Show()
    {
        var entity = _values.Selected;
        var watch = _filter == "watch";
        WatchForm.Visibility = watch ? Visibility.Visible : Visibility.Collapsed;
        _note.Text = Loc.Current[_settings.Watches.Count == 0 ? "Vars_WatchNone" : "Vars_WatchNote"];
        Empty.Text = watch || entity is not null ? "" : Loc.Current["Lists_NoMatch"];
        Who.Visibility = entity is null ? Visibility.Collapsed : Visibility.Visible;
        Who.Text = entity is null ? "" : MatchLog.Describe(entity);
        if (entity is null) { Fill(watch ? [.. _settings.Watches.Select(Missing)] : [], null); return; }
        Fill(Values(entity, _values.Snapshot!), MatchHost.Find(_values.Previous, entity.PlayerId) is { } old ? Values(old, _values.Previous!) : null);
    }

    private static EntityValue Missing(string name) => new(name, ValueGroup.System, 0, EntityValue.None);

    /// <summary>今の絞り込みに要る分だけを作る。</summary>
    private List<EntityValue> Values(EntitySnapshot e, GameSnapshot g) => _filter switch
    {
        "watch" => [.. _settings.Watches.Select(name => EntityValue.Find(name, e, g) ?? Missing(name))],
        "sys" => EntityValue.Of(e, g, ValueGroup.System),
        "hit" => EntityValue.Of(e, g, ValueGroup.HitVar),
        "command" => EntityValue.Of(e, g, ValueGroup.Command),
        "const" => EntityValue.Of(e, g, ValueGroup.Const),
        "var" => [.. EntityValue.Of(e, g, ValueGroup.Var), .. EntityValue.Of(e, g, ValueGroup.Map)],
        "fvar" => EntityValue.Of(e, g, ValueGroup.FVar),
        _ => EntityValue.Of(e, g),
    };

    private void AddWatch(string typed)
    {
        var name = EntityValue.Normalize(typed);
        _problem.Text = name is null ? Loc.Current.Format("Cond_BadName", typed.Trim()) : "";
        _problem.Visibility = name is null ? Visibility.Visible : Visibility.Collapsed;
        if (name is null) return;
        if (!_settings.Watches.Contains(name)) _settings.Watches.Add(name);
        SaveWatches();
    }

    private void SaveWatches()
    {
        _save();
        _match.SetConditions(_match.Conditions); // もう1つの画面にも伝える
    }

    private ContextMenu Menu(string name)
    {
        var menu = new ContextMenu();
        menu.Items.Add(Ui.Item(_settings.Watches.Contains(name) ? "Vars_WatchRemove" : "Vars_WatchAdd", () =>
        {
            if (!_settings.Watches.Remove(name)) _settings.Watches.Add(name);
            SaveWatches();
        }));
        return menu;
    }

    private void Fill(List<EntityValue> values, List<EntityValue>? before)
    {
        var used = 0;
        // 毎秒20回、100個以上の欄で使うので、先に引いておく。
        var (accent, line0, fore) = ((Brush)FindResource("Accent"), (Brush)FindResource("Line"), (Brush)FindResource("Fore"));
        // 欄の幅いっぱいに、同じ幅で並べる。
        var room = Cells.ActualWidth;
        var cell = room < MinCellWidth ? MinCellWidth : Math.Floor(room / Math.Floor(room / MinCellWidth)) - 1;
        for (var i = 0; i < values.Count; i++)
        {
            var v = values[i];
            // 毎フレーム必ず変わる時計は、変化には数えない。
            var changed = before is not null && i < before.Count && v.Name == before[i].Name && v != before[i] && v.Name is not ("gametime" or "roundtime" or "time" or "animtime");
            var zero = v.Text is null ? v.Number == 0 : v.Text == EntityValue.None;
            var show = _filter switch
            {
                "used" => !zero && v.Group != ValueGroup.Const, "changed" => changed, _ => true,
            };
            if (!show) continue;
            if (used == _cells.Count) Add();
            var (box, text) = _cells[used++];
            var binary = Binary.IsChecked == true && v.IsInteger && v.Text is null && v.Group == ValueGroup.Var;
            var line = $"{v.Name}={(binary ? Convert.ToString((int)v.Number, 2).PadLeft(8, '0') : v)}" + (v.Group is ValueGroup.Var or ValueGroup.FVar && _nameOf(_values.Selected!, v.Name) is { } given ? "  " + given : "");
            if (text.Text != line) { text.Text = line; box.ToolTip = line; }
            // 長い値は、2つ分か3つ分の幅を使う。
            var width = cell * Math.Clamp((int)Math.Ceiling((line.Length * 6.7 * (_settings.CodeText.Size - 2) / 12 + 14) / cell), 1, 3);
            if (box.Width != width) box.Width = width;
            box.Tag = v.Name;
            box.Cursor = _values.Replay is null ? null : Cursors.Hand;
            box.BorderBrush = _values.Replay?.Watched is { } w && w.Name == v.Name && w.PlayerId == _values.Selected?.PlayerId ? accent : line0;
            box.Background = changed ? ChangedBack : Brushes.Transparent;
            text.Foreground = changed ? ChangedFore : zero ? ZeroFore : fore;
            box.Visibility = Visibility.Visible;
        }
        for (var i = used; i < _cells.Count; i++) _cells[i].Box.Visibility = Visibility.Collapsed;
    }

    private void Add()
    {
        var text = new TextBlock { TextTrimming = TextTrimming.CharacterEllipsis };
        AppFonts.Code(text);
        text.SetResourceReference(TextBlock.FontSizeProperty, "CodeFontSmall");
        var box = new Border { Child = text, Padding = new Thickness(6, 3, 6, 3), BorderThickness = new Thickness(0, 0, 1, 1), BorderBrush = (Brush)FindResource("Line") };
        box.MouseLeftButtonDown += (_, _) => Watch((string)box.Tag);
        box.MouseRightButtonUp += (_, e) => { Menu((string)box.Tag).IsOpen = true; e.Handled = true; };
        Cells.Children.Add(box);
        _cells.Add((box, text));
    }

    /// <summary>再生中に押した変数を、時間軸のグラフにする。</summary>
    private async void Watch(string name)
    {
        if (_match is { Replay: { } player, Selected: { } entity }) await player.Watch(new WatchedValue(entity.PlayerId, name));
    }
}
