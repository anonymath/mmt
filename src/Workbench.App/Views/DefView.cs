using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using ICSharpCode.AvalonEdit;
using ICSharpCode.AvalonEdit.Document;
using Microsoft.Win32;
using Workbench.App.Sprites;
using Workbench.Formats;

namespace Workbench.App.Views;

/// <summary>「定義」の画面。入力欄と本文は同じDEFを見ていて、どちらで変えても、もう一方に出る。</summary>
public sealed class DefView
{
    private static readonly string[] Quoted = ["name", "displayname", "author"], Needed = ["cmd", "cns", "st", "sprite", "anim"];
    private static readonly Dictionary<string, string> Extensions = new()
    {
        ["cmd"] = "*.cmd", ["cns"] = "*.cns", ["stcommon"] = "*.cns", ["sprite"] = "*.sff", ["anim"] = "*.air", ["sound"] = "*.snd", ["ai"] = "*.ai", ["intro.storyboard"] = "*.def", ["ending.storyboard"] = "*.def",
    };

    private sealed record Field(string Key, TextBox Box, TextBlock? Mark) { public string Shown { get; set; } = ""; }

    private readonly CodeWorkspace _code;
    private readonly VisualContext _visual;
    private readonly List<Field> _fields = [], _states = [];
    private readonly StackPanel _form = new() { Margin = new Thickness(12, 4, 12, 12) }, _stateRows = new();
    private readonly TextBlock _stateCount = Ui.Plain("DefStateCount"), _checkCount = Ui.Plain("DefCheckCount"), _portraitNote = Ui.Plain();
    private readonly Button _addState;
    private readonly ListBox _checks = Ui.Id(new ListBox { BorderThickness = default, Background = Brushes.Transparent, HorizontalContentAlignment = HorizontalAlignment.Stretch }, "DefChecks");
    private readonly TextEditor _editor;
    private readonly Image _small = Portrait(), _large = Portrait();
    private CodeFile? _file;
    private CharacterFiles? _now;
    private TextBox? _writing;

