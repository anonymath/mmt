using System.Diagnostics;
using System.IO;
using System.Windows.Threading;
using ICSharpCode.AvalonEdit.Document;
using Workbench.App.Sprites;
using Workbench.Formats;

namespace Workbench.App;

/// <summary>開いているファイル1つ。</summary>
public sealed class CodeFile : IHistoried
{
    private readonly Dictionary<int, TextAnchor> _marks = [];
    private readonly TextHistory _history;

    public CodeFile(TextFile source, bool isReadOnly)
    {
        (Source, IsReadOnly) = (source, isReadOnly);
        Document = new TextDocument(source.Text) { FileName = source.Path }; // 色分けと候補は、名前で書き方を見分ける
        Document.UndoStack.SizeLimit = 5000;
        _history = new(Document);
    }

    public WorkHistory History => _history.History;
    public void ReturnTo(HistoryEntry entry) => _history.Replace(((ITextSource)entry.Load()).Text, new("His_Returned", entry.TimeText));
    public void ReturnToFile(FileCopy copy) => _history.Replace(Source.LoadCopy(copy.Read()).Text, new("His_Returned", $"{copy.Time:MM/dd HH:mm}"));
    /// <summary>前に閉じた時の、保存していなかった中身に戻す。</summary>
    public void Restore(string text) => _history.Replace(text, new("His_Restored"));

    public TextFile Source { get; private set; }
    public TextDocument Document { get; }
    public bool IsReadOnly { get; }
    public string Path => Source.Path;
    public string Name => System.IO.Path.GetFileName(Path);
    public bool IsChanged => !Document.UndoStack.IsOriginalFile;

    /// <summary>ほかのファイルを見て戻った時のための、カーソルとスクロールの位置。</summary>
    public int Caret { get; set; }
    public double Scroll { get; set; }

    /// <summary>エラーの原因として開いた行。書き足しても、その行に付いて動く。</summary>
    public TextAnchor? Marked { get; private set; }

    /// <param name="line">保存してあるファイルでの行。開いてから書き足した分だけずらす。</param>
    public int Mark(int line)
    {
        if (!_marks.TryGetValue(line, out var anchor) || anchor.IsDeleted)
        {
            anchor = Document.CreateAnchor(Document.GetLineByNumber(LineOf(line)).Offset);
            anchor.MovementType = AnchorMovementType.AfterInsertion;
            _marks[line] = anchor;
        }
        Marked = anchor;
        return anchor.Line;
    }

    private int LineOf(int line)
    {
        line = Math.Clamp(line, 1, Document.LineCount);
        if (!IsChanged) return line;
        var saved = CharacterFiles.Split(Source.Text);
        if (line > saved.Length) return line;
        // 同じ文の行のうち、一番近いもの。
        for (var away = 0; away < Document.LineCount; away++)
            foreach (var at in new[] { line - away, line + away })
                if (at >= 1 && at <= Document.LineCount && Document.GetText(Document.GetLineByNumber(at)) == saved[line - 1]) return at;
        return line;
    }

    public void Unmark() => Marked = null;

    public void Save(FileBackup backup, int codePage)
    {
        Source.Save(Document.Text, backup, codePage);
        Document.UndoStack.MarkAsOriginalFile();
        History.MarkSaved();
    }

    /// <summary>ほかのソフトの変更は取り入れず、今の中身を残す。同じことを何度もたずねない。</summary>
    public void KeepMine() => Source.AcceptOutside();

    /// <summary>ほかのソフトが保存した中身に替える。元に戻すこともできる。</summary>
    public void Reload(TextFile source)
    {
        Source = source;
        _marks.Clear();
        Marked = null;
        _history.Next = new("His_Reloaded");
        Document.Replace(0, Document.TextLength, Source.Text, OffsetChangeMappingType.RemoveAndInsert);
        Document.UndoStack.MarkAsOriginalFile();
    }

    /// <summary>同じバイトを、別の文字コードとして読み直した中身にする。前の文字に戻すとバイトが変わるので、「元に戻す」と履歴は消す。</summary>
    public void Reread(TextFile source)
    {
        Reload(source);
        Document.UndoStack.ClearAll();
        Document.UndoStack.MarkAsOriginalFile();
        _history.Next = null;
        History.Restart(Document.CreateSnapshot());
    }
}

