using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using ICSharpCode.AvalonEdit;
using ICSharpCode.AvalonEdit.Document;
using ICSharpCode.AvalonEdit.Folding;
using Workbench.App.Sprites;
using Workbench.Formats;

namespace Workbench.App.Views;

/// <summary>コードの編集欄1つ。使っている欄は、今見ているキャラとファイルに合わせて替わる。使っていない欄は、自分のファイルを出し続ける。</summary>
public partial class CodeView : UserControl
{
    private const int FoundLimit = 20000;
    private readonly CodeWorkspace _code;
    private readonly MatchHost _match;
    private readonly CodeArea _area;
    private readonly CodeBacks _backs = new();
    private readonly DispatcherTimer _findTimer;
    private FoldingManager? _folding;
    private CodeFile? _file;
    private CharacterMap? _foldedFrom;
    private int? _followed;
    private List<(string File, bool IsCurrent)> _tabs = [];

    public CodeView(CodeWorkspace code, MatchHost match, CodeArea area)
    {
        InitializeComponent();
        (_code, _match, _area) = (code, match, area);
        Editor.Options.ConvertTabsToSpaces = false;
        Editor.Options.EnableHyperlinks = Editor.Options.EnableEmailHyperlinks = false;
        Editor.Options.HighlightCurrentLine = true;
        Editor.Options.AllowScrollBelowDocument = true;
        Editor.TextArea.TextView.BackgroundRenderers.Add(_backs);
        CodeColors.AddTo(Editor);
        AppColors.Changed += DressFolds;
        Editor.TextArea.Caret.PositionChanged += (_, _) => CaretMoved?.Invoke();
        _ = new CodeCompletion(Editor, () => Map);
        Editor.ContextMenu = CreateMenu();
        Editor.PreviewKeyDown += OnEditorKey;
        // 読んだり書いたりしている間に、別の場所へ動かさない。
        Editor.TextArea.PreviewMouseLeftButtonDown += (_, _) => Follow.IsChecked = false;
        Editor.TextArea.TextEntering += (_, _) => Follow.IsChecked = false;
        _findTimer = new DispatcherTimer(TimeSpan.FromMilliseconds(180), DispatcherPriority.Background, (_, _) => { _findTimer!.Stop(); ShowFound(); }, Dispatcher) { IsEnabled = false };
        code.Changed += Refresh;
        code.MapChanged += OnMapChanged;
        code.Moved += OnMoved;
        match.Changed += OnMatchChanged;
        Loc.Current.PropertyChanged += OnLanguage;
        Loaded += (_, _) => Dispatcher.BeginInvoke(DispatcherPriority.Background, ShowPending);
        Follow.Checked += (_, _) => { _followed = null; ShowRunning(); };
        PreviewMouseDown += (_, _) => _area.Use(this);
        GotKeyboardFocus += (_, _) => _area.Use(this);
        foreach (var (key, mark, act) in new (string, string, Action)[] { ("Code_FindBar", "🔍", () => FindBar.Visibility = FindBar.IsVisible ? Visibility.Collapsed : Visibility.Visible), ("Code_SplitRight", "◫", () => _area.Split(this, below: false)), ("Code_SplitBelow", "⊟", () => _area.Split(this, below: true)), ("Code_CloseSplit", "×", () => _area.Close(this)) })
        {
            var button = Ui.Mark(mark, key, act);
            button.Margin = new Thickness(0, 0, 4, 0);
            SplitButtons.Children.Add(button);
        }
    }

    /// <summary>閉じた欄が、知らせを受け続けないようにする。</summary>
    public void Release()
    {
        AppColors.Changed -= DressFolds;
        KeepPlace();
        _code.Changed -= Refresh;
        _code.MapChanged -= OnMapChanged;
        _code.Moved -= OnMoved;
        _match.Changed -= OnMatchChanged;
        Loc.Current.PropertyChanged -= OnLanguage;
        if (_folding is not null) FoldingManager.Uninstall(_folding);
        _folding = null;
    }

