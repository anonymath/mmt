using System.Text;
using System.Text.RegularExpressions;

namespace Workbench.Formats;

/// <param name="Key">小文字にした項目名。</param>
public sealed record CnsItem(int Line, string Key, string Value);

/// <summary>[Statedef] か [State] の1つ分。</summary>
/// <param name="State">属するステートの番号。[Statedef] より前にある [State] は null。</param>
public sealed record CnsBlock(int Line, bool IsStatedef, int? State, string Header, List<CnsItem> Items)
{
    /// <summary>閉じる } の行。CNSにはないので0。</summary>
    public int End { get; set; }
    public int LastLine => Math.Max(End, Items.Count == 0 ? Line : Items[^1].Line);
    public CnsItem? Item(string key) => Items.Find(i => i.Key == key);
    public string? Value(string key) => Item(key)?.Value;
}

/// <summary>1キャラのDEFと、そこに書かれたファイル。読み取りだけを行う。</summary>
/// <param name="dataFolder">共通のファイルを探す場所 (MUGENの data)。</param>
/// <param name="opened">編集中のファイルの、まだ保存していない中身。開いていなければ null を返す。</param>
public sealed partial class CharacterFiles(string defPath, string dataFolder, Func<string, string?>? opened = null)
{
    private readonly Dictionary<string, string[]> _lines = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, List<CnsBlock>> _blocks = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, ScriptFile> _scripts = new(StringComparer.OrdinalIgnoreCase);
    private Dictionary<string, CnsItem>? _items;

    static CharacterFiles() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

    public string DefPath => defPath;
    public string DefName { get; } = Path.GetFileName(defPath);
    public string Folder { get; } = Path.GetDirectoryName(defPath)!;

    /// <summary>DEFに書けるステートのファイル。MUGENが読む順。</summary>
    public static readonly string[] StateKeys = ["st", .. Enumerable.Range(0, 10).Select(i => $"st{i}")];

    /// <summary>DEFの区画と、そこに書く項目。書き足す時の順番でもある。</summary>
    public static readonly (string Section, string[] Keys)[] DefKeys =
    [
        ("Info", ["name", "displayname", "versiondate", "mugenversion", "author", "pal.defaults"]),
        ("Files", ["cmd", "cns", .. StateKeys, "stcommon", "sprite", "anim", "sound", .. Enumerable.Range(1, 12).Select(i => $"pal{i}"), "ai"]),
        ("Arcade", ["intro.storyboard", "ending.storyboard"]),
    ];

    /// <summary>DEFの項目。MUGENと同じく、[Info] [Files] [Arcade] の1つ目だけを読み、同じ名前が複数ある時は先のものを使う (実測、survey_def.py)。</summary>
    public IReadOnlyDictionary<string, CnsItem> Items => _items ??= ReadItems();

    private Dictionary<string, CnsItem> ReadItems()
    {
        var items = new Dictionary<string, CnsItem>();
        var lines = Lines(DefName);
        // DEFの中にステートやアニメまで書くキャラもあるので、区画を見ないと項目を取り違える。
        var todo = DefKeys.ToDictionary(s => s.Section.ToLowerInvariant(), s => s.Keys);
        string[]? keys = null;
        for (var i = 0; i < lines.Length; i++)
        {
            if (SectionOf(lines[i]) is { } section) todo.Remove(section, out keys);
            else if (keys is not null && DefItem().Match(lines[i]) is { Success: true } m && m.Groups[1].Value.ToLowerInvariant() is var key && (keys.Contains(key) || key == "ikemenversion")) items.TryAdd(key, new(i + 1, key, m.Groups[2].Value.Trim()));
        }
        return items;
    }

    /// <summary>区画の見出しなら、小文字にした名前。</summary>
    public static string? SectionOf(string line) => line.TrimStart() is ['[', .. var rest] && rest.IndexOf(']') is >= 0 and var end ? rest[..end].ToLowerInvariant() : null;

    /// <summary>名前か、ファイル名。ファイル名は最初の空白で切れ、引用符も名前の一部になる (実測)。</summary>
    public string? Named(string key) => Items.TryGetValue(key, out var item) && (key is "name" or "displayname" or "author" ? item.Value.Trim('"') : item.Value.Split(' ', '\t')[0]) is { Length: > 0 } value ? value : null;

    /// <summary>DEFにファイル名として書けるか。</summary>
    public static bool IsUsableName(string name) => name.Length > 0 && name.IndexOfAny([' ', '\t', '*', '?', '"', '<', '>', '|', ':', ';', '=']) < 0;

