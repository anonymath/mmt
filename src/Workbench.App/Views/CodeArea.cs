using System.IO;
using System.Windows;
using System.Windows.Controls;
using Workbench.App.Sprites;

namespace Workbench.App.Views;

/// <summary>コードの編集欄を並べる。1つだけが「使っている欄」で、一覧やメニューの操作はそこに効く。</summary>
public sealed class CodeArea : Decorator
{
    private readonly CodeWorkspace _code;
    private readonly MatchHost _match;
    private readonly Splits _splits = new();

    public CodeArea(CodeWorkspace code, MatchHost match)
    {
        (_code, _match) = (code, match);
        // それぞれの欄より先に、使う欄を決める。
        code.Changed += ChooseActive;
        Child = _splits;
        Active = Make();
        _splits.Add(Active, below: false);
        Active.Refresh();
        ShowActive();
    }

    public CodeView Active { get; private set; }
    private IEnumerable<CodeView> Views => _splits.Leaves.Cast<CodeView>();
    /// <summary>ファイル1つだけのウインドウにした欄。</summary>
    private readonly List<CodeView> _files = [];
    public Docks Docks { get; set; } = null!;

    public event Action? CaretMoved;

    /// <summary>アニメか絵の画面へ移る。</summary>
    public Action<int>? ShowAnim { get; set; }
    public Action<int, int>? ShowSprite { get; set; }

    private CodeView Make()
    {
        var view = new CodeView(_code, _match, this);
        view.CaretMoved += () => { if (view == Active) CaretMoved?.Invoke(); };
        return view;
    }

    /// <summary>その欄のファイルを、アプリ全体で今見ているファイルにする。</summary>
    public void Use(CodeView view)
    {
        if (view == Active) return;
        Active = view;
        ShowActive();
        if (view.File is { } file && view.Character is { } character) _code.Show(character, file);
        CaretMoved?.Invoke();
    }

    private void ShowActive()
    {
        var many = Views.Count() > 1;
        foreach (var view in Views.Concat(_files)) view.ShowState(view == Active, many);
    }

    public void Split(CodeView view, bool below)
    {
        Use(view);
        var added = Make();
        view.KeepPlace();
        _splits.Add(added, below, view);
        Active = added;
        // 同じ場所から始める。
        added.Refresh();
        ShowActive();
    }

    public void Close(CodeView view)
    {
        if (Views.Count() < 2) return;
        if (view == Active) Use(Views.First(v => v != view));
        view.Release();
        _splits.Remove(view);
        ShowActive();
    }

    public void StopFollowing() => Active.StopFollowing();
    public void KeepPlace() { foreach (var view in Views.Concat(_files)) view.KeepPlace(); }

    // ---- ファイル1つのウインドウ ----

    private (OpenCharacter Character, CodeFile File)? Find(string id)
    {
        var parts = Docks.TitleOf(id).Split(Separator);
        return File.Exists(parts[1]) && _code.Characters.Find(c => CodeWorkspace.Same(c.DefPath, parts[0])) is { } of && _code.FileAt(of, parts[1]) is { } file ? (of, file) : null;
    }

    public bool CanOpen(string id) => Find(id) is not null;

    /// <summary>そのファイルだけを見せる欄。中身は、ほかの欄で開いている同じファイルと1つ。</summary>
    public CodeView? MakeFile(string id)
    {
        if (Find(id) is not { } found) return null;
        KeepPlace();
        var view = Make();
        _files.Add(view);
        view.BeFile(id, found.Character, found.File);
        return view;
    }

    public void OpenWindow(OpenCharacter character, string path)
    {
        var id = Docks.FileId(character.DefPath, path);
        if (!Docks.IsOut(id)) Docks.Float(id); else Docks.Reveal(id);
        UseFile(id);
    }

    public void UseFile(string id) { if (_files.Find(v => v.FileId == id) is { } view) Use(view); }

    /// <summary>ファイルのウインドウを閉じた。</summary>
    public void CloseFile(CodeView view)
    {
        view.Release();
        _files.Remove(view);
        if (view == Active) { Active = Views.First(); Active.Refresh(); }
        ShowActive();
    }

    /// <summary>使っている欄がファイルのウインドウなのに、別のファイルが選ばれた時は、そのファイルを見せられる欄へ替える。</summary>
    private void ChooseActive()
    {
        if (Active.FileId is not null && (Active.File != _code.CurrentFile || Active.Character != _code.Current))
        {
            Active = _files.Find(v => v.File == _code.CurrentFile && v.Character == _code.Current) ?? Views.First();
            ShowActive();
        }
        foreach (var gone in _files.Where(v => !_code.Characters.Contains(v.Character!)).ToList()) Docks.Back(gone.FileId!);
    }

    private const char Separator = '|'; // ファイル名には使えない文字

    /// <summary>分け方と、それぞれのファイル。分けていなければ null。</summary>
    public SplitLayout? Layout => Views.Count() < 2 ? null : _splits.Save(v => new(((CodeView)v) is { Character: { } c, File: { } f } ? c.DefPath + Separator + f.Path : ""));

    public void Restore(SplitLayout? layout)
    {
        while (Views.Count() > 1) Close(Views.Last());
        if (layout is null) return;
        var (character, file) = (_code.Current, _code.CurrentFile);
        var old = Views.ToList();
        List<CodeView> made = [];
        _splits.Load(layout, at =>
        {
            var parts = at.Leaf!.Split(Separator);
            if (parts.Length != 2 || !File.Exists(parts[1]) || _code.Characters.Find(c => CodeWorkspace.Same(c.DefPath, parts[0])) is not { } of || _code.FileAt(of, parts[1]) is not { } found) return null;
            var view = Make();
            view.SetFile(of, found);
            made.Add(view);
            return view;
        });
        if (made.Count == 0) { _splits.Add(old[0], below: false); return; }
        foreach (var view in old) view.Release();
        Active = made.Find(v => v.File == file) ?? made[0];
        ShowActive();
        if (Active.File is { } shown) _code.Show(Active.Character!, shown);
        else if (character is not null) _code.Show(character);
    }
}