    private void OnLanguage(object? sender, System.ComponentModel.PropertyChangedEventArgs e) { Refresh(); ShowFound(); }
    private void OnMoved(int line, bool focus) { if (IsActive) MoveTo(line, focus); }

    private bool _many;
    private bool IsActive => _area.Active == this;
    public OpenCharacter? Character { get; private set; }
    public CodeFile? File => _file;
    private CharacterMap? Map => Character?.Map;

    /// <param name="many">ほかにも欄があるか。</param>
    public void ShowState(bool active, bool many)
    {
        if (FileId is not null) return;
        Top.BorderBrush = (Brush)FindResource(active && many ? "Accent" : "Line");
        SplitButtons.Children[^1].Visibility = many ? Visibility.Visible : Visibility.Collapsed;
        // 分けると狭いので、検索の列は使う時だけ出す。
        if (many != _many) FindBar.Visibility = many ? Visibility.Collapsed : Visibility.Visible;
        _many = many;
    }

    public void SetFile(OpenCharacter character, CodeFile file) { Character = character; Show(file); }

    /// <summary>ファイル1つだけのウインドウなら、その名前。</summary>
    public string? FileId { get; private set; }
    public string Title => _file is { } file ? file.Name + (file.IsChanged ? " *" : "") : "";

    /// <summary>このファイルだけを見せ続ける。</summary>
    public void BeFile(string id, OpenCharacter character, CodeFile file)
    {
        FileId = id;
        // 検索のボタンだけを残す。
        foreach (UIElement button in SplitButtons.Children) if (button != SplitButtons.Children[0]) button.Visibility = Visibility.Collapsed;
        FindBar.Visibility = Visibility.Collapsed;
        SetFile(character, file);
    }

    public void Close() => _area.CloseFile(this);

    public void StopFollowing() => Follow.IsChecked = false;

    public event Action? CaretMoved;

    public (int Line, int Column) Caret => (Editor.TextArea.Caret.Line, Editor.TextArea.Caret.Column);
    public string SelectedText => Editor.SelectedText;

    /// <summary>カーソルのある行のステート。</summary>
    public StateEntry? CaretState => _file is { } f && Map is { } map && NameOf(f.Path) is { } name ? map.StateAt(name, Caret.Line) : null;

    private string? NameOf(string path) => Map?.Parts.Find(p => p.Path is { } at && CodeWorkspace.Same(System.IO.Path.GetFullPath(at), path))?.File;

    public void Refresh()
    {
        if (FileId is not null) { if (_code.Characters.Contains(Character!)) Show(_file); return; }
        // 使っていない欄も、キャラを閉じた時は今のキャラに替える。
        if (IsActive || Character is null || !_code.Characters.Contains(Character)) Character = _code.Current;
        else if (_file is not null) { Show(_file); return; }
        Show(_code.CurrentFile);
    }

    private void Show(CodeFile? file)
    {
        Body.Visibility = file is null ? Visibility.Collapsed : Visibility.Visible;
        Empty.Visibility = file is null ? Visibility.Visible : Visibility.Collapsed;
        if (file != _file) SwitchTo(file);
        ShowTabs();
        _backs.Cause = file?.Marked;
        Notice.Text = file is null ? "" : file.IsReadOnly ? Loc.Current["Code_Shared"] : "";
        NoticeBar.Visibility = Notice.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        CaretMoved?.Invoke();
    }

    /// <summary>今の場所を、ファイルの方に控える。</summary>
    public void KeepPlace() { if (_file is { } file) (file.Caret, file.Scroll) = (Editor.CaretOffset, Editor.VerticalOffset); }

