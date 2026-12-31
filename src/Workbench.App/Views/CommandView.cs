using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using ICSharpCode.AvalonEdit;
using ICSharpCode.AvalonEdit.Document;
using Workbench.App.Sprites;
using Workbench.Formats;

namespace Workbench.App.Views;

/// <summary>「コマンド」の画面。どの欄も同じCMDを見ていて、どこで変えても、ほかの欄に出る。</summary>
public sealed class CommandView
{
    /// <summary>条件に書かれていなくても、本体が使う名前。</summary>
    private static readonly string[] Required = ["FF", "BB", "recovery", "holdfwd", "holdback", "holdup", "holddown"];
    private static readonly string[] Directions = ["UB", "U", "UF", "B", "F", "DB", "D", "DF"];
    private static readonly Dictionary<string, string> Arrows = new() { ["UB"] = "↖", ["U"] = "↑", ["UF"] = "↗", ["B"] = "←", ["F"] = "→", ["DB"] = "↙", ["D"] = "↓", ["DF"] = "↘", ["BU"] = "↖", ["FU"] = "↗", ["BD"] = "↙", ["FD"] = "↘" };

    private sealed record CommandRow(string Name, string Input, string Time, Brush Color);
    private sealed record MoveRow(string Title, string Detail, Brush Color);

    private readonly CodeWorkspace _code;
    private readonly Action<string> _go;
    private readonly DispatcherTimer _timer;
    private readonly TextEditor _editor = DefView.NewEditor("CommandText");
    private readonly TextBlock _count = Ui.Plain("CommandCount"), _note = Ui.Plain("CommandNote"), _moveNote = Ui.Plain("MoveNote"), _stateMark = Ui.Plain("MoveState"), _triggerNote = Ui.Plain("TriggerNote");
    private readonly ListBox _commands, _moves;
    private readonly WrapPanel _chips = new() { Margin = new Thickness(0, 0, 0, 6), MinHeight = 46 };
    private readonly TextBox _name = Ui.Id(new TextBox { Width = 170 }, "CommandName"), _input = Ui.Id(new TextBox { Margin = new Thickness(0, 0, 0, 6) }, "CommandInput"), _value = Ui.Id(new TextBox { Width = 90 }, "MoveValue");
    private readonly NumberBox _time = Ui.Id(new NumberBox { Minimum = 0, Maximum = 9999 }, "CommandTime"), _buffer = Ui.Id(new NumberBox { Minimum = 1, Maximum = 30 }, "CommandBuffer"), _charge = Ui.Id(new NumberBox { Minimum = 0, Maximum = 999 }, "PartCharge");
    private readonly CheckBox _release, _hold, _wide, _strict, _together;
    private readonly StackPanel _inputBody, _moveBody, _valueRow, _triggers = new();
    private readonly Button _add, _copy, _delete, _addMove, _deleteMove, _up, _down;
    private readonly List<(TextBox Key, TextBox Value)> _rows = [];
    private CodeFile? _file;
    private CommandFile _now = new([]);
    private int _command, _move, _part = -1;
    private TextBox? _writing;
    private bool _isShowing, _isEditing;
    private Point _dragFrom;
    private int _dragRow = -1;

    public CommandView(CodeWorkspace code, Action<string> go)
    {
        (_code, _go) = (code, go);
        _timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(250) };
        _timer.Tick += (_, _) => { _timer.Stop(); Read(); };

        // 一覧
        _commands = List("CommandList", () =>
        {
            var row = new FrameworkElementFactory(typeof(DockPanel));
            row.AppendChild(Docked(Ui.TextCell(nameof(CommandRow.Time), 38, "SubFore"), Dock.Right));
            var name = Docked(Ui.TextCell(nameof(CommandRow.Name), 112), Dock.Left);
            name.SetBinding(TextBlock.ForegroundProperty, new Binding(nameof(CommandRow.Color)) { Mode = BindingMode.OneWay });
            row.AppendChild(name);
            row.AppendChild(Ui.TextCell(nameof(CommandRow.Input)));
            return row;
        }, nameof(CommandRow.Name));
        (_add, _copy, _delete) = (Ui.Lead(Ui.Button("Cmd_Add", () => AddCommand(null))), Ui.Button("Cmd_Copy", () => AddCommand(Current), "Cmd_CopyNote"), Ui.Button("Cmd_Delete", DeleteCommand));
        Commands = Page(_commands, Ui.Wrap(_add, _copy, _delete), _count);