/// <summary>開いているキャラ1つ。</summary>
public sealed class OpenCharacter(string defPath, string dataFolder)
{
    public string DefPath => defPath;
    public string DataFolder => dataFolder;
    public string Title => System.IO.Path.GetFileNameWithoutExtension(defPath);
    public List<CodeFile> Files { get; } = [];
    public CodeFile? CurrentFile { get; set; }
    /// <summary>読み終わるまで null。</summary>
    public CharacterMap? Map { get; set; }
    /// <summary>点検の結果。大きなキャラでは一覧より遅れて届く。</summary>
    public List<Finding>? Findings { get; set; }
    public bool IsChanged => Files.Exists(f => f.IsChanged) || Sprites is { IsChanged: true } || Sounds is { IsChanged: true } || ChangedActs.Any();
    public IEnumerable<string> ChangedNames => Files.Where(f => f.IsChanged).Select(f => f.Name).Concat(Sprites is { IsChanged: true } s ? [s.Name] : []).Concat(Sounds is { IsChanged: true } d ? [d.Name] : []).Concat(ChangedActs.Select(a => a.Name));

    /// <summary>絵とアニメ。スプライトかアニメの画面を初めて見た時に読む。</summary>
    public SpriteDocument? Sprites { get; internal set; }
    public AirDocument? Anims { get; internal set; }
    /// <summary>DEFに書かれた pal1〜pal12。書かれていない番号は入らない。</summary>
    public List<PaletteSlot> Palettes { get; internal set; } = [];
    /// <summary>DEFに pal1〜pal12 のACTが書かれている。</summary>
    public bool HasActs { get; internal set; }
    /// <summary>これまでに読んだか作ったACT。DEFから外したものも、戻せるように残す。</summary>
    internal List<ActDocument> Acts { get; } = [];
    /// <summary>作ったあとDEFから外したものは、保存しない。</summary>
    internal IEnumerable<ActDocument> ChangedActs => Acts.Where(a => a.IsChanged && (!a.IsNew || Palettes.Exists(p => p.Act == a)));
    /// <summary>読めなかった理由。</summary>
    public Message? SpriteProblem { get; internal set; }
    public Message? AnimProblem { get; internal set; }
    /// <summary>音声。音声の画面を初めて見た時に読む。</summary>
    public SoundDocument? Sounds { get; internal set; }
    public Message? SoundProblem { get; internal set; }
    public bool IsReadingSounds { get; internal set; }
    /// <summary>読んだか、読もうとしたSNDの場所。</summary>
    internal string? SoundPath { get; set; }
    internal bool HasVisuals { get; set; }
    /// <summary>読んだか、読もうとした絵とアニメの場所。</summary>
    internal (string? Sprites, string? Anims) VisualPaths { get; set; }
    public bool IsReadingSprites { get; internal set; }