    /// <summary>ファイルに書かれた名前から、場所。ネットワークの場所なら空。調べるだけでも相手につながり、Windowsのログオン情報が渡るため。</summary>
    public static string PathIn(string folder, string name) => name is ['/' or '\\', '/' or '\\' or '?', ..] ? "" : Path.Combine(folder, name);

    /// <summary>ステートが書かれたファイル。MUGENが読む順に並べる。同じ番号のステートは、先に読んだものだけが使われる (実測)。</summary>
    // IKEMENは、書かれた名前のファイルがなければ、.zss を足した名前を読む。
    public List<string> StateFiles() => [.. StateKeys.Concat(["cmd", "stcommon", "cns"])
        .Select(Named).OfType<string>().Select(n => Find(n) is null && Find(n + ".zss") is not null ? n + ".zss" : n).Distinct(StringComparer.OrdinalIgnoreCase)];

    /// <summary>IKEMENのmap変数の名前。小文字で、書かれた順。DEFの [Map] と、ステートに書かれたもの。</summary>
    // shortcut: 実行中に組み立てる名前は拾えない。v1.0.0のLuaに一覧を返す関数がないため。新しい版では playerVariables が使える。
    public List<string> MapNames()
    {
        List<string> names = [];
        string? section = null;
        foreach (var line in Lines(DefName))
            if (SectionOf(line) is { } found) section = found;
            else if (section is not null && (section == "map" || section.EndsWith(".map")) && DefItem().Match(line) is { Success: true } m) names.Add(m.Groups[1].Value);
        names.AddRange(StateFiles().SelectMany(Lines).SelectMany(l => MapName().Matches(l)).Select(m => m.Groups[1].Value));
        return [.. names.Select(n => n.ToLowerInvariant()).Distinct()];
    }

    [GeneratedRegex("""\bmap\s*(?:\(\s*|[:=]\s*")([^)"\s]+)""", RegexOptions.IgnoreCase)]
    private static partial Regex MapName();

    /// <summary>DEFに書かれた名前から、実際の場所。キャラのフォルダー、共通の data の順に探す。なければ null。</summary>
    public string? Find(string name)
    {
        try
        {
            return new[] { PathIn(Folder, name), PathIn(dataFolder, name) }.FirstOrDefault(File.Exists);
        }
        catch (ArgumentException) { return null; } // ファイル名に使えない文字
    }

