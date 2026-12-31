using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using Workbench.Formats;

namespace Workbench.App.Sprites;

/// <summary>今のアニメのコマの並び。</summary>
public sealed class FramesView : DockPanel
{
    private sealed record Row(VisualContext Visual, AirFrame Frame, int Index)
    {
        private AirElement E => Frame.Element;
        public string Number => $"{Index + 1}";
        public string Sprite => $"{E.Group}, {E.Number}";
        public string Place => $"{E.X}, {E.Y}" + (E.Flip.Length > 0 ? "  " + E.Flip : "") + (E.Blend.Length > 0 ? "  " + E.Blend : "");
        public string Time => E.Time < 0 ? "∞" : E.Time.ToString();
        public string Attack => Frame.Attack.Count > 0 ? Frame.Attack.Count.ToString() : "";
        public string Hurt => Frame.Hurt.Count > 0 ? Frame.Hurt.Count.ToString() : "";
        public string Loop => Frame.IsLoopStart ? "↻" : "";
        public BitmapSource? Picture => Visual.Sprites?.Find(E.Group, E.Number) is { } s ? Pictures.Of(s.Image, Visual.ColorsOf(s)) : null;
        public override string ToString() => $"{Number}: {Sprite}";
        public bool IsSame(AirFrame f) => E == f.Element && Frame.IsLoopStart == f.IsLoopStart && Frame.Attack.Count == f.Attack.Count && Frame.Hurt.Count == f.Hurt.Count;
    }

    private readonly VisualContext _visual;
    private readonly SpriteListView.Rows _list = Ui.Id(new SpriteListView.Rows { SelectionMode = SelectionMode.Extended, BorderThickness = default, Background = System.Windows.Media.Brushes.Transparent, HorizontalContentAlignment = HorizontalAlignment.Stretch }, "FrameList");
    private readonly NumberBox _group = Ui.Id(new NumberBox(), "FramesGroup"), _number = Ui.Id(new NumberBox(), "FramesNumber");
    private readonly StackPanel _sprite;
    private bool _isShowing;

    public FramesView(VisualContext visual, AnimCommands commands)
    {
        (_visual, Margin) = (visual, new Thickness(6));
        FrameEditView.BindSprite(commands, _group, _number);
        _sprite = Ui.Field("Air_SpriteNumber", _group, _number);
        _sprite.SetBinding(ToolTipProperty, Loc.Bind("Air_SpriteNumberNote"));
        var tools = Ui.Wrap(_sprite, Ui.Lead(Ui.Button("Air_AddFrame", commands.AddFrame, "Air_AddFrameNote")), Ui.Button("Air_DeleteFrame", commands.DeleteFrames), Ui.Mark("↑", "Air_Earlier", () => commands.Shift(-1)), Ui.Mark("↓", "Air_Later", () => commands.Shift(1)));
        tools.Margin = new Thickness(0, 6, 0, 0);
        SetDock(tools, Dock.Bottom);
        Ui.Fill(this, tools, _list);
        ScrollViewer.SetHorizontalScrollBarVisibility(_list, ScrollBarVisibility.Disabled);
        _list.ItemTemplate = Ui.Template(() =>
        {
            var row = new FrameworkElementFactory(typeof(DockPanel));
            row.AppendChild(Ui.TextCell(nameof(Row.Number), 24, "SubFore"));
            row.AppendChild(Ui.PictureCell(nameof(Row.Picture), 34));
            // 右から順に、くらい判定、攻撃判定、時間、ループ。
            foreach (var (path, width, brush) in new[] { (nameof(Row.Hurt), 16, "Accent"), (nameof(Row.Attack), 16, "Red"), (nameof(Row.Time), 32, "Fore"), (nameof(Row.Loop), 16, "Run") })
            {
                var cell = Ui.TextCell(path, width, brush);
                cell.SetValue(DockProperty, Dock.Right);
                cell.SetValue(TextBlock.TextAlignmentProperty, TextAlignment.Right);
                row.AppendChild(cell);
            }
            var text = new FrameworkElementFactory(typeof(StackPanel));
            text.AppendChild(Ui.TextCell(nameof(Row.Sprite), isBold: true));
            text.AppendChild(Ui.TextCell(nameof(Row.Place), brush: "SubFore"));
            row.AppendChild(text);
            return row;
        });
        var style = new Style(typeof(ListBoxItem), (Style)Application.Current.Resources["ListItem"]);
        style.Setters.Add(new Setter(ToolTipProperty, Loc.Current["Air_FrameNote"]));
        style.Setters.Add(new Setter(System.Windows.Automation.AutomationProperties.NameProperty, new Binding { Converter = new ToText() }));
        _list.ItemContainerStyle = style;
        _list.SelectionChanged += OnSelect;
        _list.MouseDoubleClick += (_, _) => { if (_visual.Anims?.Frame is { } f) _visual.ShowSprite(f.Element.Group, f.Element.Number); };
        _list.PreviewKeyDown += (_, e) =>
        {
            Action? press = (Keyboard.Modifiers, e.Key) switch
            {
                (_, Key.Delete) => commands.DeleteFrames, (ModifierKeys.Control, Key.C) => commands.CopyFrames, (ModifierKeys.Control, Key.V) => commands.PasteFrames,
                (ModifierKeys.Control, Key.X) => () => { commands.CopyFrames(); commands.DeleteFrames(); }, _ => null,
            };
            if (press is null) return;
            press();
            e.Handled = true;
        };
        _list.ContextMenu = new ContextMenu();
        foreach (var item in new object[]
        {
            Ui.Item("Edit_Cut", () => { commands.CopyFrames(); commands.DeleteFrames(); }, "Ctrl+X"), Ui.Item("Edit_Copy", commands.CopyFrames, "Ctrl+C"), Ui.Item("Spr_Paste", commands.PasteFrames, "Ctrl+V"), Ui.Item("Air_DeleteFrame", commands.DeleteFrames, "Del"),
            new Separator(), Ui.Item("Box_Copy", commands.CopyBoxes), Ui.Item("Box_Paste", () => commands.PasteBoxes(false)), Ui.Item("Box_PasteOver", () => commands.PasteBoxes(true)),
        }) _list.ContextMenu.Items.Add(item);
        visual.Switched += Fill;
        visual.AnimSelected += Fill;
        visual.SpritesChanged += Fill;
        visual.ActChanged += Fill;
        Fill();
    }

