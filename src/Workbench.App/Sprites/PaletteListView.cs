using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Workbench.Formats;

namespace Workbench.App.Sprites;

/// <summary>pal1〜pal12 の一覧。</summary>
public sealed class PaletteListView : DockPanel
{
    /// <summary>行を作り直すと、矢印キーで選んでいる途中の場所が分からなくなるので、中身だけを替える。</summary>
    private sealed class Row : INotifyPropertyChanged
    {
        public event PropertyChangedEventHandler? PropertyChanged;
        public PaletteSlot Slot { get; private set; } = null!;
        public BitmapSource? Picture { get; private set; }
        public Row Set(PaletteSlot slot, BitmapSource? picture) { (Slot, Picture) = (slot, picture); PropertyChanged?.Invoke(this, new(null)); return this; }
        public string Name => Slot.Name;
        public string File => Slot.File + (Slot.Act is { IsChanged: true } ? " *" : "");
        /// <summary>読めない理由か、未保存の印があれば、2行目に出す。</summary>
        public string Label => File + ((Slot.Problem?.ToString() ?? (Slot.Act is { IsNew: true } ? Loc.Current["Pal_NotSaved"] : null)) is { } note ? "\n" + note : "");
    }

    private readonly PaletteSession _session;
    private readonly ListBox _list = Ui.Id(new ListBox { BorderThickness = default, Background = Brushes.Transparent, HorizontalContentAlignment = HorizontalAlignment.Stretch }, "PaletteList");
    private readonly TextBlock _note = Ui.Plain("PaletteNote");
    private readonly Dictionary<ActDocument, (SpriteImage Image, SpritePalette Colors, BitmapSource Picture)> _pictures = [];
    private readonly Button _new, _remove, _up, _down;
    private List<Row> _rows = [];
    private bool _isShowing;

    public PaletteListView(PaletteSession session)
    {
        (_session, Margin) = (session, new Thickness(6));
        _new = Ui.Lead(Ui.Button("Pal_Duplicate", () => session.Duplicate(this), "Pal_DuplicateNote"));
        _remove = Ui.Button("Pal_Remove", session.Remove, "Pal_RemoveNote");
        (_up, _down) = (Ui.Mark("↑", "Pal_Up", () => session.Move(-1)), Ui.Mark("↓", "Pal_Down", () => session.Move(1)));
        var bar = Ui.Wrap(_new, Ui.Button("Pal_AddFile", () => session.AddFile(this), "Pal_AddFileNote"), _remove, _up, _down);
        SetDock(bar, Dock.Top);
        SetDock(_note, Dock.Top);
        Ui.Fill(this, bar, _note, _list);
        ScrollViewer.SetHorizontalScrollBarVisibility(_list, ScrollBarVisibility.Disabled);
        _list.ItemTemplate = Ui.Template(() =>
        {
            var row = new FrameworkElementFactory(typeof(DockPanel));
            row.AppendChild(Ui.TextCell(nameof(Row.Name), 42, "SubFore"));
            row.AppendChild(Ui.PictureCell(nameof(Row.Picture), 48));
            var text = new FrameworkElementFactory(typeof(StackPanel));
            text.SetValue(VerticalAlignmentProperty, VerticalAlignment.Center);
            text.AppendChild(Ui.TextCell(nameof(Row.Label)));
            row.AppendChild(text);
            return row;
        });
        var style = new Style(typeof(ListBoxItem), (Style)Application.Current.Resources["ListItem"]);
        style.Setters.Add(new Setter(ToolTipProperty, new Binding(nameof(Row.Label)) { Mode = BindingMode.OneWay }));
        style.Setters.Add(new Setter(System.Windows.Automation.AutomationProperties.NameProperty, new Binding(nameof(Row.Name)) { Mode = BindingMode.OneWay }));
        _list.ItemContainerStyle = style;
        _list.SelectionChanged += (_, _) => { if (!_isShowing && _list.SelectedItem is Row row) session.Visual.UseAct(row.Name); };
        session.Changed += Refresh;
        Loc.Current.PropertyChanged += (_, _) => Refresh();
        // ほかの画面で「SFFの中の色」を選んでいても、この画面ではパレットを見せる。
        Loaded += (_, _) => { if (session.Visual is { Slot: null, Character.Palettes: [var first, ..] }) session.Visual.UseAct(first.Name); };
        Refresh();
    }

    private void Refresh()
    {
        var slots = _session.Visual.Character?.Palettes ?? [];
        var sample = _session.Sample;
        _isShowing = true;
        if (_rows.Count != slots.Count) _list.ItemsSource = _rows = slots.ConvertAll(_ => new Row());
        for (var i = 0; i < slots.Count; i++) _rows[i].Set(slots[i], slots[i].Act is { } act && sample is { Image.IsBroken: false } ? PictureOf(act, sample.Image) : null);
        _list.SelectedIndex = slots.FindIndex(s => s.Number == _session.Visual.Slot?.Number);
        _isShowing = false;
        var (character, slot) = (_session.Visual.Character, _session.Visual.Slot);
        _note.Text = character is null ? Loc.Current["Visual_None"] : slots.Count == 0 ? Loc.Current["Pal_None"] : Loc.Current.Format("Pal_Count", slots.Count) + (HasUnusedActs(character) ? "\n" + Loc.Current["Pal_ActsToo"] : "");
        _new.IsEnabled = character is not null && slots.Count < 12 && _session.Colors is not null;
        var isInside = slot?.Act?.Inside is not null;
        _remove.IsEnabled = slot is not null && (!isInside || slot.Number > 1);
        (_up.IsEnabled, _down.IsEnabled) = (slot is { Number: > 1 }, slot is { Number: < 12 } && (!isInside || slot.Number > 1 || slots.Exists(s => s.Number == 2)));
        foreach (var gone in _pictures.Keys.Where(a => !slots.Exists(s => s.Act == a)).ToList()) _pictures.Remove(gone);
    }

    /// <summary>SFF第2版でDEFにもACTがある時、MUGEN 1.1 はSFFの色を、IKEMEN GO はACTを使う (どちらも実測)。</summary>
    private static bool HasUnusedActs(OpenCharacter character) => character.HasActs && character.Sprites?.Palettes is not null;

    private BitmapSource PictureOf(ActDocument act, SpriteImage image)
    {
        if (_pictures.TryGetValue(act, out var known) && ReferenceEquals(known.Image, image) && ReferenceEquals(known.Colors, act.Colors)) return known.Picture;
        var picture = Pictures.Make(image.Pixels(), image.Width, image.Height, act.Colors);
        _pictures[act] = (image, act.Colors, picture);
        return picture;
    }
}