    private void SwitchTo(CodeFile? file)
    {
        KeepPlace();
        if (_folding is not null) FoldingManager.Uninstall(_folding);
        (_folding, _file, _foldedFrom, _backs.Found) = (null, file, null, null);
        Editor.Document = file?.Document ?? new TextDocument();
        if (file is null) return;
        Editor.IsReadOnly = file.IsReadOnly;
        Editor.CaretOffset = Math.Min(file.Caret, file.Document.TextLength);
        Editor.ScrollToVerticalOffset(file.Scroll);
        _folding = FoldingManager.Install(Editor.TextArea);
        DressFolds();
        ShowFolds();
        if (Find.Text.Length > 0) ShowFound();
    }

    /// <summary>この部品は固めたブラシしか使えないので、色が変わるたびに渡し直す。</summary>
    private void DressFolds()
    {
        static Brush Of(string name) => CodeColors.Frozen(AppColors.Code(name));
        foreach (var margin in Editor.TextArea.LeftMargins.OfType<FoldingMargin>())
            (margin.FoldingMarkerBackgroundBrush, margin.FoldingMarkerBrush, margin.SelectedFoldingMarkerBackgroundBrush, margin.SelectedFoldingMarkerBrush) = (Of("PanelBack"), Of("SubFore"), Of("Raise"), Of("Accent"));
    }

    // ---- ファイルの見出し ----

    private void ShowTabs()
    {
        if (FileId is not null) return;
        var character = Character;
        // 共通のファイルや、一覧にないファイルは、開いた時だけ出す。
        var parts = character?.Map?.Parts.Where(p => p.Path is not null && (!p.IsShared || character.Files.Exists(f => CodeWorkspace.Same(f.Path, System.IO.Path.GetFullPath(p.Path))))).Select(p => System.IO.Path.GetFullPath(p.Path!)).ToList() ?? [];
        parts.AddRange(character?.Files.Select(f => f.Path).Where(p => !parts.Contains(p, StringComparer.OrdinalIgnoreCase)) ?? []);
        var tabs = parts.Distinct(StringComparer.OrdinalIgnoreCase).Select(p => (p + (character!.Files.Find(f => CodeWorkspace.Same(f.Path, p)) is { IsChanged: true } ? " *" : ""), CodeWorkspace.Same(p, _file?.Path ?? ""))).ToList();
        if (tabs.SequenceEqual(_tabs)) return;
        _tabs = tabs;
        Tabs.Children.RemoveRange(0, Tabs.Children.Count - 1); // 最後は分割のボタン
        foreach (var (title, isCurrent) in tabs)
        {
            var path = title.EndsWith(" *") ? title[..^2] : title;
            var button = new RadioButton
            {
                Style = (Style)FindResource("ScreenButton"), Content = System.IO.Path.GetFileName(title), ToolTip = path, IsChecked = isCurrent, GroupName = "file" + GetHashCode(), Margin = new Thickness(0, 0, 4, 3),
            };
            System.Windows.Automation.AutomationProperties.SetAutomationId(button, "File_" + System.IO.Path.GetFileName(path));
            button.Checked += (_, _) => { Follow.IsChecked = false; _area.Use(this); _code.OpenFile(path); };
            // 引き出すと、そのファイルだけのウインドウになる。
            _area.Docks?.LetDrag(button, _ => Docks.FileId(character!.DefPath, path));
            button.MouseDoubleClick += (_, _) => _area.OpenWindow(character!, path);
            var alone = Ui.Item("Code_FileWindow", () => _area.OpenWindow(character!, path));
            button.ContextMenu = new ContextMenu { Items = { Ui.Id(alone, "Code_FileWindow") } };
            Tabs.Children.Insert(Tabs.Children.Count - 1, button);
        }
    }

    // ---- 折りたたみ ----

    private void OnMapChanged()
    {
        ShowTabs();
        ShowFolds();
        ShowRunning();
        if (AllFiles.IsChecked == true) ShowFound();
        CaretMoved?.Invoke();
    }