    public DefView(CodeWorkspace code, VisualContext visual, PaletteSession palettes)
    {
        (_code, _visual) = (code, visual);
        var names = new StackPanel { Margin = new Thickness(8) };
        TextBlock Section(string key)
        {
            var head = Ui.Section(key);
            _form.Children.Add(head);
            names.Children.Add(Ui.Button(key + "Go", () => _form.BringIntoView(new Rect(head.TranslatePoint(new Point(), _form), new Size(1, Math.Max(1, ((ScrollViewer)Fields!).ViewportHeight))))));
            ((Button)names.Children[^1]).SetBinding(ContentControl.ContentProperty, Loc.Bind(key));
            ((Button)names.Children[^1]).HorizontalContentAlignment = HorizontalAlignment.Left;
            return head;
        }
        void Rows(params string[] keys) { foreach (var key in keys) _form.Children.Add(Row(key, _fields)); }

        Section("Def_Info");
        Rows("name", "displayname", "author", "versiondate", "mugenversion", "pal.defaults");
        Section("Def_States");
        _addState = Ui.Lead(Ui.Button("Def_AddState", AddState, "Def_AddStateNote"));
        _addState.HorizontalAlignment = HorizontalAlignment.Left;
        Ui.Fill(_form, _stateCount, _stateRows, _addState);
        Section("Def_Files");
        Rows("cmd", "cns", "stcommon", "sprite", "anim", "sound", "ai");
        Section("Def_Arcade");
        Rows("intro.storyboard", "ending.storyboard");
        var scenes = Ui.Button("Def_EditScenes", () => visual.Go("story"));
        scenes.HorizontalAlignment = HorizontalAlignment.Left;
        _form.Children.Add(scenes);
        (Items, Fields) = (Ui.Scroll(names), Ui.Scroll(_form));

        _editor = NewEditor("DefText");

        var look = new DockPanel { Margin = new Thickness(8, 6, 2, 2) };
        var top = Ui.Stack(Ui.Fill(new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 4) }, _small, _large, Ui.Button("Def_EditColors", () => visual.Go("pal"))), _portraitNote);
        foreach (var button in ((Panel)top.Children[0]).Children.OfType<Button>()) button.VerticalAlignment = VerticalAlignment.Bottom;
        DockPanel.SetDock(top, Dock.Top);
        Appearance = Ui.Fill(look, top, new PaletteListView(palettes) { Margin = default });

        var all = Ui.Button("Def_OtherChecks", () => visual.Go("code"), "Def_OtherChecksNote");
        var bottom = new DockPanel { Margin = new Thickness(8, 6, 2, 2) };
        DockPanel.SetDock(_checkCount, Dock.Top);
        DockPanel.SetDock(all, Dock.Bottom);
        all.HorizontalAlignment = HorizontalAlignment.Left;
        ScrollViewer.SetHorizontalScrollBarVisibility(_checks, ScrollBarVisibility.Disabled);
        Checks = Ui.Fill(bottom, _checkCount, all, _checks);
        _checks.SelectionChanged += (_, _) => { if (_checks.SelectedItem is ListBoxItem { Tag: int line }) ShowLine(line); };

        code.Changed += Connect;
        code.MapChanged += ShowChecks;
        visual.Switched += ShowPortraits;
        visual.SpritesChanged += ShowPortraits;
        visual.ActChanged += ShowPortraits;
        Loc.Current.PropertyChanged += (_, _) => { Refresh(); ShowChecks(); ShowPortraits(); };
        Fields.IsVisibleChanged += (_, _) => Connect();
        Appearance.IsVisibleChanged += (_, _) => ShowPortraits();
        Refresh();
    }

    public FrameworkElement Items { get; }
    public FrameworkElement Fields { get; }
    public FrameworkElement Appearance { get; }
    public FrameworkElement Text => _editor;
    public FrameworkElement Checks { get; }

    private static object Resource(string key) => Application.Current.Resources[key];
    private static Image Portrait() => new() { MaxWidth = 120, MaxHeight = 84, StretchDirection = StretchDirection.DownOnly, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 10, 0), ToolTip = "9000,0 / 9000,1" };

    /// <summary>欄の下に出す、小さな本文。</summary>
    internal static TextEditor NewEditor(string id)
    {
        var editor = Ui.Id(new TextEditor
        {
            ShowLineNumbers = true, Padding = new Thickness(2, 2, 0, 0),
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        }, id);
        editor.Options.EnableHyperlinks = editor.Options.EnableEmailHyperlinks = false;
        editor.Options.HighlightCurrentLine = true;
        AppFonts.Code(editor);
        CodeColors.AddTo(editor);
        return editor;
    }

    /// <summary>今のキャラのDEFにつなぐ。この画面を見るまでは読まない。</summary>
    private void Connect()
    {
        if (!Fields.IsVisible) return;
        var file = _code.Current is { } character ? _code.DefOf(character) : null;
        if (file == _file) return;
        if (_file is not null) _file.Document.TextChanged -= OnText;
        _file = file;
        _editor.Document = file?.Document ?? new TextDocument();
        _editor.IsReadOnly = file is null or { IsReadOnly: true };
        if (file is not null) file.Document.TextChanged += OnText;
        Refresh();
        ShowChecks();
    }

    private void OnText(object? sender, EventArgs e) => Refresh();

    // ---- 入力欄 ----

    private DockPanel Row(string key, List<Field> to)
    {
        var isState = CharacterFiles.StateKeys.Contains(key);
        var name = isState ? new TextBlock { Text = key, Style = (Style)Resource("Sub"), VerticalAlignment = VerticalAlignment.Center } : Ui.Text("Def_" + key);
        (name.Width, name.ToolTip, name.TextWrapping) = (118, key, TextWrapping.Wrap);
        var box = Ui.Id(new TextBox { VerticalAlignment = VerticalAlignment.Center }, "Def_" + key);
        System.Windows.Automation.AutomationProperties.SetLabeledBy(box, name);
        var row = new DockPanel { Margin = new Thickness(0, 0, 0, 5) };
        DockPanel.SetDock(name, Dock.Left);
        row.Children.Add(name);
        TextBlock? mark = null;
        if (isState || Extensions.ContainsKey(key))
        {
            mark = Ui.Id(new TextBlock { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0) }, "DefMark_" + key);
            var choose = Ui.Button("Def_Choose", () => Choose(key));
            Ui.Id(choose, "DefChoose_" + key);
            List<FrameworkElement> right = [choose, mark];
            // 最初の st は必ず要る。
            if (isState)
            {
                var remove = Ui.Button("Pal_Remove", () => DefEdits.Set(_file!.Document, key, null), "Def_RemoveNote");
                Ui.Id(remove, "DefRemove_" + key);
                remove.IsEnabled = key != "st";
                right.Insert(0, remove);
            }
            foreach (var item in right)
            {
                if (item is Button) item.Margin = new Thickness(6, 0, 0, 0);
                DockPanel.SetDock(item, Dock.Right);
                row.Children.Add(item);
            }
        }
        row.Children.Add(box);
        var field = new Field(key, box, mark);
        to.Add(field);
        box.TextChanged += (_, _) => { if (box.Text != field.Shown) Write(field); };
        // 書いている間は触らず、終わってから、DEFに書いた形に直して出す。
        box.LostKeyboardFocus += (_, _) => { _writing = null; Refresh(); };
        return row;
    }

    /// <summary>打つたびに書く。1つの欄に続けて打った分は、1回の「元に戻す」で戻る。</summary>
    private void Write(Field field)
    {
        if (_file is not { IsReadOnly: false } file) return;
        var text = new string([.. field.Box.Text.Where(c => c is not ('"' or ';') && !char.IsControl(c))]).Trim();
        field.Shown = field.Box.Text;
        if (text.Length == 0 && !_now!.Items.ContainsKey(field.Key)) return;
        var isSame = _writing == field.Box;
        _writing = field.Box;
        if (isSame) file.Document.UndoStack.StartContinuedUndoGroup(); else file.Document.UndoStack.StartUndoGroup();
        try { DefEdits.Set(file.Document, field.Key, Quoted.Contains(field.Key) ? $"\"{text}\"" : text); }
        finally { file.Document.UndoStack.EndUndoGroup(); }
    }

    private void Refresh()
    {
        _form.IsEnabled = _file is { IsReadOnly: false };
        _now = _file is not null && _code.Current is { } character ? CodeWorkspace.NowFiles(character) : null;
        var keys = CharacterFiles.StateKeys.Where(k => k == "st" || _now?.Items.ContainsKey(k) == true).ToList();
        if (!keys.SequenceEqual(_states.Select(f => f.Key)))
        {
            _states.Clear();
            _stateRows.Children.Clear();
            foreach (var key in keys) _stateRows.Children.Add(Row(key, _states));
        }
        _stateCount.Text = Loc.Current.Format("Def_StateCount", keys.Count, CharacterFiles.StateKeys.Length);
        _addState.IsEnabled = keys.Count < CharacterFiles.StateKeys.Length;
        foreach (var field in _fields.Concat(_states))
        {
            var value = _now?.Items.GetValueOrDefault(field.Key)?.Value ?? "";
            if (Quoted.Contains(field.Key)) value = value.Trim('"');
            if (_writing != field.Box) { field.Shown = value; field.Box.Text = value; }
            if (field.Mark is { } mark) ShowMark(mark, field.Key, value);
        }
    }

    private void ShowMark(TextBlock mark, string key, string value)
    {
        var name = _now?.Named(key);
        var (text, note, color) = _now is null || value.Length == 0 && !Needed.Contains(key) ? ("", null, "SubFore")
            : name is null ? (Loc.Current["Def_Needed"], null, "Red")
            : name != value ? (Loc.Current["Def_Space"], Loc.Current["Def_SpaceNote"], "Red")
            : _now.Find(name) is null ? (Loc.Current["Def_Missing"], null, "Red")
            : CharacterFiles.StateKeys.Contains(key) && !_now.HasStates(name) ? (Loc.Current["Def_Empty"], Loc.Current["Why_file.empty"].Replace("{0}", name), "Red") : ("✓", Loc.Current["Def_Found"], "SubFore");
        (mark.Text, mark.ToolTip, mark.Foreground) = (text, note, (Brush)Resource(color));
    }

    // ---- ファイルを選ぶ ----

    private void AddState()
    {
        var used = _states.ConvertAll(f => Array.IndexOf(CharacterFiles.StateKeys, f.Key));
        // 最後の番号の次。最後まで使っていれば、途中の空き。
        var next = Enumerable.Range(0, CharacterFiles.StateKeys.Length).Where(i => !used.Contains(i)).OrderBy(i => i > used.Max() ? 0 : 1).First();
        Choose(CharacterFiles.StateKeys[next]);
    }

    private void Choose(string key)
    {
        if (_file is not { IsReadOnly: false } file || _now is not { } now) return;
        var isState = CharacterFiles.StateKeys.Contains(key);
        var filter = isState ? Words.Current == Words.For(EngineKind.Ikemen) ? "*.cns;*.st;*.zss" : "*.cns;*.st" : Extensions[key];
        var dialog = new OpenFileDialog { Filter = $"{filter}|{filter}|*.*|*.*", CheckFileExists = !isState, InitialDirectory = now.Named(key) is { } old && now.Find(old) is { } at ? Path.GetDirectoryName(Path.GetFullPath(at)) : now.Folder };
        if (dialog.ShowDialog() != true) return;
        var name = NameFrom(now.Folder, dialog.FileName) ?? NameFrom(_code.Current!.DataFolder, dialog.FileName);
        var path = name is null ? Path.Combine(now.Folder, name = Path.GetFileName(dialog.FileName)) : dialog.FileName;
        if (!CharacterFiles.IsUsableName(name)) { VisualContext.Say("Pal_BadName"); return; }
        try
        {
            if (path != dialog.FileName)
            {
                if (File.Exists(path)) { VisualContext.Say("Pal_NameTaken", name); return; }
                if (!App.Ask(new Message("Def_ConfirmCopy", name))) return;
                File.Copy(dialog.FileName, path);
            }
            else if (!File.Exists(path))
            {
                if (!App.Ask(new Message("Def_ConfirmNew", name))) return;
                // 本体は、コントローラーのあるステートが1つもないファイルでは起動しない (実測、survey_empty.py)。
                var number = Enumerable.Range(9000, 10000).First(n => now.Statedef(n) is null);
                File.WriteAllText(path, ScriptFile.Is(path) ? $"[StateDef {number}; type: S;]\r\n" : $"[Statedef {number}]\r\ntype = S\r\n\r\n[State {number}, 0]\r\ntype = Null\r\ntrigger1 = 1\r\n");
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { VisualContext.Say("Code_SaveFailed", path, e.Message); return; }
        _writing = null;
        DefEdits.Set(file.Document, key, name);
    }

    /// <summary>フォルダーの中にあれば、そこから見た名前。</summary>
    internal static string? NameFrom(string folder, string path) => Path.GetRelativePath(folder, path) is var name && !Path.IsPathRooted(name) && !name.StartsWith("..") ? name.Replace('\\', '/') : null;

    // ---- 見た目と点検 ----

    private void ShowPortraits()
    {
        if (!Appearance.IsVisible) return;
        ImageSource? Of(int number) => _visual.Sprites?.Find(9000, number) is { } s ? Pictures.Of(s.Image, _visual.ColorsOf(s)) : null;
        (_small.Source, _large.Source) = (Of(0), Of(1));
        var missing = new[] { (_small, "9000,0"), (_large, "9000,1") }.Where(p => p.Item1.Source is null).Select(p => p.Item2).ToList();
        _portraitNote.Text = _visual.Character is not { } c ? "" : c.IsReadingSprites ? Loc.Current["Code_Reading"] : c.SpriteProblem?.ToString() ?? (missing.Count > 0 ? Loc.Current.Format("Def_NoPortrait", string.Join(" / ", missing)) : "");
        _portraitNote.Visibility = _portraitNote.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ShowChecks()
    {
        var found = _code.Current is { Findings: { } all } c ? all.FindAll(f => CodeWorkspace.Same(f.File, Path.GetFileName(c.DefPath))) : null;
        _checkCount.Text = _code.Current is null ? "" : found is null ? Loc.Current["Aid_Checking"] : Loc.Current.Format("Def_CheckCount", found.Count);
        _checks.Items.Clear();
        foreach (var f in found ?? [])
        {
            var (why, fix) = (Loc.Current.Format("Why_" + f.Rule, f.Values), Loc.Current.Format("Fix_" + f.Rule, f.Values));
            var place = f.Line is { } line ? Loc.Current.Format("Def_Line", line) + "  " : "";
            _checks.Items.Add(new ListBoxItem { Style = (Style)Resource("ListItem"), Tag = f.Line, Content = new TextBlock { Text = place + why, TextWrapping = TextWrapping.Wrap }, ToolTip = $"{why}\n{Loc.Current["Err_Fix"]}: {fix}" });
        }
    }

    private void ShowLine(int line)
    {
        if (_file is null) return;
        var at = _editor.Document.GetLineByNumber(Math.Clamp(line, 1, _editor.Document.LineCount));
        _editor.CaretOffset = at.Offset;
        _editor.ScrollToLine(at.LineNumber);
    }
}