        // 入力
        var keys = new WrapPanel();
        foreach (var key in Directions.Concat("abcxyzs".Select(c => c.ToString())))
        {
            var button = Ui.Id(new Button { Content = Arrows.GetValueOrDefault(key, key), ToolTip = key, MinWidth = 30, Margin = key == "a" ? new Thickness(12, 0, 4, 6) : new Thickness(0, 0, 4, 6) }, "Key_" + key);
            System.Windows.Automation.AutomationProperties.SetName(button, key);
            button.Click += (_, _) => AddKey(key);
            keys.Children.Add(button);
        }
        keys.Children.Add(Ui.Button("Cmd_DeleteKey", DeleteKey));
        _together = Ui.Check("Cmd_Together", false, _ => { }, "Cmd_TogetherNote");
        _release = Ui.Check("Cmd_Release", false, on => SetPart(p => p with { IsRelease = on, IsHold = !on && p.IsHold, Charge = on ? p.Charge : 0 }), "Cmd_ReleaseNote");
        _hold = Ui.Check("Cmd_Hold", false, on => SetPart(p => p with { IsHold = on, IsRelease = !on && p.IsRelease, Charge = on ? 0 : p.Charge }), "Cmd_HoldNote");
        _wide = Ui.Check("Cmd_Wide", false, on => SetPart(p => p with { IsWide = on }), "Cmd_WideNote");
        _strict = Ui.Check("Cmd_Strict", false, on => SetPart(p => p with { IsStrict = on }), "Cmd_StrictNote");
        Number(_charge, n => SetPart(p => p with { Charge = n, IsRelease = n > 0 || p.IsRelease, IsHold = n == 0 && p.IsHold }));
        Number(_time, n => EditCommand("time", n.ToString()));
        Number(_buffer, n => EditCommand("buffer.time", n.ToString()));
        _name.KeyDown += (_, e) => { if (e.Key == Key.Enter) { Rename(); e.Handled = true; } };
        _name.LostKeyboardFocus += (_, _) => Rename();
        _input.TextChanged += (_, _) => { if (!_isShowing) Type(_input, () => EditCommand("command", Clean(_input.Text))); };
        _input.LostKeyboardFocus += (_, _) => EndTyping();
        _inputBody = Ui.Stack(Ui.Wrap(Ui.Field("Cmd_Name", _name), Ui.Field("Cmd_Time", _time), Ui.Field("Cmd_Buffer", _buffer)), _chips, _note, keys,
            Ui.Wrap(_together, _release, Ui.Field("Cmd_Charge", _charge), _hold, _wide, _strict), _input);
        _inputBody.Margin = new Thickness(12, 8, 12, 8);
        Input = Ui.Scroll(_inputBody);

        // 技が出る順
        _moves = List("MoveList", () =>
        {
            var row = new FrameworkElementFactory(typeof(StackPanel));
            var title = Ui.TextCell(nameof(MoveRow.Title));
            title.SetBinding(TextBlock.ForegroundProperty, new Binding(nameof(MoveRow.Color)) { Mode = BindingMode.OneWay });
            row.AppendChild(title);
            row.AppendChild(Ui.TextCell(nameof(MoveRow.Detail), brush: "SubFore"));
            return row;
        }, nameof(MoveRow.Title));
        _moves.AllowDrop = true;
        _moves.PreviewMouseLeftButtonDown += (_, e) => (_dragFrom, _dragRow) = (e.GetPosition(_moves), RowAt(e.OriginalSource));
        // 一覧の「なぞって選ぶ」より先に受ける。
        _moves.PreviewMouseMove += OnDrag;
        _moves.Drop += OnDrop;
        (_addMove, _deleteMove) = (Ui.Lead(Ui.Button("Cmd_AddMove", AddMove, "Cmd_AddMoveNote")), Ui.Button("Cmd_DeleteMove", DeleteMove));
        (_up, _down) = (Ui.Mark("↑", "Cmd_Up", () => MoveTo(_move - 1)), Ui.Mark("↓", "Cmd_Down", () => MoveTo(_move + 1)));
        Priority = Page(_moves, Ui.Wrap(_addMove, _deleteMove, _up, _down), _moveNote);