    /// <summary>バックアップに入れるファイル。キャラのフォルダーの全部と、DEFに書かれた外のファイル。</summary>
    public List<string> BackupFiles()
    {
        HashSet<string> all = new(StringComparer.OrdinalIgnoreCase) { Path.GetFullPath(defPath) };
        var keys = DefKeys.Where(s => s.Section != "Info").SelectMany(s => s.Keys);
        foreach (var name in keys.Select(Named).OfType<string>().Concat(Items.Where(i => i.Key.EndsWith(".storyboard")).SelectMany(i => Lines(i.Value.Value)).Select(l => StorySprites().Match(l)).Where(m => m.Success).Select(m => m.Groups[1].Value)))
            if (Find(name) is { } path) all.Add(Path.GetFullPath(path));
        // DEFが chars やドライブの直下にある時は、ほかのキャラまで入れない。
        var chars = Path.GetFullPath(Path.Combine(dataFolder, "..", "chars"));
        if (Path.GetDirectoryName(Folder) is null || Path.GetFullPath(Folder).Equals(chars, StringComparison.OrdinalIgnoreCase)) return [.. all];
        var (bytes, inside) = (0L, new List<string>());
        foreach (var file in new DirectoryInfo(Folder).EnumerateFiles("*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = false }))
        {
            if (file.Extension.Equals(".mwtmp", StringComparison.OrdinalIgnoreCase)) continue;
            // キャラのフォルダーとは思えない大きさ。
            if ((bytes += file.Length) > 4_000_000_000 || inside.Count >= 20_000) return [.. all];
            inside.Add(file.FullName);
        }
        return [.. all.Union(inside, StringComparer.OrdinalIgnoreCase)];
    }

    /// <summary>読めない時は0行とみなす。</summary>
    public string[] Lines(string name)
    {
        if (_lines.TryGetValue(name, out var known)) return known;
        string[] lines = [];
        try { if (Find(name) is { } path) lines = Split(opened?.Invoke(path) ?? Decode(File.ReadAllBytes(path))); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return _lines[name] = lines;
    }

    /// <summary>これまでに読んだファイル。</summary>
    public IReadOnlyCollection<string> ReadNames => _lines.Keys;

    /// <summary>変わっていないファイルの読み取り結果を、前のものから引き継ぐ。</summary>
    /// <param name="changed">実際の場所を受け取り、中身が変わったかを返す。</param>
    public void Reuse(CharacterFiles earlier, Func<string, bool> changed)
    {
        foreach (var (name, lines) in earlier._lines)
        {
            if (Find(name) is not { } path || path != earlier.Find(name) || changed(path)) continue;
            _lines[name] = lines;
            if (earlier._blocks.TryGetValue(name, out var blocks)) _blocks[name] = blocks;
            if (earlier._scripts.TryGetValue(name, out var script)) _scripts[name] = script;
        }
    }

    public static string[] Split(string text) => LineBreak().Split(text);

    public static string Decode(byte[] bytes) => TextFile.Decode(bytes);

    /// <summary>ファイルに書かれた順の [Statedef] と [State]。</summary>
    public List<CnsBlock> Blocks(string name)
    {
        if (_blocks.TryGetValue(name, out var known)) return known;
        if (ScriptFile.Is(name)) return _blocks[name] = (_scripts[name] = new ScriptFile(Lines(name))).Blocks;
        List<CnsBlock> blocks = [];
        CnsBlock? current = null;
        int? state = null;
        var lines = Lines(name);
        for (var i = 0; i < lines.Length; i++)
        {
            var s = Code(lines[i]).Trim();
            if (s.Length == 0) continue;
            if (s[0] == '[')
            {
                if (Statedef().Match(s) is { Success: true } d && int.TryParse(d.Groups[1].Value, out var number)) blocks.Add(current = new(i + 1, true, state = number, s, []));
                else if (StateHead().IsMatch(s)) blocks.Add(current = new(i + 1, false, state, s, []));
                else current = null;
            }
            else if (current is not null && s.IndexOf('=') is > 0 and var at) current.Items.Add(new(i + 1, s[..at].Trim().ToLowerInvariant(), s[(at + 1)..].Trim()));
        }
        return _blocks[name] = blocks;
    }

    /// <summary>ZSSの、読み込みが止まる書き方。</summary>
    public List<ScriptProblem> ScriptProblems(string name)
    {
        if (!_scripts.ContainsKey(name)) { _blocks.Remove(name); Blocks(name); }
        return _scripts[name].Problems;
    }

    /// <summary>[Statedef] が1つでもあるか。なければ、MUGENは st に書かれたファイルを「見つからない」とみなして止まる (実測)。</summary>
    public bool HasStates(string name) => Array.Exists(Lines(name), l => l.TrimStart().StartsWith("[statedef", StringComparison.OrdinalIgnoreCase));

    /// <summary>行から注釈を除いたもの。</summary>
    public static string Code(string line) => line.IndexOf(';') is >= 0 and var at ? line[..at] : line;

    /// <param name="file">ファイルの名前。ZSSは # から後ろが注釈。</param>
    public static string Code(string line, string? file) => ScriptFile.Is(file) ? ScriptFile.Code(line) : Code(line);

    /// <summary>ステートの、書かれた順で index 番目 (0から) のコントローラー。</summary>
    public (string File, CnsBlock Block)? Controller(int state, int index)
    {
        if (Statedef(state) is not { } found) return null;
        var own = Blocks(found.File).Where(b => !b.IsStatedef && b.State == state).ElementAtOrDefault(index);
        return own is null ? null : (found.File, own);
    }

    public (string File, CnsBlock Block)? Statedef(int state)
    {
        foreach (var f in StateFiles())
            if (Blocks(f).Find(b => b.IsStatedef && b.State == state) is { } def) return (f, def);
        return null;
    }

    /// <summary>行を含む [Statedef] か [State]。</summary>
    public CnsBlock? BlockAt(string name, int line) => Blocks(name).LastOrDefault(b => b.Line <= line) is { } b && line <= Math.Max(b.LastLine, b.Line) ? b : null;

    [GeneratedRegex(@"^\s*spr\s*=\s*([^;\s]+)", RegexOptions.IgnoreCase)] private static partial Regex StorySprites();
    [GeneratedRegex(@"\r\n|\n|\r")] private static partial Regex LineBreak();
    [GeneratedRegex(@"^\s*([\w.]+)\s*=\s*([^;]*)")] private static partial Regex DefItem();
    [GeneratedRegex(@"^\[\s*statedef\s+(-?\d+)[^\]]*\]", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex Statedef();
    [GeneratedRegex(@"^\[\s*state\s+[^\]]*\]", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex StateHead();
}