    private sealed class ToText : IValueConverter
    {
        public object Convert(object value, Type type, object parameter, System.Globalization.CultureInfo culture) => value?.ToString() ?? "";
        public object ConvertBack(object value, Type type, object parameter, System.Globalization.CultureInfo culture) => throw new NotSupportedException();
    }

    private void Fill()
    {
        if (_isShowing) return;
        var (frames, chosen) = (_visual.Anims?.Current?.Frames ?? [], _visual.Anims?.Selected ?? []);
        _isShowing = true;
        if (_list.ItemsSource is not ObservableCollection<Row> rows || rows.Count != frames.Count || _shown != (_visual.Sprites?.Items, _visual.Act?.Colors))
        {
            _shown = (_visual.Sprites?.Items, _visual.Act?.Colors);
            _list.ItemsSource = rows = [.. frames.Select((f, i) => new Row(_visual, f, i))];
        }
        // 番号を打ってすぐ別のコマを押した時に、押したコマが作り直されて外れないよう、変わったコマだけ替える。
        for (var i = 0; i < rows.Count; i++) if (!rows[i].IsSame(frames[i])) rows[i] = new Row(_visual, frames[i], i);
        if (!_list.SelectedItems.Cast<Row>().Select(r => r.Index).Order().SequenceEqual(chosen))
        {
            _list.SelectedItems.Clear();
            foreach (var i in chosen.Where(i => i < rows.Count)) _list.SelectedItems.Add(rows[i]);
        }
        if (_visual.Anims is { } a && a.FrameIndex < rows.Count && !_list.IsMouseCaptureWithin) _list.ScrollIntoView(rows[a.FrameIndex]);
        _isShowing = false;
        _sprite.IsEnabled = _visual.Anims is { Frame: not null, File.IsReadOnly: false };
        _group.Show(FrameEditView.Same(_visual.Anims, e => e.Group));
        _number.Show(FrameEditView.Same(_visual.Anims, e => e.Number));
    }

    private (object? Sprites, object? Colors) _shown;

    private void OnSelect(object sender, SelectionChangedEventArgs e)
    {
        if (_isShowing || _visual.Anims is not { } anims || _list.SelectedItems.Count == 0) return;
        var chosen = _list.SelectedItems.Cast<Row>().Select(r => r.Index).ToList();
        anims.SelectFrame(_list.Newest(e) is Row now ? now.Index : chosen.Contains(anims.FrameIndex) ? anims.FrameIndex : chosen[^1], chosen);
    }
}