        // 条件
        _value.TextChanged += (_, _) => { if (!_isShowing) Type(_value, () => EditMove(m => CommandEdits.Set(Document, m.Block, "value", Clean(_value.Text)))); };
        _value.LostKeyboardFocus += (_, _) => EndTyping();
        _valueRow = Ui.Stack(Ui.Wrap(Ui.Field("Cmd_Value", _value), Ui.Button("Cmd_OpenState", OpenState)), _stateMark);
        var adds = new WrapPanel();
        foreach (var (key, lines) in new (string, (string, string)[])[]
        {
            ("Cmd_IfGround", [("triggerall", "statetype != A")]), ("Cmd_IfCrouch", [("triggerall", "statetype = C")]), ("Cmd_IfAir", [("triggerall", "statetype = A")]),
            ("Cmd_IfPower", [("triggerall", "power >= 1000")]), ("Cmd_IfFree", [("trigger1", "ctrl")]), ("Cmd_IfHit", [("+", "stateno = [200,299]"), ("+", "movecontact")]),
        }) adds.Children.Add(Ui.Button(key, () => AddTriggers(lines), key + "Note"));
        adds.Children.Insert(0, Ui.Button("Cmd_IfCommand", () => { if (Current is { } c) AddTriggers([("triggerall", $"command = \"{c.Name}\"")]); }, "Cmd_IfCommandNote"));
        adds.Children.Add(Ui.Button("Cmd_IfOther", () => AddTriggers([("trigger1", "1")]), "Cmd_IfOtherNote"));
        _moveBody = Ui.Stack(_valueRow, _triggerNote, _triggers, Ui.Section("Cmd_AddIf"), adds);
        _moveBody.Margin = new Thickness(10, 8, 8, 8);
        Conditions = Ui.Scroll(_moveBody);