    /// <summary>Map を作った時の、ファイルごとの版。</summary>
    internal Dictionary<string, string> Versions { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    internal Dictionary<string, (string Version, ITextSource Source)> Snapshots { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    internal bool IsReading { get; set; }
    internal TimeSpan CheckTime { get; set; }
    internal bool IsStale { get; set; } = true;
}

/// <summary>開いているキャラとファイル。どの画面からも同じものを見る。画面のスレッドだけで使う。</summary>
public sealed class CodeWorkspace
{
    private static readonly TimeSpan CheckLimit = TimeSpan.FromSeconds(6);
    private static readonly TimeSpan SlowCheck = TimeSpan.FromMilliseconds(500);
    private readonly DispatcherTimer _timer;
    private readonly AppSettings _settings;
    private int _edits;

    public CodeWorkspace(AppSettings settings, Dispatcher ui)
    {
        _settings = settings;
        _timer = new DispatcherTimer(DispatcherPriority.Background, ui) { Interval = TimeSpan.FromMilliseconds(400) };
        _timer.Tick += (_, _) => { _timer.Stop(); foreach (var c in Characters) Read(c); };
        // 使える書き方はエンジンで違うので、点検し直す。
        Words.Changed += () => { foreach (var c in Characters) (c.IsStale, c.CheckTime) = (true, default); _timer.Start(); };
    }

    public List<OpenCharacter> Characters { get; } = [];
    public OpenCharacter? Current { get; private set; }
    public CodeFile? CurrentFile => Current?.CurrentFile;
    public CharacterMap? Map => Current?.Map;
    public FileBackup BackupOf(OpenCharacter character) => new(_settings.BackupPlace, character.DefPath);
    public bool IsChanged => Characters.Exists(c => c.IsChanged);

    /// <summary>MUGENの data。共通のファイルを探す。</summary>
    public string? DataFolder { get; set; }

    /// <summary>キャラやファイルを切り替えた、保存した、変更の印が変わった。</summary>
    public event Action? Changed;
    /// <summary>ファイルに書いた。</summary>
    public event Action? Saved;
    /// <summary>キャラを閉じる。</summary>
    public event Action<OpenCharacter>? Closing;
    /// <summary>ファイルの文字コードを覚えた。</summary>
    public event Action? Remembered;
    /// <summary>キャラを新しく開いた。</summary>
    public event Action? Opened;
    /// <summary>ステートの一覧と点検の結果が新しくなった。</summary>
    public event Action? MapChanged;
    /// <summary>絵かアニメを読み終えた、または別のキャラになった。</summary>
    public event Action? VisualsChanged;
    /// <summary>SNDを読み終えた。</summary>
    public event Action? SoundsChanged;
    /// <summary>ACTの色が変わった。</summary>
    public event Action? ActsChanged;
    /// <summary>決まった行へ移る。true ならその行を画面の中ほどに出し、入力できるようにする。</summary>
    public event Action<int, bool>? Moved;

    public bool Open(string defPath)
    {
        defPath = Path.GetFullPath(defPath);
        if (Characters.Find(c => Same(c.DefPath, defPath)) is { } already) { Show(already); return true; }
        var character = new OpenCharacter(defPath, DataFolder ?? Path.Combine(Path.GetDirectoryName(defPath)!, "..", "..", "data"));
        try { _ = TextFile.Load(defPath); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            App.ShowProblem(new Message("Code_OpenFailed", defPath, e.Message));
            return false;
        }
        Characters.Add(character);
        _settings.RecentCharacters.RemoveAll(r => Same(r, defPath));
        _settings.RecentCharacters.Insert(0, defPath);
        if (_settings.RecentCharacters.Count > 12) _settings.RecentCharacters.RemoveRange(12, _settings.RecentCharacters.Count - 12);
        Current = character;
        // 最初に見せるファイル。どのステートのファイルもない時は、DEFを見せる。
        var files = new CharacterFiles(defPath, character.DataFolder);
        var first = files.StateFiles().Select(files.Find).FirstOrDefault(p => p is not null) ?? defPath;
        OpenFile(first);
        MapChanged?.Invoke();
        VisualsChanged?.Invoke();
        Opened?.Invoke();
        Read(character);
        return true;
    }

    /// <param name="file">見せるファイル。null なら、前に見ていたもの。</param>
    public void Show(OpenCharacter character, CodeFile? file = null)
    {
        if (file is not null) character.CurrentFile = file;
        // 同じキャラの中で欄を替えただけなら、一覧や絵は作り直さない。
        if (Current == character && file is not null) { Changed?.Invoke(); return; }
        Current = character;
        Changed?.Invoke();
        MapChanged?.Invoke();
        VisualsChanged?.Invoke();
    }

    /// <summary>保存していない変更がないことを確かめてから呼ぶ。</summary>
    public void Close(OpenCharacter character)
    {
        Closing?.Invoke(character);
        var at = Characters.IndexOf(character);
        Characters.Remove(character);
        if (Current == character) Current = Characters.Count == 0 ? null : Characters[Math.Min(at, Characters.Count - 1)];
        Changed?.Invoke();
        MapChanged?.Invoke();
        VisualsChanged?.Invoke();
    }

    public CodeFile? OpenFile(string path)
    {
        if (Current is not { } character || Load(character, path) is not { } file) return null;
        character.CurrentFile = file;
        Changed?.Invoke();
        return file;
    }

    // ---- 文字コード ----

    private TextFile Read(string path) => TextFile.Load(path, _settings.FileEncodings.TryGetValue(path.ToLowerInvariant(), out var known) ? known : null);

    /// <summary>中身を見ても分からない文字コードだけを覚える。</summary>
    private void Remember(TextFile file)
    {
        var key = file.Path.ToLowerInvariant();
        if (file.NeedsRemembering ? _settings.FileEncodings.GetValueOrDefault(key) == file.CodePage : !_settings.FileEncodings.ContainsKey(key)) return;
        if (file.NeedsRemembering) _settings.FileEncodings[key] = file.CodePage; else _settings.FileEncodings.Remove(key);
        Remembered?.Invoke();
    }

    /// <summary>ファイルのバイトは変えずに、選んだ文字コードで読み直す。変更したファイルには使わない。</summary>
    public void Reread(CodeFile file, int codePage)
    {
        try { file.Reread(TextFile.Load(file.Path, codePage)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { App.ShowProblem(new Message("Code_OpenFailed", file.Path, e.Message)); return; }
        Remember(file.Source);
        Changed?.Invoke();
    }

    /// <summary>見せるファイルは替えずに開く。</summary>
    private CodeFile? Load(OpenCharacter character, string path)
    {
        path = Path.GetFullPath(path);
        var file = character.Files.Find(f => Same(f.Path, path));
        if (file is null)
        {
            try { file = new CodeFile(Read(path), IsShared(path)); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException)
            {
                App.ShowProblem(new Message("Code_OpenFailed", path, e.Message));
                return null;
            }
            file.Document.Changed += (_, _) =>
            {
                _edits++;
                character.IsStale = true;
                _timer.Stop();
                _timer.Start();
            };
            file.Document.UndoStack.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(UndoStack.IsOriginalFile)) Changed?.Invoke(); };
            character.Files.Add(file);
        }
        return file;
    }

    /// <summary>今のキャラの絵とアニメを読む。もう読んでいれば何もしない。</summary>
    public async void OpenVisuals()
    {
        if (Current is not { HasVisuals: false } character) return;
        character.HasVisuals = true;
        (character.SpriteProblem, character.AnimProblem) = (null, null);
        var files = NowFiles(character);
        character.VisualPaths = PathsOf(files);
        ReadPalettes(character);
        if (files.Named("anim") is { } air && files.Find(air) is { } airPath) { if (Load(character, airPath) is { } file) character.Anims = new(file); }
        else character.AnimProblem = new("Visual_Missing", files.Named("anim") ?? "anim");
        if (character.Sprites is { IsChanged: true }) { } // 前に閉じた時の続き
        else if (files.Named("sprite") is { } sff && files.Find(sff) is { } sffPath)
        {
            character.IsReadingSprites = true;
            VisualsChanged?.Invoke();
            try
            {
                Use(character, await Task.Run(() => SpriteDocument.Load(sffPath)));
            }
            catch (SpriteFileException e) { character.SpriteProblem = new(e.Problem == SpriteFileProblem.NewVersion ? "Visual_NewVersion" : "Visual_NotSprites", Path.GetFileName(sffPath)); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or OutOfMemoryException) { character.SpriteProblem = new("Code_OpenFailed", sffPath, e.Message); }
            character.IsReadingSprites = false;
        }
        else character.SpriteProblem = new("Visual_Missing", files.Named("sprite") ?? "sprite");
        if (character == Current) VisualsChanged?.Invoke();
        FollowDef(character);
    }

    /// <summary>今のキャラのSNDを読む。DEFの sound が別のファイルになっていれば読み直す。保存していない変更がある間は替えない。</summary>
    public async void OpenSounds()
    {
        if (Current is not { IsReadingSounds: false } character || character.Sounds is { IsChanged: true }) return;
        var files = NowFiles(character);
        var name = files.Named("sound");
        var path = name is not null && files.Find(name) is { } found ? Path.GetFullPath(found) : null;
        if (path is null)
        {
            // 名前を書いている途中で見つからない間は、前のものを見せておく。
            if (character.Sounds is null) character.SoundProblem = name is null ? new("Snd_NoFile") : new("Visual_Missing", name);
            return;
        }
        if (character.SoundPath is { } old && Same(old, path)) return;
        (character.SoundPath, character.SoundProblem, character.Sounds, character.IsReadingSounds) = (path, null, null, true);
        SoundsChanged?.Invoke();
        try
        {
            Use(character, await Task.Run(() => SoundDocument.Load(path)));
        }
        catch (InvalidDataException) { character.SoundProblem = new("Snd_NotSounds", Path.GetFileName(path)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or OutOfMemoryException) { character.SoundProblem = new("Code_OpenFailed", path, e.Message); }
        character.IsReadingSounds = false;
        SoundsChanged?.Invoke();
    }

    private void Use(OpenCharacter character, SpriteDocument sprites)
    {
        sprites.MarkChanged += () => Changed?.Invoke();
        // SFF第2版は、pal1〜pal12 を中に持つ。
        sprites.Changed += () =>
        {
            // 色を動かす間は何度も呼ばれる。DEFを読み直すのは、番号が増減した時だけにする。
            var (inside, slots) = (sprites.Palettes is not null, character.Palettes);
            if (character.Sprites != sprites || (inside ? Enumerable.Range(1, 12).All(i => sprites.Player(i) is not null == slots.Exists(p => p.Number == i && p.Act?.Inside == sprites)) : !slots.Exists(p => p.Act?.Inside is not null))) return;
            if (ReadPalettes(character) && character == Current) VisualsChanged?.Invoke();
        };
        character.Sprites = sprites;
        ReadPalettes(character);
    }

    private void Use(OpenCharacter character, SoundDocument sounds)
    {
        sounds.Changed += () => Changed?.Invoke();
        (character.Sounds, character.SoundPath) = (sounds, sounds.Path);
    }

    /// <summary>前に閉じた時の、保存していなかった中身に戻す。読めない時は例外で知らせる。</summary>
    public void Restore(OpenCharacter character, UnsavedKind kind, string path, byte[] unsaved, string print)
    {
        // 保存した直後に落ちた時の控え。
        if (kind != UnsavedKind.Text && File.Exists(path) && File.ReadAllBytes(path).AsSpan().SequenceEqual(unsaved)) return;
        switch (kind)
        {
            case UnsavedKind.Text:
                _ = File.GetAttributes(path);
                var text = UnsavedWork.ToText(unsaved);
                var file = Load(character, path) ?? throw new IOException(path);
                if (file.Document.Text == text) return;
                file.Source.CompareTo(print);
                file.Restore(text);
                break;
            case UnsavedKind.Sprites:
                var sprites = SpriteDocument.Load(path);
                sprites.Restore(unsaved, print);
                Use(character, sprites);
                break;
            case UnsavedKind.Sounds:
                var sounds = SoundDocument.Load(path);
                sounds.Restore(unsaved, print);
                Use(character, sounds);
                break;
            case UnsavedKind.Act: Add(character, ActDocument.Load(path)).Restore(unsaved, print); break;
            case UnsavedKind.NewAct: Add(character, ActDocument.Create(path, SpritePalette.FromAct(unsaved))); break;
        }
    }

    /// <summary>1人分を戻し終えた。DEFに書き足したACTも、保存の相手に入るようにする。</summary>
    public void EndRestore(OpenCharacter character)
    {
        ReadPalettes(character);
        Changed?.Invoke();
        VisualsChanged?.Invoke();
        SoundsChanged?.Invoke();
    }

    /// <summary>編集画面で書き足した分も含めた、今のDEF。</summary>
    public static CharacterFiles NowFiles(OpenCharacter character) => new(character.DefPath, character.DataFolder, path => character.Files.Find(f => Same(f.Path, path))?.Document.Text);

    private static (string?, string?) PathsOf(CharacterFiles files)
    {
        string? At(string key) => files.Named(key) is { } name && files.Find(name) is { } path ? Path.GetFullPath(path) : null;
        return (At("sprite"), At("anim"));
    }

    /// <summary>DEFの sprite か anim が別のファイルになったら、読み直す。保存していない絵がある間は替えない。</summary>
    private void FollowDef(OpenCharacter character)
    {
        if (!character.HasVisuals || character.IsReadingSprites || character.Sprites is { IsChanged: true }) return;
        var (sprites, anims) = PathsOf(NowFiles(character));
        // 名前を書いている途中で見つからない間は、前のものを見せておく。
        if ((sprites ?? character.VisualPaths.Sprites, anims ?? character.VisualPaths.Anims) == character.VisualPaths) return;
        (character.HasVisuals, character.Sprites, character.Anims) = (false, null, null);
        // 見ている画面が必要としていれば、ここで読み始める。
        if (character == Current) VisualsChanged?.Invoke();
    }

    /// <summary>キャラのDEF。まだなら、見せるファイルは替えずに開く。</summary>
    public CodeFile? DefOf(OpenCharacter character) => Load(character, character.DefPath);

    public CodeFile? FileAt(OpenCharacter character, string path) => Load(character, path);

    /// <param name="name">DEFに書かれた名前。</param>
    public CodeFile? FileOf(OpenCharacter character, string name) => NowFiles(character).Find(name) is { } path ? Load(character, path) : null;

    /// <summary>pal1〜pal12 を読み直す。DEFに編集画面で書き足した分も含む。</summary>
    /// <returns>前と変わったか。</returns>
    private bool ReadPalettes(OpenCharacter character)
    {
        var files = NowFiles(character);
        List<PaletteSlot> slots = [];
        var hadActs = character.HasActs;
        character.HasActs = Enumerable.Range(1, 12).Any(i => files.Named($"pal{i}") is not null);
        foreach (var i in Enumerable.Range(1, 12))
        {
            if (character.Sprites is { Palettes: not null } sprites)
            {
                if (sprites.Player(i) is not null) slots.Add(new(i, $"{PalettePlace.PlayerGroup},{i}", character.Palettes.Find(p => p.Number == i && p.Act?.Inside == sprites)?.Act ?? new(sprites, i), null));
                continue;
            }
            if (files.Named($"pal{i}") is not { } name) continue;
            // 1つ読めなくても、ほかの色で見られる。
            try
            {
                var path = Path.GetFullPath(Path.Combine(files.Folder, name));
                if (character.Acts.Find(a => Same(a.Path, path)) is not { } act)
                {
                    if (files.Find(name) is not { } found) { slots.Add(new(i, name, null, new("Visual_Missing", name))); continue; }
                    found = Path.GetFullPath(found);
                    act = character.Acts.Find(a => Same(a.Path, found)) ?? Add(character, ActDocument.Load(found));
                }
                slots.Add(new(i, name, act, null));
            }
            catch (InvalidDataException) { slots.Add(new(i, name, null, new("Pal_BadFile", name))); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { slots.Add(new(i, name, null, new("Code_OpenFailed", name, e.Message))); }
        }
        // 読めない理由は毎回作るので、比べない。
        if (hadActs == character.HasActs && slots.Select(s => (s.Number, s.File, s.Act)).SequenceEqual(character.Palettes.Select(s => (s.Number, s.File, s.Act)))) return false;
        character.Palettes = slots;
        return true;
    }

    private ActDocument Add(OpenCharacter character, ActDocument act)
    {
        character.Acts.Add(act);
        act.Changed += () => { ActsChanged?.Invoke(); Changed?.Invoke(); };
        return act;
    }

    /// <summary>DEFの pal1〜pal12 を書き換える。1回の「元に戻す」で全部戻る。</summary>
    /// <param name="files">番号と、DEFに書く名前。null なら外す。</param>
    /// <param name="made">まだファイルのないACT。</param>
    public bool SetPalettes(OpenCharacter character, IEnumerable<(int Number, string? File)> files, ActDocument? made = null)
    {
        if (Load(character, character.DefPath) is not { IsReadOnly: false } def) return false;
        if (made is not null)
        {
            // 前に作って外したものと同じ名前なら、新しい方にする。
            character.Acts.RemoveAll(a => Same(a.Path, made.Path));
            Add(character, made);
        }
        using (def.Document.RunUpdate())
            foreach (var (number, file) in files) DefEdits.Set(def.Document, $"pal{number}", file);
        if (ReadPalettes(character) && character == Current) VisualsChanged?.Invoke();
        Changed?.Invoke();
        return true;
    }

    private bool IsShared(string path) => DataFolder is { } data && path.StartsWith(Path.GetFullPath(data) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

    public void GoTo(string path, int line, bool focus = true)
    {
        if (CurrentFile is not { } now || !Same(now.Path, path))
            if (OpenFile(path) is null) return;
        Moved?.Invoke(line, focus);
    }

    /// <param name="file">DEFに書かれた名前。</param>
    public void GoToNamed(string file, int line, bool focus = true)
    {
        if (Map?.Files.Find(file) is { } path) GoTo(path, line, focus);
    }

    /// <summary>エラーの原因の行を開き、印を付ける。</summary>
    public void OpenCause(string def, string path, int line)
    {
        if (!Open(def)) return;
        if (OpenFile(path) is not { } file) return;
        foreach (var f in Current!.Files) f.Unmark();
        Moved?.Invoke(file.Mark(line), true);
    }

    /// <returns>すべて保存できたか。</returns>
    public bool SaveAll(IEnumerable<OpenCharacter> characters)
    {
        var all = characters.ToList();
        if (EncodingWindow.Choose([.. all.SelectMany(c => c.Files).Where(f => f.IsChanged)], _settings, out var problem) is not { } codePages)
        {
            if (problem is { } p && all.Find(c => c.Files.Contains(p.File)) is { } at) { Show(at); GoTo(p.File.Path, p.Line); }
            return false;
        }
        // 途中でやめても、そこまでの分の控えは増えている。
        try { return SaveEach(all, codePages); }
        finally { Saved?.Invoke(); }
    }

    private bool SaveEach(List<OpenCharacter> characters, Dictionary<CodeFile, int> codePages)
    {
        foreach (var character in characters)
        {
            // DEFより先に、DEFが指すファイルを作る。
            foreach (var act in character.ChangedActs.ToList())
                if (!Save(act.Path, act.Name, act.IsChangedOutside, () => act.Save(BackupOf(character)))) return false;
            foreach (var file in character.Files.Where(f => f.IsChanged).ToList())
                if (!Save(character, file, codePages.GetValueOrDefault(file, file.Source.CodePage))) return false;
            if (character.Sprites is { IsChanged: true } sprites && !Save(sprites.Path, sprites.Name, sprites.IsChangedOutside, () => sprites.Save(BackupOf(character)))) return false;
            if (character.Sounds is { IsChanged: true } sounds && !Save(sounds.Path, sounds.Name, sounds.IsChangedOutside, () => sounds.Save(BackupOf(character)))) return false;
        }
        return true;
    }

    private static bool Save(string path, string name, Func<bool> isChangedOutside, Action save)
    {
        try
        {
            if (isChangedOutside() && !App.Ask(new Message("Code_ConfirmOverwrite", name))) return false;
            save();
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            App.ShowProblem(new Message("Code_SaveFailed", path, e.Message));
            return false;
        }
    }

    private bool Save(OpenCharacter character, CodeFile file, int codePage)
    {
        try
        {
            if (file.Source.IsChangedOutside() && !App.Ask(new Message("Code_ConfirmOverwrite", file.Name))) return false;
            file.Save(BackupOf(character), codePage);
            Remember(file.Source);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            App.ShowProblem(new Message("Code_SaveFailed", file.Path, e.Message));
            return false;
        }
        // 保存すると版の数え方が変わるので、読み直す。
        character.IsStale = true;
        _timer.Start();
        Changed?.Invoke();
        return true;
    }

    /// <summary>ほかのソフトで書き換えられたファイルを読み直す。変更していないファイルはたずねない。</summary>
    public void CheckOutside()
    {
        // たずねている間に、同じ事を重ねてたずねない。
        if (_checkingOutside || Characters.Count == 0) return;
        _checkingOutside = true;
        try
        {
            foreach (var character in Characters.ToList())
            {
                if (character.Sprites is { } sprites) Check(sprites.Path, sprites.Name, sprites.IsChangedOutside, () => sprites.IsChanged, sprites.Reload, sprites.KeepMine);
                if (character.Sounds is { } sounds) Check(sounds.Path, sounds.Name, sounds.IsChangedOutside, () => sounds.IsChanged, sounds.Reload, sounds.KeepMine);
                foreach (var act in character.Acts.ToList()) Check(act.Path, act.Name, act.IsChangedOutside, () => act.IsChanged, act.Reload, act.KeepMine);
                foreach (var file in character.Files.ToList())
                {
                    try
                    {
                        if (!file.Source.IsChangedOutside() || !File.Exists(file.Path)) continue;
                        if (!file.IsChanged || App.Ask(new Message("Code_ConfirmReload", file.Name))) file.Reload(Read(file.Path));
                        else file.KeepMine();
                    }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } // ほかのソフトが書いている途中。次に戻った時に調べる
                }
            }
        }
        finally { _checkingOutside = false; }
        foreach (var character in Characters) character.IsStale = true;
        _timer.Start();

        static void Check(string path, string name, Func<bool> isChangedOutside, Func<bool> isChanged, Action reload, Action keep)
        {
            try
            {
                if (!File.Exists(path) || !isChangedOutside()) return;
                if (!isChanged() || App.Ask(new Message("Code_ConfirmReload", name))) reload();
                else keep();
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or SpriteFileException or InvalidDataException) { }
        }
    }

    private bool _checkingOutside;

    /// <summary>ファイルを読んで一覧を作る作業は、裏で行う。</summary>
    private async void Read(OpenCharacter character)
    {
        if (character.IsReading || !character.IsStale) return;
        (character.IsReading, character.IsStale) = (true, false);
        var texts = character.Files.ToDictionary(f => f.Path, f => (Version: f.IsChanged ? $"edit {_edits}" : Stamp(f.Path), Text: f.Document.CreateSnapshot()), StringComparer.OrdinalIgnoreCase);
        // 直していないファイルまで読み直さないよう、変更中のファイルも中身が同じなら同じ版とみなす。
        foreach (var (path, now) in texts.ToList())
            if (character.Snapshots.TryGetValue(path, out var old) && old.Source.Version is { } a && now.Text.Version is { } b && a.BelongsToSameDocumentAs(b) && a.CompareAge(b) == 0) texts[path] = (old.Version, now.Text);
        character.Snapshots = texts.ToDictionary(t => t.Key, t => (t.Value.Version, t.Value.Text), StringComparer.OrdinalIgnoreCase);
        var (earlier, versions) = (character.Map, character.Versions);
        CharacterMap? map = null;
        var next = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            map = await Task.Run(() =>
            {
                string VersionOf(string path) => texts.TryGetValue(Path.GetFullPath(path), out var t) ? t.Version : Stamp(path);
                var files = new CharacterFiles(character.DefPath, character.DataFolder, path => texts.TryGetValue(Path.GetFullPath(path), out var t) ? t.Text.Text : null);
                if (earlier is not null) files.Reuse(earlier.Files, path => !versions.TryGetValue(path, out var v) || v != VersionOf(path));
                var made = new CharacterMap(files);
                foreach (var name in files.ReadNames) if (files.Find(name) is { } path) next[path] = VersionOf(path);
                return made;
            });
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        if (map is not null)
        {
            (character.Map, character.Versions) = (map, next);
            if (character == Current) MapChanged?.Invoke();
            if (character.HasVisuals && ReadPalettes(character) && character == Current) VisualsChanged?.Invoke();
            FollowDef(character);
            // 点検に時間のかかる大きなキャラでは、書いている途中には行わず、保存した時に行う。
            if (character.CheckTime < SlowCheck || !character.IsChanged)
            {
                var engine = Words.Current.Engine;
                var clock = Stopwatch.StartNew();
                character.Findings = await Task.Run(() => CharacterCheck.Run(map.Files, CheckLimit, engine));
                character.CheckTime = clock.Elapsed;
                if (character == Current) MapChanged?.Invoke();
            }
        }
        character.IsReading = false;
        // 読んでいる間に書き足した分。
        if (character.IsStale) _timer.Start();
    }

    private static string Stamp(string path) => new FileInfo(path) is { Exists: true } f ? $"{f.LastWriteTimeUtc.Ticks} {f.Length}" : "";
    /// <summary>MUGENが持っているDEFの場所（MUGENのフォルダーから見たもの）を、実際の場所にする。</summary>
    public string? PathOfDef(string def) => DataFolder is { } data && Path.GetDirectoryName(Path.GetFullPath(data)) is { } folder ? Path.GetFullPath(Path.Combine(folder, def.Replace('/', '\\'))) : null;

    public static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
}