    private void ShowFolds()
    {
        if (_folding is null || _file is null || Map is not { } map || map == _foldedFrom || NameOf(_file.Path) is not { } name) return;
        var (document, blocks) = (_file.Document, map.Files.Blocks(name));
        // 調べている間に行が増減した。もうすぐ新しい結果が届く。
        if (map.Files.Lines(name).Length != document.LineCount) return;
        _foldedFrom = map;
        List<NewFolding> folds = [];
        NewFolding? state = null;
        foreach (var block in blocks)
        {
            var start = document.GetLineByNumber(block.Line).EndOffset;
            var end = document.GetLineByNumber(block.LastLine).EndOffset;
            if (block.IsStatedef) folds.Add(state = new NewFolding(start, end));
            else if (state is not null) state.EndOffset = end;
            if (!block.IsStatedef && end > start) folds.Add(new NewFolding(start, end));
        }
        _folding.UpdateFoldings(folds.Where(f => f.EndOffset > f.StartOffset), -1);
    }

    private void SetFolds(Func<FoldingSection, bool> fold)
    {
        if (_folding is null) return;
        foreach (var section in _folding.AllFoldings) section.IsFolded = fold(section);
    }

    private bool IsStatedef(FoldingSection section) => _file!.Document.GetText(_file.Document.GetLineByOffset(section.StartOffset)).TrimStart().StartsWith("[statedef", StringComparison.OrdinalIgnoreCase);

    // ---- 移動 ----

    private Action? _pending;

    private void MoveTo(int line, bool focus)
    {
        // 見えていない画面ではスクロールできないので、出てきた時に行う。
        if (!IsLoaded || Editor.ActualHeight == 0) { _pending = () => MoveTo(line, focus); return; }
        _backs.Cause = _file?.Marked;
        var document = Editor.Document;
        line = Math.Clamp(line, 1, document.LineCount);
        var target = document.GetLineByNumber(line);
        if (_folding is not null) foreach (var section in _folding.GetFoldingsContaining(target.Offset)) section.IsFolded = false;
        Editor.CaretOffset = target.Offset;
        Editor.TextArea.ClearSelection();
        Editor.ScrollToVerticalOffset(Math.Max(0, Editor.TextArea.TextView.GetVisualTopByDocumentLine(line) - Editor.ViewportHeight * .3));
        Editor.ScrollToHorizontalOffset(0);
        if (focus) Dispatcher.BeginInvoke(DispatcherPriority.Input, () => Editor.TextArea.Focus());
        Editor.TextArea.TextView.InvalidateLayer(ICSharpCode.AvalonEdit.Rendering.KnownLayer.Selection);
    }

    private void ShowPending()
    {
        var pending = _pending;
        _pending = null;
        Editor.UpdateLayout();
        pending?.Invoke();
        ShowRunning();
    }

    // ---- 実行中のステート ----

    private void OnMatchChanged() { if (this.IsSeen()) ShowRunning(); }

    private void ShowRunning()
    {
        if (_file is null || Map is not { } map) return;
        var (all, selected) = RunningStates.Of(_match, _code, Character);
        var name = NameOf(_file.Path);
        var lines = new Dictionary<int, bool>();
        foreach (var number in all)
            if (map.State(number) is { } entry && CodeWorkspace.Same(entry.File, name ?? "")) lines[entry.Line] = number == selected;
        if (lines.Count != _backs.Running.Count || lines.Except(_backs.Running).Any())
        {
            _backs.Running = lines;
            Editor.TextArea.TextView.InvalidateLayer(ICSharpCode.AvalonEdit.Rendering.KnownLayer.Selection);
        }
        if (Follow.IsChecked != true || selected == _followed) return;
        _followed = selected;
        if (selected is not { } state || map.State(state) is not { } now) return;
        if (IsActive) { _code.GoToNamed(now.File, now.Line, focus: false); return; }
        // ほかの欄で書いている間も、この欄だけで追う。
        if (_code.FileOf(Character!, now.File) is not { } file) return;
        if (file != _file) Show(file);
        MoveTo(now.Line, focus: false);
    }

    // ---- 検索と置換 ----