        _commands.SelectionChanged += (_, _) =>
        {
            if (_isShowing || _commands.SelectedIndex < 0) return;
            (_command, _part) = (_commands.SelectedIndex, -1);
            // このコマンドを使う技へ。
            if (Current is { } c && CurrentMove?.Commands.Contains(c.Name) != true && _now.Moves.FindIndex(m => m.Commands.Contains(c.Name)) is >= 0 and var at) _move = at;
            Show();
            ShowLine(Current?.Block.Line);
        };
        _moves.SelectionChanged += (_, _) =>
        {
            if (_isShowing || _moves.SelectedIndex < 0) return;
            _move = _moves.SelectedIndex;
            if (CurrentMove is { Commands: [var first, ..] } m && Current is { } c && !m.Commands.Contains(c.Name) && _now.Commands.FindIndex(x => x.Name == first) is >= 0 and var at) (_command, _part) = (at, -1);
            Show();
            ShowLine(CurrentMove?.Block.Line);
        };
        code.Changed += Connect;
        code.MapChanged += Connect;
        Loc.Current.PropertyChanged += (_, _) => Show();
        Commands.IsVisibleChanged += (_, _) => Connect();
        Show();
    }

    public FrameworkElement Commands { get; }
    public FrameworkElement Input { get; }
    public FrameworkElement Priority { get; }
    public FrameworkElement Conditions { get; }
    public FrameworkElement Text => _editor;
    public CodeFile? File => _file;

    private TextDocument Document => _file!.Document;
    private CommandEntry? Current => _command >= 0 && _command < _now.Commands.Count ? _now.Commands[_command] : null;
    private CommandMove? CurrentMove => _move >= 0 && _move < _now.Moves.Count ? _now.Moves[_move] : null;
    private bool CanEdit => _file is { IsReadOnly: false };
    private static Brush Brush(string key) => (Brush)Application.Current.Resources[key];
    private static FrameworkElementFactory Docked(FrameworkElementFactory item, Dock side) { item.SetValue(DockPanel.DockProperty, side); return item; }

    private static ListBox List(string id, Func<FrameworkElementFactory> row, string name)
    {
        var list = Ui.Id(new ListBox { BorderThickness = default, Background = Brushes.Transparent, HorizontalContentAlignment = HorizontalAlignment.Stretch, ItemTemplate = Ui.Template(row) }, id);
        ScrollViewer.SetHorizontalScrollBarVisibility(list, ScrollBarVisibility.Disabled);
        var style = new Style(typeof(ListBoxItem), (Style)Application.Current.Resources["ListItem"]);
        style.Setters.Add(new Setter(FrameworkElement.ToolTipProperty, new Binding(name) { Mode = BindingMode.OneWay }));
        style.Setters.Add(new Setter(System.Windows.Automation.AutomationProperties.NameProperty, new Binding(name) { Mode = BindingMode.OneWay }));
        list.ItemContainerStyle = style;
        return list;
    }

    private static DockPanel Page(UIElement body, params UIElement[] top)
    {
        var page = new DockPanel { Margin = new Thickness(6) };
        foreach (var item in top) { DockPanel.SetDock(item, Dock.Top); page.Children.Add(item); }
        page.Children.Add(body);
        return page;
    }

    private void Number(NumberBox box, Action<int> set)
    {
        box.Entered += n => { if (!_isShowing) set(n); };
        box.Stepped += by => { if (int.TryParse(box.Text, out var n)) set(Math.Clamp(n + by, box.Minimum, box.Maximum)); };
    }

    /// <summary>値に書けない文字を除く。; の後ろは注釈になってしまう。</summary>
    private static string Clean(string text) => new string([.. text.Where(c => c != ';' && !char.IsControl(c))]).Trim();

    // ---- つなぐ、読む ----

    /// <summary>今のキャラのCMDにつなぐ。この画面を見るまでは読まない。</summary>
    private void Connect()
    {
        if (!Commands.IsVisible) return;
        var file = _code.Current is { } c && CodeWorkspace.NowFiles(c).Named("cmd") is { } name ? _code.FileOf(c, name) : null;
        if (file == _file) return;
        if (_file is not null) _file.Document.Changed -= OnText;
        _timer.Stop();
        (_file, _command, _move, _part) = (file, 0, 0, -1);
        _editor.Document = file?.Document ?? new TextDocument();
        _editor.IsReadOnly = !CanEdit;
        if (file is not null) file.Document.Changed += OnText;
        Read();
    }

    private void OnText(object? sender, EventArgs e) { if (_isEditing) return; _timer.Stop(); _timer.Start(); }

    private void Read()
    {
        _now = new(_file is null ? [] : CharacterFiles.Split(Document.Text));
        (_command, _move) = (Math.Clamp(_command, 0, Math.Max(0, _now.Commands.Count - 1)), Math.Clamp(_move, 0, Math.Max(0, _now.Moves.Count - 1)));
        Show();
    }

    /// <summary>1回の「元に戻す」で戻る、1つの変更。</summary>
    private void Edit(Action change, bool isContinued = false)
    {
        if (!CanEdit) return;
        // 本文で打ったばかりの分を先に読む。行がずれていると、別の行を書き換えてしまう。
        if (_timer.IsEnabled) { _timer.Stop(); Read(); }
        _isEditing = true;
        if (isContinued) Document.UndoStack.StartContinuedUndoGroup(); else Document.UndoStack.StartUndoGroup();
        try { using (Document.RunUpdate()) change(); }
        finally { Document.UndoStack.EndUndoGroup(); _isEditing = false; }
        Read();
    }

    /// <summary>打つたびに書く。1つの欄に続けて打った分は、まとめて戻せる。</summary>
    private void Type(TextBox box, Action write)
    {
        _isTyping = _writing == box;
        _writing = box;
        write();
        _isTyping = false;
    }

    private bool _isTyping;
    private void EndTyping() { _writing = null; Show(); }

    private void EditCommand(string key, string value) { if (Current is not null) Edit(() => { if (Current is { } c && c.Block.Value(key) != value) CommandEdits.Set(Document, c.Block, key, value); }, _isTyping); }
    private void EditMove(Action<CommandMove> change) { if (CurrentMove is not null) Edit(() => { if (CurrentMove is { } m) change(m); }, _isTyping); }

    // ---- 見せる ----

    private static string Arrow(string part) => Arrows.OrderByDescending(a => a.Key.Length).Aggregate(part, (text, a) => text.Replace(a.Key, a.Value));

    private void Show()
    {
        _isShowing = true;
        var used = _now.Moves.SelectMany(m => m.Commands).ToHashSet();
        var bad = _now.Commands.ConvertAll(c => CommandFile.Split(c.Input).Exists(p => !CommandFile.IsPlain(p)));
        Fill(_commands, _now.Commands.Select((c, i) => new CommandRow(c.Name, string.Join(" ", CommandFile.Split(c.Input).Select(Arrow)), (c.Time ?? _now.DefaultTime) + "F", Brush(bad[i] ? "Red" : used.Contains(c.Name) || Required.Contains(c.Name) ? "Fore" : "SubFore"))).ToList(), _command);
        var name = Current?.Name;
        Fill(_moves, _now.Moves.ConvertAll(m => new MoveRow(m.IsMove ? $"{m.Value}  {m.Name}" : $"{m.Type}  {m.Name}", m.Commands.Count > 0 ? "← " + string.Join(", ", m.Commands) : "", Brush(name is not null && m.Commands.Contains(name) ? "Accent" : m.IsMove ? "Fore" : "SubFore"))), _move);

        var isNone = _code.Current is null;
        _count.Text = isNone ? Loc.Current["Visual_None"] : _file is null ? Loc.Current["Cmd_NoFile"] : Loc.Current.Format("Cmd_Count", _now.Commands.Count, _now.NameCount, CommandFile.MaxNames);
        _moveNote.Text = _file is null ? "" : _now.StatedefLine is null ? Loc.Current["Cmd_NoMinusOne"] : _code.Map?.Files.Statedef(-1) is { } other && _code.Current is { } c && CodeWorkspace.NowFiles(c).Named("cmd") is { } cmd && !CodeWorkspace.Same(other.File, cmd)
            ? Loc.Current.Format("Cmd_OtherFile", other.File) : Loc.Current["Cmd_OrderNote"];
        (_add.IsEnabled, _copy.IsEnabled, _delete.IsEnabled) = (CanEdit, CanEdit && Current is not null, CanEdit && Current is not null);
        (_addMove.IsEnabled, _deleteMove.IsEnabled, _up.IsEnabled, _down.IsEnabled) = (CanEdit, CanEdit && CurrentMove is not null, CanEdit && _move > 0, CanEdit && _move < _now.Moves.Count - 1);
        ShowInput();
        ShowMove();
        _isShowing = false;
    }

    private static void Fill<T>(ListBox list, List<T> rows, int selected)
    {
        if (list.ItemsSource is not List<T> old || !old.SequenceEqual(rows)) list.ItemsSource = rows;
        if (list.SelectedIndex == selected || rows.Count == 0) return;
        list.SelectedIndex = selected;
        list.ScrollIntoView(list.SelectedItem);
    }

    private void ShowInput()
    {
        _inputBody.IsEnabled = CanEdit && Current is not null;
        var parts = CommandFile.Split(Current?.Input ?? "");
        if (_part >= parts.Count) _part = parts.Count - 1;
        if (!_name.IsKeyboardFocused) _name.Text = Current?.Name ?? "";
        if (_writing != _input) _input.Text = Current?.Input ?? "";
        _time.Show(Current is { } c ? c.Time ?? _now.DefaultTime : null);
        _buffer.Show(Current is { } b ? b.Buffer ?? _now.DefaultBuffer : null);
        _chips.Children.Clear();
        for (var i = 0; i < parts.Count; i++)
        {
            var at = i;
            var caption = CommandPart.Read(parts[i]) is { } p ? string.Join(" ", new[] { p.IsStrict ? ">" : "", p.Charge > 0 ? Loc.Current.Format("Cmd_ChargeMark", p.Charge) : p.IsRelease ? Loc.Current["Cmd_Release"] : p.IsHold ? Loc.Current["Cmd_Hold"] : "", p.IsWide ? "$" : "" }.Where(s => s.Length > 0)) : "";
            var body = Ui.Stack(new TextBlock { Text = CommandPart.Read(parts[i]) is { } q ? Arrow(q.Keys) : parts[i], FontSize = 17, HorizontalAlignment = HorizontalAlignment.Center }, new TextBlock { Text = caption, FontSize = 10, Foreground = Brush("SubFore"), HorizontalAlignment = HorizontalAlignment.Center });
            var chip = Ui.Id(new Button { Content = body, MinWidth = 32, Margin = new Thickness(0, 0, 4, 4), Padding = new Thickness(6, 1, 6, 1), ToolTip = parts[i] }, "Part_" + i);
            if (i == _part) chip.Background = Brush("Selected");
            chip.Click += (_, _) => { _part = _part == at ? -1 : at; Show(); };
            _chips.Children.Add(chip);
        }
        var part = PartAt(parts);
        foreach (var box in new Control[] { _release, _hold, _wide, _strict, _charge }) box.IsEnabled = part is not null;
        (_release.IsChecked, _hold.IsChecked, _wide.IsChecked, _strict.IsChecked) = (part?.IsRelease == true, part?.IsHold == true, part?.IsWide == true, part?.IsStrict == true);
        _charge.Show(part?.Charge ?? 0);
        var odd = parts.Where(x => !CommandFile.IsPlain(x)).ToList();
        _note.Text = Current is null ? "" : parts.Count == 0 ? Loc.Current["Cmd_Empty"] : odd.Count > 0 ? Loc.Current.Format("Cmd_Odd", string.Join(" , ", odd.Select(o => $"\"{o}\""))) : Loc.Current[_part < 0 ? "Cmd_InputNote" : "Cmd_PartNote"];
        _note.Foreground = Brush(odd.Count > 0 || parts.Count == 0 ? "Red" : "SubFore");
    }

    /// <summary>記号を付ける相手。選んでいなければ最後のもの。</summary>
    private CommandPart? PartAt(List<string> parts) => parts.Count == 0 ? null : CommandPart.Read(parts[_part < 0 ? ^1 : _part]);

    private void ShowMove()
    {
        var move = CurrentMove;
        _moveBody.Visibility = move is null ? Visibility.Collapsed : Visibility.Visible;
        _moveBody.IsEnabled = CanEdit;
        if (move is null) return;
        _valueRow.Visibility = move.IsMove ? Visibility.Visible : Visibility.Collapsed;
        if (_writing != _value) _value.Text = move.Value ?? "";
        var number = int.TryParse(move.Value, out var n) ? n : (int?)null;
        var state = number is { } target ? _code.Map?.State(target) : null;
        _stateMark.Text = number is null || _code.Map is null ? "" : state is null ? Loc.Current.Format("Cmd_NoState", number) : $"{state.Name}  ({state.File})";
        _stateMark.Foreground = Brush(number is not null && state is null ? "Red" : "SubFore");
        if (_rows.Count != move.Triggers.Count)
        {
            _rows.Clear();
            _triggers.Children.Clear();
            for (var i = 0; i < move.Triggers.Count; i++) _triggers.Children.Add(TriggerRow(i));
        }
        for (var i = 0; i < _rows.Count; i++)
        {
            if (_writing != _rows[i].Key) _rows[i].Key.Text = move.Triggers[i].Key;
            if (_writing != _rows[i].Value) _rows[i].Value.Text = move.Triggers[i].Value;
        }
        _triggerNote.Text = !move.Triggers.Exists(t => t.Key == "trigger1") ? Loc.Current["Cmd_NeedTrigger1"] : move.Triggers.Exists(t => t.Value.Length == 0) ? Loc.Current["Cmd_EmptyTrigger"]
            : move.Commands.Find(name => _now.Commands.TrueForAll(c => c.Name != name)) is { } lost ? Loc.Current.Format("Cmd_Undefined", lost) : "";
        _triggerNote.Foreground = Brush("Red");
        _triggerNote.Visibility = _triggerNote.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private DockPanel TriggerRow(int index)
    {
        var (key, value) = (Ui.Id(new TextBox { Width = 78, Margin = new Thickness(0, 0, 4, 0) }, "TriggerKey_" + index), Ui.Id(new TextBox(), "Trigger_" + index));
        var delete = Ui.Mark("×", "Cmd_DeleteIf", () => EditMove(m => { if (index < m.Triggers.Count) CommandEdits.Set(Document, new(0, false, null, "", [m.Triggers[index]]), m.Triggers[index].Key, null); }));
        Ui.Id(delete, "TriggerDelete_" + index);
        delete.Margin = new Thickness(4, 0, 0, 0);
        void Line(Action<TextDocument, DocumentLine> write) => EditMove(m => { if (index < m.Triggers.Count) write(Document, Document.GetLineByNumber(m.Triggers[index].Line)); });
        value.TextChanged += (_, _) => { if (!_isShowing) Type(value, () => Line((d, l) => DefEdits.SetValue(d, l, Clean(value.Text)))); };
        value.LostKeyboardFocus += (_, _) => EndTyping();
        // 「trigger」まで消して番号を打ち直す途中があるので、形が整った時だけ書く。
        key.TextChanged += (_, _) =>
        {
            if (_isShowing || !System.Text.RegularExpressions.Regex.IsMatch(key.Text, @"^trigger(all|[1-9]\d*)$")) return;
            Type(key, () => Line((d, l) => { var text = d.GetText(l); d.Replace(l.Offset + text.Length - text.TrimStart().Length, text[..text.IndexOf('=')].Trim().Length, key.Text); }));
        };
        key.LostKeyboardFocus += (_, _) => EndTyping();
        _rows.Add((key, value));
        var row = new DockPanel { Margin = new Thickness(0, 0, 0, 4) };
        DockPanel.SetDock(delete, Dock.Right);
        return Ui.Fill(row, key, delete, value);
    }

    private void ShowLine(int? line)
    {
        if (line is not { } number || _file is null) return;
        _editor.CaretOffset = Document.GetLineByNumber(Math.Min(number, Document.LineCount)).Offset;
        _editor.TextArea.ClearSelection();
        _editor.ScrollToVerticalOffset(Math.Max(0, _editor.TextArea.TextView.GetVisualTopByDocumentLine(number) - 30));
    }

    // ---- コマンドを変える ----

    private void SetParts(Func<List<string>, List<string>> change) => EditCommand("command", string.Join(", ", change(CommandFile.Split(Current?.Input ?? ""))));

    private void AddKey(string key) => SetParts(parts =>
    {
        var at = _part < 0 ? parts.Count - 1 : _part;
        if (_together.IsChecked == true && at >= 0) parts[at] += "+" + key;
        else { parts.Insert(at + 1, key); if (_part >= 0) _part++; }
        return parts;
    });

    private void DeleteKey() => SetParts(parts =>
    {
        if (parts.Count == 0) return parts;
        parts.RemoveAt(_part < 0 ? parts.Count - 1 : _part);
        if (_part > 0) _part--;
        return parts;
    });

    private void SetPart(Func<CommandPart, CommandPart> change)
    {
        if (_isShowing) return;
        SetParts(parts => { if (PartAt(parts) is { } p) parts[_part < 0 ? ^1 : _part] = change(p).ToString(); return parts; });
    }

    private void AddCommand(CommandEntry? like)
    {
        if (like is null && _now.NameCount >= CommandFile.MaxNames) { VisualContext.Say("Cmd_Full", CommandFile.MaxNames); return; }
        // 写しは同じ名前にする。どちらの入力でも同じ技が出る。
        var name = like?.Name ?? Enumerable.Range(1, 9999).Select(i => "new" + i).First(n => _now.Commands.TrueForAll(c => c.Name != n));
        var (after, at) = Current is { } c ? (c.Block.LastLine, _command + 1) : (Math.Max(0, (_now.StatedefLine ?? 1) - 1), 0);
        Edit(() => CommandEdits.Insert(Document, after, $"\n[Command]\nname = \"{name}\"\ncommand = {like?.Input}\ntime = {like?.Time ?? _now.DefaultTime}" + (like?.Buffer is { } b ? $"\nbuffer.time = {b}" : "") + (Current is null ? "\n" : "")));
        (_command, _part) = (at, -1);
        Read();
        ShowLine(Current?.Block.Line);
    }

    /// <summary>コマンドの名前を条件に使っている所。CMDのほかに、ステートのファイルも見る。</summary>
    private List<(CodeFile File, int Count)> UsesOf(string name)
    {
        if (_code.Current is not { } character) return [];
        var files = CodeWorkspace.NowFiles(character);
        List<(CodeFile, int)> found = [];
        foreach (var file in files.StateFiles())
            if (CommandEdits.Uses(files.Lines(file), name).Count() is > 0 and var count && _code.FileOf(character, file) is { IsReadOnly: false } open && !found.Exists(f => f.Item1 == open)) found.Add((open, count));
        return found;
    }

    private bool IsLast(CommandEntry entry) => _now.Commands.Count(c => c.Name == entry.Name) == 1;

    /// <summary>条件に残った古い名前は「ないコマンド」になり、起動が止まる (実測)。ほかに同じ名前がなければ、条件も一緒に替える。</summary>
    private void Rename()
    {
        var name = Clean(_name.Text).Replace("\"", "");
        if (_isShowing || !CanEdit || Current is not { } entry || name == entry.Name) return;
        if (name.Length == 0) { _name.Text = entry.Name; return; }
        if (_now.Commands.TrueForAll(c => c.Name != name) && !IsLast(entry) && _now.NameCount >= CommandFile.MaxNames) { _name.Text = entry.Name; VisualContext.Say("Cmd_Full", CommandFile.MaxNames); return; }
        if (Required.Contains(entry.Name) && IsLast(entry) && !App.Ask(new Message("Cmd_ConfirmRequired", entry.Name))) { _name.Text = entry.Name; return; }
        var uses = IsLast(entry) ? UsesOf(entry.Name) : [];
        Edit(() =>
        {
            CommandEdits.Set(Document, Current!.Block, "name", $"\"{name}\"");
            if (uses.Exists(u => u.File == _file)) CommandEdits.Rename(Document, entry.Name, name);
        });
        foreach (var (file, _) in uses.Where(u => u.File != _file)) using (file.Document.RunUpdate()) CommandEdits.Rename(file.Document, entry.Name, name);
        if (uses.Count == 0) return;
        _note.Foreground = Brush("Accent");
        _note.Text = Loc.Current.Format("Cmd_Renamed", uses.Sum(u => u.Count), string.Join(", ", uses.Select(u => u.File.Name)));
    }

    private void DeleteCommand()
    {
        if (Current is not { } entry) return;
        if (IsLast(entry))
        {
            if (UsesOf(entry.Name) is { Count: > 0 } uses) { if (!App.Ask(new Message("Cmd_ConfirmDelete", entry.Name, uses.Sum(u => u.Count), string.Join(", ", uses.Select(u => u.File.Name))))) return; }
            else if (Required.Contains(entry.Name) && !App.Ask(new Message("Cmd_ConfirmRequired", entry.Name))) return;
        }
        _part = -1;
        Edit(() => CommandEdits.Remove(Document, Current!.Block.Line, Current.Block.LastLine));
    }

    // ---- 技を変える ----

    private void AddMove()
    {
        var name = Current?.Name;
        var text = $"[State -1, {name}]\ntype = ChangeState\nvalue = 200\n" + (name is null ? "" : $"triggerall = command = \"{name}\"\n") + "triggerall = statetype != A\ntrigger1 = ctrl";
        var at = CurrentMove is null ? 0 : _move + 1;
        Edit(() =>
        {
            if (CurrentMove is { } m) CommandEdits.Insert(Document, m.Block.LastLine, "\n" + text);
            else if (_now.StatedefLine is { } head) CommandEdits.Insert(Document, head, "\n" + text);
            else CommandEdits.Insert(Document, Document.LineCount, "\n[Statedef -1]\n\n" + text + "\n");
        });
        _move = at;
        Read();
        ShowLine(CurrentMove?.Block.Line);
    }

    private void DeleteMove() => EditMove(m => CommandEdits.Remove(Document, m.Start, m.Block.LastLine));

    private void MoveTo(int to)
    {
        if (to < 0 || to >= _now.Moves.Count) return;
        var from = _move;
        Edit(() => CommandEdits.Move(Document, _now.Moves, from, to));
        _move = to;
        Show();
        ShowLine(CurrentMove?.Block.Line);
    }

    private void AddTriggers((string Key, string Value)[] lines)
    {
        // 「+」は、まだ使っていない番号。
        var next = "trigger" + ((CurrentMove?.Triggers.Select(t => int.TryParse(t.Key["trigger".Length..], out var n) ? n : 0).DefaultIfEmpty().Max() ?? 0) + 1);
        // 後ろから入れると、行がずれない。
        EditMove(m => { foreach (var (key, value) in lines.Reverse()) CommandEdits.AddTrigger(Document, m, key == "+" ? next : key, value); });
    }

    private void OpenState()
    {
        if (!int.TryParse(CurrentMove?.Value, out var number) || _code.Map?.State(number) is not { } state) return;
        _go("code");
        _code.GoToNamed(state.File, state.Line);
    }

    // ---- つかんで並べ替える ----

    private void OnDrag(object sender, MouseEventArgs e)
    {
        var way = e.GetPosition(_moves) - _dragFrom;
        if (e.LeftButton != MouseButtonState.Pressed || !CanEdit || _dragRow < 0) return;
        e.Handled = true;
        if (Math.Abs(way.Y) < 6) return;
        var row = _dragRow;
        _dragRow = -1;
        DragDrop.DoDragDrop(_moves, new DataObject(typeof(CommandView), row), DragDropEffects.Move);
    }

    private void OnDrop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(typeof(CommandView)) is int from && RowAt(e.OriginalSource) is >= 0 and var to) { _move = from; MoveTo(to); }
    }

    private int RowAt(object? hit) => hit is DependencyObject item && ItemsControl.ContainerFromElement(_moves, item) is { } row ? _moves.ItemContainerGenerator.IndexFromContainer(row) : -1;
}
