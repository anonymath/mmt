using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Workbench.App.Sprites;
using Workbench.Debug;
using Workbench.Formats;

namespace Workbench.App.Views;

/// <summary>クイックVSの片側。タッグの時は、本人と相方を切り替えて同じ欄で決める。</summary>
public partial class PlayerView : UserControl
{
    private readonly int _side;
    private readonly PlayerSetup?[] _slots = new PlayerSetup?[2];
    private readonly RadioButton[] _choices;
    private readonly DispatcherTimer _pictureTimer;
    private List<string> _characters = [];
    private string? _chosen, _shown;
    private int _at;

    public PlayerView(int side)
    {
        InitializeComponent();
        _side = side;
        void Id(DependencyObject item, string name) => item.SetValue(System.Windows.Automation.AutomationProperties.AutomationIdProperty, $"P{side}{name}");
        Id(List, "List"); Id(Search, "Search"); Id(Life, "Life"); Id(Power, "Power"); Id(Colors, "Color"); Id(Control, "Control"); Id(Picture, "Picture");
        _choices = [.. Enumerable.Range(0, 2).Select(i =>
        {
            var choice = new RadioButton { Style = (Style)FindResource("ScreenButton"), GroupName = $"slot{side}", IsChecked = i == 0, HorizontalContentAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 0, 0, 3) };
            Id(choice, $"Slot{i}");
            choice.Checked += (_, _) => { if (_at != i) Switch(i); };
            Slots.Children.Add(choice);
            return choice;
        })];
        Colors.ItemsSource = Enumerable.Range(1, 12);
        Show(null);
        List.SelectionChanged += (_, _) =>
        {
            // まとめて選んでいる間と、右クリックでは、対戦に使うキャラは替えない。
            if (List.SelectedItems.Count == 1 && List.SelectedItem is string chosen && Mouse.RightButton != MouseButtonState.Pressed) _chosen = chosen;
            ShowNames();
            Repaint();
        };
        List.Moved += (moved, before) =>
        {
            var names = moved.ConvertAll(c => (string)c);
            Moved?.Invoke(names, before < List.Items.Count ? (string)List.Items[before] : null, List.Items.Count > 0 ? (string)List.Items[^1] : null);
            List.Choose(moved);
        };
        List.Removing += () => Removing?.Invoke(Picked);
        // 並ぶ前に送っても効かないので、大きさが決まってからもう一度送る。
        List.SizeChanged += (_, _) => ShowChosen();
        Colors.SelectionChanged += (_, _) => Repaint();
        // 一覧を続けて動かしている間は、大きなファイルを読まない。
        _pictureTimer = new DispatcherTimer(TimeSpan.FromMilliseconds(200), DispatcherPriority.Background, (_, _) => { _pictureTimer!.Stop(); ShowPicture(); }, Dispatcher) { IsEnabled = false };
        IsVisibleChanged += (_, _) => Repaint();
    }

    /// <summary>絵を探すMUGEN。</summary>
    public MugenInstall? Install { get; set; }

    public List<string> Characters
    {
        set
        {
            _characters = value;
            if (_chosen is not null && IsGone(_chosen)) _chosen = null;
            if (_slots[1 - _at] is { } other && IsGone(other.Character)) _slots[1 - _at] = null;
            OnSearch(this, null);
            ShowNames();
            Repaint();
        }
    }

    /// <summary>一覧から外しただけのキャラは、選んだままにする。</summary>
    private bool IsGone(string character) => !_characters.Contains(character) && !File.Exists(Path.Combine(Install?.Folder ?? "", "chars", character));

    public bool IsTag
    {
        set
        {
            if (!value) _choices[0].IsChecked = true;
            Slots.Visibility = value ? Visibility.Visible : Visibility.Collapsed;
            Side.Visibility = value ? Visibility.Collapsed : Visibility.Visible;
            ShowNames();
        }
    }

    /// <summary>一覧で選んである全部。</summary>
    public List<string> Picked => List.Chosen.ConvertAll(c => (string)c);
    public ContextMenu Menu { set => List.ContextMenu = value; }
    /// <summary>並べ替え。見えている一覧で、2つ目の前に入れる。2つ目が null なら、3つ目 (見えている最後) の後ろに入れる。</summary>
    public event Action<List<string>, string?, string?>? Moved;
    public event Action<List<string>>? Removing;

    /// <summary>キャラを選んでいなければ null。</summary>
    public PlayerSetup? Main { get => Get(0); set => Set(0, value); }
    public PlayerSetup? Partner { get => Get(1); set => Set(1, value); }

    private PlayerSetup? Get(int slot) => slot == _at ? Read() : _slots[slot];

    private void Set(int slot, PlayerSetup? setup)
    {
        _slots[slot] = setup;
        if (slot == _at) Show(setup);
        ShowNames();
    }

    private void Switch(int slot)
    {
        _slots[_at] = Read();
        _at = slot;
        Show(_slots[slot]);
    }

    private PlayerSetup? Read() => _chosen is null ? null : new PlayerSetup(_chosen, (int)Colors.SelectedItem, Control.SelectedIndex == 1, Number(Life), Number(Power));

    private void Show(PlayerSetup? setup)
    {
        _chosen = setup?.Character;
        Colors.SelectedItem = Math.Clamp(setup?.Color ?? 1, 1, 12);
        // 決めるまではAIにしておく。全員がAIなら、WATCHになる。
        Control.SelectedIndex = setup?.IsAi ?? true ? 1 : 0;
        Life.Text = $"{setup?.Life}";
        Power.Text = $"{setup?.Power}";
        OnSearch(this, null);
    }

    private void ShowNames()
    {
        for (var i = 0; i < 2; i++) _choices[i].Content = $"P{_side + i * 2}  {(i == _at ? _chosen : _slots[i]?.Character) ?? "-"}";
        Side.Text = $"P{_side}  {(_chosen is null ? "" : MatchSetups.Short(_chosen))}";
        Side.ToolTip = _chosen;
    }

    public bool NumbersAreValid => (Life.Text.Trim() == "" || Number(Life) >= 1) && (Power.Text.Trim() == "" || Number(Power) >= 0);

    private static int? Number(TextBox box) => int.TryParse(box.Text, out var n) ? n : null;

    private void OnSearch(object sender, TextChangedEventArgs? e)
    {
        var word = Search.Text.Trim();
        List.ItemsSource = _characters.Where(c => c.Contains(word, StringComparison.CurrentCultureIgnoreCase)).ToList();
        List.SelectedItem = _chosen;
        ShowChosen();
    }

    private void ShowChosen() { if (List.SelectedItem is not null) List.ScrollIntoView(List.SelectedItem); }

    private void Repaint()
    {
        if (_pictureTimer is null || !IsVisible) return;
        _pictureTimer.Stop();
        _pictureTimer.Start();
    }

    /// <summary>選んだカラーでの立ち絵。</summary>
    private async void ShowPicture()
    {
        if (Install is not { } install) return;
        var (character, color) = (_chosen, (int)Colors.SelectedItem);
        var key = $"{character}|{color}";
        if (key == _shown) return;
        (_shown, Picture.Source) = (key, null);
        if (character is null) return;
        var picture = await Task.Run(() => Load(install, character, color));
        if (_shown == key) Picture.Source = picture;
    }

    /// <param name="isSmall">キャラセレクトに並ぶ、小さい絵。自分の色があれば、その色で出す。</param>
    internal static BitmapSource? Load(MugenInstall install, string character, int color, bool isSmall = false)
    {
        try
        {
            var files = new CharacterFiles(Path.Combine(install.Folder, "chars", character), Path.Combine(install.Folder, "data"));
            if (files.Named("sprite") is not { } name || files.Find(name) is not { } path) return null;
            if (SpriteFile.ReadOne(path, color, isSmall ? [(9000, 0)] : [(0, 0), (9000, 0)]) is not { } sprite) return null;
            var colors = sprite.Palette;
            if (colors.Place is null && !(isSmall && !sprite.IsShared) && files.Named($"pal{color}") is { } act && files.Find(act) is { } actPath) colors = SpritePalette.FromAct(File.ReadAllBytes(actPath));
            return Pictures.Of(sprite.Image, colors);
        }
        // 絵が出ないだけで、対戦は始められる。
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or SpriteFileException or InvalidDataException or ArgumentException or NotSupportedException or OutOfMemoryException) { return null; }
    }
}