    private static List<int> Search(string text, string word)
    {
        List<int> found = [];
        if (word.Length == 0) return found;
        for (var at = text.IndexOf(word, StringComparison.OrdinalIgnoreCase); at >= 0 && found.Count < FoundLimit; at = text.IndexOf(word, at + word.Length, StringComparison.OrdinalIgnoreCase)) found.Add(at);
        return found;
    }

    private void ShowFound()
    {
        if (_file is null) return;
        var word = Find.Text;
        var here = Search(_file.Document.Text, word);
        var segments = new TextSegmentCollection<TextSegment>(_file.Document);
        foreach (var at in here) segments.Add(new TextSegment { StartOffset = at, Length = word.Length });
        _backs.Found = word.Length == 0 ? null : segments;
        Editor.TextArea.TextView.InvalidateLayer(ICSharpCode.AvalonEdit.Rendering.KnownLayer.Selection);
        var count = AllFiles.IsChecked == true ? Matches(word).Sum(m => m.Count) : here.Count;
        FindCount.Text = word.Length == 0 ? "" : Loc.Current.Format(count >= FoundLimit ? "Code_FoundMany" : "Code_Found", count);
        ReplaceOne.IsEnabled = !_file.IsReadOnly;
    }

    /// <summary>検索の対象になるファイルと、当たった数。共通のファイルは数えない。</summary>
    private List<(string Path, int Count)> Matches(string word)
    {
        if (Character is not { Map: { } map } character || word.Length == 0) return [];
        List<(string, int)> result = [];
        foreach (var path in map.Parts.Where(p => p is { Path: not null, IsShared: false }).Select(p => System.IO.Path.GetFullPath(p.Path!)).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var count = character.Files.Find(f => CodeWorkspace.Same(f.Path, path)) is { } open ? Search(open.Document.Text, word).Count
                : map.Files.Lines(map.Parts.Find(p => p.Path is { } at && CodeWorkspace.Same(System.IO.Path.GetFullPath(at), path))!.File).Sum(l => Search(l, word).Count);
            if (count > 0) result.Add((path, count));
        }
        return result;
    }

    private void Go(bool forward)
    {
        if (_file is null || Find.Text.Length == 0) return;
        _area.Use(this);
        Follow.IsChecked = false;
        var found = Search(_file.Document.Text, Find.Text);
        var from = forward ? Editor.SelectionStart + Math.Min(1, Editor.SelectionLength) : Editor.SelectionStart;
        var index = forward ? found.FindIndex(at => at >= from) : found.FindLastIndex(at => at < from);
        if (index < 0 && AllFiles.IsChecked == true && Matches(Find.Text) is { Count: > 0 } files)
        {
            // 次のファイルへ。最後まで行ったら最初のファイルに戻る。
            var now = files.FindIndex(f => CodeWorkspace.Same(f.Path, _file.Path));
            var next = files[((now < 0 ? forward ? -1 : 0 : now) + (forward ? 1 : files.Count - 1) + files.Count) % files.Count];
            if (_code.OpenFile(next.Path) is null) return;
            found = Search(_file.Document.Text, Find.Text);
        }
        if (found.Count == 0) return;
        if (index < 0) index = forward ? 0 : found.Count - 1;
        SelectFound(found[index]);
    }

    private void SelectFound(int at)
    {
        MoveTo(Editor.Document.GetLineByOffset(at).LineNumber, focus: false);
        Editor.Select(at, Find.Text.Length);
        Editor.TextArea.Caret.BringCaretToView();
    }

    private void OnReplaceOne(object sender, RoutedEventArgs e)
    {
        if (_file is null or { IsReadOnly: true } || Find.Text.Length == 0) return;
        if (Editor.SelectedText.Equals(Find.Text, StringComparison.OrdinalIgnoreCase))
        {
            var at = Editor.SelectionStart;
            _file.Document.Replace(at, Editor.SelectionLength, ReplaceWith.Text);
            Editor.Select(at + ReplaceWith.Text.Length, 0);
        }
        Go(forward: true);
        ShowFound();
    }

