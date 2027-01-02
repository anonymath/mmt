using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using Workbench.Formats;

namespace Workbench.App.Sprites;

/// <summary>今のアニメのコマの並び。</summary>
public sealed class FramesView : DockPanel
{
    private sealed record Row(AirFrame Frame, int Index)
    {
        private AirElement E => Frame.Element;
        public string Number => $"{Index + 1}" + (Frame.IsLoopStart ? "\n↻" : "");
        public int Group => E.Group;
        public int Sprite => E.Number;
        public int X => E.X;
        public int Y => E.Y;
        public string Time => E.Time < 0 ? "∞" : $"{E.Time}";
        public string Boxes => $"{Frame.Attack.Count}/{Frame.Hurt.Count}";
        public string Blend => $"{Loc.Current["Air_Blend"]}: " + string.Join("  ", new[]
        {
            BlendView.BlendOf(E) is var kind && kind < 4 ? Loc.Current[BlendView.BlendKeys[kind]] : "",
            kind is 0 or 3 ? "" : Loc.Current.Format("Blend_Short", E.Mix.Source, E.Mix.Below),
            E.Flip.Length > 0 ? $"{Loc.Current["Air_Flip"]}: {E.Flip}" : "",
        }.Where(t => t.Length > 0));
        public override string ToString() => $"{Index + 1}: {Group}, {Sprite}";
        public bool IsSame(AirFrame f) => E == f.Element && Frame.IsLoopStart == f.IsLoopStart && Frame.Attack.Count == f.Attack.Count && Frame.Hurt.Count == f.Hurt.Count;
    }

    private readonly VisualContext _visual;
    private readonly SpriteListView.Rows _list = Ui.Id(new SpriteListView.Rows { SelectionMode = SelectionMode.Extended, BorderThickness = default, Background = System.Windows.Media.Brushes.Transparent, HorizontalContentAlignment = HorizontalAlignment.Stretch }, "FrameList");
    private static readonly Column[] Columns =
    [
        new("Frames_No", nameof(Row.Number), 30, "SubFore", "FramesNo"), new("Frames_Group", nameof(Row.Group), 46, Edit: "FramesGroup"), new("Frames_Sprite", nameof(Row.Sprite), 0, Edit: "FramesNumber"),
        new("Frames_X", nameof(Row.X), 38, Edit: "FramesX"), new("Frames_Y", nameof(Row.Y), 38, Edit: "FramesY"), new("Frames_Time", nameof(Row.Time), 38, Edit: "FramesTime"), new("Frames_Boxes", nameof(Row.Boxes), 40),
    ];
    private bool _isShowing;

    public FramesView(VisualContext visual, AnimCommands commands)
    {
        (_visual, Margin) = (visual, new Thickness(6));
        var tools = Ui.Wrap(Ui.Lead(Ui.Button("Air_AddFrame", commands.AddFrame, "Air_AddFrameNote")), Ui.Button("Air_DeleteFrame", commands.DeleteFrames), Ui.Mark("↑", "Air_Earlier", () => commands.Shift(-1)), Ui.Mark("↓", "Air_Later", () => commands.Shift(1)));
        tools.Margin = new Thickness(0, 6, 0, 0);
        SetDock(tools, Dock.Bottom);
        var head = Table.Head(_list, "FramesHead", Columns);
        SetDock(head, Dock.Top);
        Ui.Fill(this, tools, head, _list);
        ScrollViewer.SetHorizontalScrollBarVisibility(_list, ScrollBarVisibility.Disabled);
        _list.ItemTemplate = Ui.Template(() => Table.Row(Columns, nameof(Row.Blend)));
        var style = new Style(typeof(ListBoxItem), (Style)Application.Current.Resources["ListItem"]);
        style.Setters.Add(new Setter(Control.PaddingProperty, default(Thickness))); // 線を隣の行とつなぐ
        style.Setters.Add(new Setter(ToolTipProperty, Loc.Current["Air_FrameNote"]));
        style.Setters.Add(new Setter(System.Windows.Automation.AutomationProperties.NameProperty, new Binding { Converter = new ToText() }));
        _list.ItemContainerStyle = style;
        _list.SelectionChanged += OnSelect;
        _list.MouseDoubleClick += (_, _) => { if (_visual.Anims?.Frame is { } f) _visual.ShowSprite(f.Element.Group, f.Element.Number); };
        Table.OnEdit(_list, (row, name) => Edit(commands, (Row)row, name));
        _list.PreviewKeyDown += (_, e) =>
        {
            if (e.OriginalSource is TextBox) return;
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
        Loc.Current.PropertyChanged += (_, _) => { _list.ItemsSource = null; Fill(); };
        Fill();
    }

    private void Edit(AnimCommands commands, Row row, string name)
    {
        if (_visual.Anims is not { File.IsReadOnly: false }) return;
        var (at, e) = (row.Index, row.Frame.Element);
        (int Value, Action<int> Set) cell = name switch
        {
            "FramesNo" => (at + 1, v => commands.MoveFrame(at, v - 1)),
            "FramesGroup" => (e.Group, v => commands.ChangeAt(at, x => x with { Group = v })),
            "FramesNumber" => (e.Number, v => commands.ChangeAt(at, x => x with { Number = v })),
            "FramesX" => (e.X, v => commands.ChangeAt(at, x => x with { X = v })),
            "FramesY" => (e.Y, v => commands.ChangeAt(at, x => x with { Y = v })),
            _ => (e.Time, v => commands.ChangeAt(at, x => x with { Time = v })),
        };
        Table.Edit(_list, row, name, $"{cell.Value}", text => { if (int.TryParse(text, out var value)) cell.Set(Math.Clamp(value, short.MinValue, short.MaxValue)); }, name switch { "FramesNo" => "Frames_NoNote", "FramesTime" => "Air_TimeNote", _ => null });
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
        if (_list.ItemsSource is not ObservableCollection<Row> rows || rows.Count != frames.Count)
        {
            _list.ItemsSource = rows = [.. frames.Select((f, i) => new Row(f, i))];
        }
        // 番号を打ってすぐ別のコマを押した時に、押したコマが作り直されて外れないよう、変わったコマだけ替える。
        for (var i = 0; i < rows.Count; i++) if (!rows[i].IsSame(frames[i])) rows[i] = new Row(frames[i], i);
        if (!_list.SelectedItems.Cast<Row>().Select(r => r.Index).Order().SequenceEqual(chosen))
        {
            _list.SelectedItems.Clear();
            foreach (var i in chosen.Where(i => i < rows.Count)) _list.SelectedItems.Add(rows[i]);
        }
        if (_visual.Anims is { } a && a.FrameIndex < rows.Count && !_list.IsMouseCaptureWithin) _list.ScrollIntoView(rows[a.FrameIndex]);
        _isShowing = false;
    }

    private void OnSelect(object sender, SelectionChangedEventArgs e)
    {
        if (_isShowing || _visual.Anims is not { } anims || _list.SelectedItems.Count == 0) return;
        var chosen = _list.SelectedItems.Cast<Row>().Select(r => r.Index).ToList();
        anims.SelectFrame(_list.Newest(e) is Row now ? now.Index : chosen.Contains(anims.FrameIndex) ? anims.FrameIndex : chosen[^1], chosen);
    }
}