    private void OnReplaceAll(object sender, RoutedEventArgs e)
    {
        if (_file is null || Find.Text.Length == 0) return;
        _area.Use(this);
        var word = Find.Text;
        var files = AllFiles.IsChecked == true ? Matches(word) : _file.IsReadOnly ? [] : [(_file.Path, Search(_file.Document.Text, word).Count)];
        var total = files.Sum(f => f.Count);
        if (total == 0) return;
        if (files.Count > 1 && !App.Ask(new Message("Code_ConfirmReplace", files.Count, total))) return;
        var (back, done) = (_file.Path, 0);
        foreach (var (path, _) in files)
        {
            if (_code.OpenFile(path) is not { IsReadOnly: false } file) continue;
            using (file.Document.RunUpdate())
                foreach (var at in Enumerable.Reverse(Search(file.Document.Text, word)))
                {
                    file.Document.Replace(at, word.Length, ReplaceWith.Text);
                    done++;
                }
        }
        _code.OpenFile(back);
        ShowFound();
        FindCount.Text = Loc.Current.Format("Code_Replaced", done);
    }

    private void OnFindChanged(object sender, TextChangedEventArgs e) { _findTimer?.Stop(); _findTimer?.Start(); }
    private void OnFindScope(object sender, RoutedEventArgs e) => ShowFound();
    private void OnNext(object sender, RoutedEventArgs e) => Go(forward: true);
    private void OnPrevious(object sender, RoutedEventArgs e) => Go(forward: false);

    private void OnFindKey(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) { Go(!Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)); e.Handled = true; }
        else if (e.Key == Key.Escape) { Find.Text = ""; Editor.TextArea.Focus(); e.Handled = true; }
    }

    // ---- 操作 ----

    private void OnEditorKey(object sender, KeyEventArgs e)
    {
        switch (Shortcuts.Current.Find(e))
        {
            case "Find": StartFind(); break;
            case "Next": Go(forward: true); break;
            case "Previous": Go(forward: false); break;
            case "Comment": ToggleComment(); break;
            default: return;
        }
        e.Handled = true;
    }

    public void StartFind()
    {
        if (Editor.SelectionLength > 0 && !Editor.SelectedText.Contains('\n')) Find.Text = Editor.SelectedText;
        FindBar.Visibility = Visibility.Visible;
        Find.Focus();
        Find.SelectAll();
    }

    public void Undo() { if (Editor.CanUndo) Editor.Undo(); }
    public void Redo() { if (Editor.CanRedo) Editor.Redo(); }

    /// <summary>選んだ行の頭に ; を付ける。すべてに付いていれば外す。</summary>
    public void ToggleComment()
    {
        if (_file is null or { IsReadOnly: true }) return;
        var document = _file.Document;
        var first = document.GetLineByOffset(Editor.SelectionStart).LineNumber;
        var end = Editor.SelectionStart + Editor.SelectionLength;
        var last = document.GetLineByOffset(end);
        var until = last.LineNumber > first && last.Offset == end ? last.LineNumber - 1 : last.LineNumber;
        var lines = Enumerable.Range(first, until - first + 1).Select(document.GetLineByNumber).Where(l => document.GetText(l).Trim().Length > 0).ToList();
        var mark = ScriptFile.Is(_file.Path) ? "#" : ";";
        var remove = lines.TrueForAll(l => document.GetText(l).StartsWith(mark));
        using (document.RunUpdate())
            foreach (var line in Enumerable.Reverse(lines))
                if (remove) document.Remove(line.Offset, 1);
                else document.Insert(line.Offset, mark);
    }

    private ContextMenu CreateMenu()
    {
        var menu = new ContextMenu();
        void Add(string key, string shortcut, Action action)
        {
            var item = new MenuItem { InputGestureText = shortcut };
            item.SetBinding(HeaderedItemsControl.HeaderProperty, Loc.Bind(key));
            item.Click += (_, _) => action();
            menu.Items.Add(item);
        }
        foreach (var fill in new Action[] { () => FillEdit(Add), () => FillFolds(Add) }) { if (menu.Items.Count > 0) menu.Items.Add(new Separator()); fill(); }
        return menu;
    }

    /// <summary>カーソルの行に書かれた番号の、アニメか絵を見せる。</summary>
    private void ShowPicture()
    {
        if (_file is null) return;
        var line = CharacterFiles.Code(Editor.Document.GetText(Editor.Document.GetLineByNumber(Caret.Line)));
        if (AirBlock.Parse(line) is { } element) { _area.ShowSprite?.Invoke(element.Group, element.Number); return; }
        if (ScriptFile.Is(_file.Path) && ScriptAnim().Match(line) is { Success: true } s && int.TryParse(s.Groups[1].Value, out var written)) { _area.ShowAnim?.Invoke(written); return; }
        if (AnimForm().Match(line) is { Success: true } m && int.TryParse(m.Groups[1].Value, out var number)) { _area.ShowAnim?.Invoke(number); return; }
        // ChangeAnim の value。
        if (ValueForm().Match(line) is { Success: true } v && int.TryParse(v.Groups[1].Value, out number) && IsAnimController()) { _area.ShowAnim?.Invoke(number); return; }
        App.ShowProblem(new Message("Code_NoPicture"));
    }

    [System.Text.RegularExpressions.GeneratedRegex(@"(?:\banim|changeanim2?\s*\{\s*value)\s*:\s*[FfSs]?(\d+)", System.Text.RegularExpressions.RegexOptions.IgnoreCase)] private static partial System.Text.RegularExpressions.Regex ScriptAnim();

    private bool IsAnimController()
    {
        var document = Editor.Document;
        string Code(int n) => CharacterFiles.Code(document.GetText(document.GetLineByNumber(n))).Trim();
        var first = Caret.Line;
        while (first > 1 && !Code(first).StartsWith('[')) first--;
        for (var n = first + 1; n <= document.LineCount && !Code(n).StartsWith('['); n++)
            if (TypeForm().IsMatch(Code(n))) return true;
        return false;
    }

    [System.Text.RegularExpressions.GeneratedRegex(@"(?:^|\W)anim(?:\s*,\s*\d+)?\s*=\s*[FfSs]?(\d+)|begin\s+action\s+(?<1>\d+)", System.Text.RegularExpressions.RegexOptions.IgnoreCase)] private static partial System.Text.RegularExpressions.Regex AnimForm();
    [System.Text.RegularExpressions.GeneratedRegex(@"^\s*value\s*=\s*(\d+)", System.Text.RegularExpressions.RegexOptions.IgnoreCase)] private static partial System.Text.RegularExpressions.Regex ValueForm();
    [System.Text.RegularExpressions.GeneratedRegex(@"^type\s*=\s*changeanim2?\s*$", System.Text.RegularExpressions.RegexOptions.IgnoreCase)] private static partial System.Text.RegularExpressions.Regex TypeForm();

    /// <summary>編集のメニュー。右クリックと、窓の上のメニューの両方に出す。</summary>
    public void FillEdit(Action<string, string, Action> add)
    {
        add("Code_ShowPicture", "", ShowPicture);
        add("Tool_Undo", Shortcuts.Current["Undo"], Undo);
        add("Edit_Redo", Shortcuts.Current["Redo"], Redo);
        add("Edit_Cut", "Ctrl+X", () => Editor.Cut());
        add("Edit_Copy", "Ctrl+C", () => Editor.Copy());
        add("Edit_Paste", "Ctrl+V", () => Editor.Paste());
        add("Edit_SelectAll", "Ctrl+A", () => Editor.SelectAll());
        add("Edit_Find", Shortcuts.Current["Find"], StartFind);
        add("Edit_Comment", Shortcuts.Current["Comment"], ToggleComment);
    }

    public void FillFolds(Action<string, string, Action> add)
    {
        add("Code_FoldAll", "", () => SetFolds(IsStatedef));
        add("Code_FoldOthers", "", () => SetFolds(s => IsStatedef(s) && !(s.StartOffset <= Editor.CaretOffset + Editor.Document.GetLineByOffset(Editor.CaretOffset).Length && Editor.CaretOffset <= s.EndOffset)));
        add("Code_Unfold", "", () => SetFolds(_ => false));
    }

    // ---- 挿入 ----

    /// <summary>コントローラー1つを、カーソルのあるコントローラーの後ろに加える。</summary>
    public void Insert(Word controller)
    {
        var text = new StringBuilder($"[State {CaretState?.Number ?? 0}, {controller.Name}]\ntype = {controller.Name}\ntrigger1 = Time = 0\n");
        foreach (var (key, value) in controller.Needed) text.Append($"{key} = {value}\n");
        InsertBlock(text.ToString());
        // すぐに条件を書けるようにする。
        var at = Editor.Document.Text.IndexOf("Time = 0", Editor.CaretOffset, StringComparison.Ordinal);
        if (at >= 0) Editor.Select(at, 8);
    }

    /// <summary>[Statedef] で始まる文は今のステートの後ろに、それ以外は今の [State] の後ろに入れる。</summary>
    public void InsertBlock(string text)
    {
        if (_file is null) return;
        if (_file.IsReadOnly) { App.ShowProblem(new Message("Code_Shared")); return; }
        if (ScriptFile.Is(_file.Path)) text = ScriptFile.FromCns(text);
        Follow.IsChecked = false;
        var document = _file.Document;
        var isState = text.TrimStart().StartsWith("[statedef", StringComparison.OrdinalIgnoreCase);
        // ZSSは、コントローラーや条件の途中に入れると壊れる。カーソルを含むいちばん外側のものの後ろに入れる。
        if (ScriptFile.Is(_file.Path) && !isState && ScriptEnd() is { } after) Editor.TextArea.Caret.Line = after;
        // 今の行から次の見出しまでで、最後に中身のある行。
        var last = Editor.TextArea.Caret.Line;
        for (var n = last; n <= document.LineCount; n++)
        {
            var line = CharacterFiles.Code(document.GetText(document.GetLineByNumber(n)), _file.Path).Trim();
            if (ScriptFile.Is(_file.Path) && !isState && n > last) break;
            if (n > Editor.TextArea.Caret.Line && line.StartsWith(isState ? "[statedef" : "[", StringComparison.OrdinalIgnoreCase)) break;
            if (line.Length > 0) last = n;
        }
        var newline = TextUtilities.GetNewLineFromDocument(document, last);
        var at = document.GetLineByNumber(last);
        var body = text.TrimEnd('\r', '\n').Replace("\r\n", "\n").Replace("\n", newline);
        // 次の行がすでに空いていれば、空行を重ねない。
        var gap = last < document.LineCount && document.GetText(document.GetLineByNumber(last + 1)).Trim().Length > 0 ? newline : "";
        var lead = at.Length == 0 && last == 1 ? "" : newline + newline;
        document.Insert(at.EndOffset, lead + body + gap);
        MoveTo(last + (lead.Length > 0 ? 2 : 0), focus: true);
    }

    /// <summary>カーソルを含む、いちばん外側の文の最後の行。</summary>
    private int? ScriptEnd()
    {
        var line = Editor.TextArea.Caret.Line;
        return new ScriptFile(CharacterFiles.Split(_file!.Document.Text)).Blocks.Find(b => b.Line <= line && line <= b.LastLine)?.LastLine;
    }

    /// <summary>まだ使っていないステートの番号。今のステートから後ろを探す。</summary>
    public int FreeState()
    {
        var used = Map?.States.Select(s => s.Number).ToHashSet() ?? [];
        var number = Math.Max(200, CaretState?.Number ?? 200);
        while (used.Contains(number)) number++;
        return number;
    }
}
