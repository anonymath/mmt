using System.Text.RegularExpressions;

namespace Workbench.Formats;

/// <param name="File">DEFに書かれた名前。</param>
/// <param name="Path">実際の場所。見つからなければ null。</param>
/// <param name="IsShared">MUGENの data にある、ほかのキャラも使うファイル。</param>
public sealed record CharacterPart(string File, string? Path, bool IsShared);

/// <param name="Name">見出しや、すぐ上の注釈から取った名前。</param>
/// <param name="IsIgnored">同じ番号を先に読むため、使われない。</param>
public sealed record StateEntry(int Number, string File, int Line, int LastLine, string Type, string Name, bool IsIgnored);

/// <summary>番号や変数の使い方。ステートコントローラーで決める所、トリガーの条件、ほかの値の計算に使う所。</summary>
public enum PlaceUse { Set, Test, Read }

/// <param name="Use">コードでなければ null。</param>
/// <param name="Helper">同じコントローラーの条件に IsHelper があれば、その番号。番号が書かれていなければ空。なければ null。</param>
public sealed record CodePlace(string File, int Line, int? State, string Text, PlaceUse? Use = null, string? Helper = null);

public sealed record VariableUse(string Kind, int Number, List<CodePlace> Places)
{
    public string Name => $"{Kind}({Number})";
}

/// <summary>音を鳴らす場所と番号。</summary>
public sealed record SoundUse(CodePlace Place, int? Group, int? Number);

public enum ReferenceKind { State, Anim, Sound, Sprite }

/// <summary>1キャラのコードの見取り図。作ったあとは変わらないので、画面のスレッドからそのまま読める。</summary>
public sealed partial class CharacterMap
{
    private const int MaxText = 1000;

    public CharacterFiles Files { get; }
    public List<CharacterPart> Parts { get; }
    public List<StateEntry> States { get; } = [];
    /// <summary>試合中の値と結び付けるための、キャラの名前。</summary>
    public string? Name { get; }
    public List<string> Commands { get; }

    public CharacterMap(CharacterFiles files)
    {
        Files = files;
        Name = files.Named("name");
        Parts = [.. files.StateFiles().Append(files.DefName).Select(f =>
        {
            var path = files.Find(f);
            return new CharacterPart(f, path, path is not null && !File.Exists(Path.Combine(files.Folder, f)));
        })];
        var known = new HashSet<int>();
        foreach (var file in files.StateFiles())
        {
            var (blocks, lines) = (files.Blocks(file), files.Lines(file));
            for (var i = 0; i < blocks.Count; i++)
            {
                if (blocks[i] is not { IsStatedef: true, State: { } number } block) continue;
                var end = i + 1;
                while (end < blocks.Count && !blocks[end].IsStatedef && blocks[end].State == number) end++; // ZSSの [Function] は、どのステートでもない
                States.Add(new(number, file, block.Line, blocks[end - 1].LastLine, block.Value("type")?.ToUpperInvariant() ?? "", NameOf(lines, block.Line - 1, ScriptFile.Is(file)), !known.Add(number)));
            }
        }
        States = [.. States.OrderBy(s => s.Number).ThenBy(s => s.IsIgnored)];
        Commands = files.Named("cmd") is { } cmd ? [.. files.Lines(cmd).Select(l => CommandName().Match(l)).Where(m => m.Success).Select(m => m.Groups[1].Value).Distinct()] : [];
        // 点検を裏で進めながら画面からも読めるよう、点検が読むファイルをここですべて読んでおく。
        if (files.Named("anim") is { } air) files.Lines(air);
    }

    /// <param name="at">見出しの行 (0から)。</param>
    internal static string NameOf(string[] lines, int at, bool isScript = false) => NameAt(lines, at, isScript)?.Name ?? "";

    /// <summary>名前と、それが書かれた行 (0から)。</summary>
    public static (int Line, string Name)? NameAt(string[] lines, int at, bool isScript = false)
    {
        var head = lines[at];
        if (!isScript && HeaderName().Match(head) is { Success: true } inside && inside.Groups[1].Value.Trim() is { Length: > 0 } title) return (at, title);
        if (!isScript && head.IndexOf(';') is >= 0 and var c && Clean(head[c..]) is { } side) return (at, side);
        if (isScript && ScriptFile.Code(head) is var code && code.Length < head.Length && Clean(head[code.Length..]) is { } noted) return (at, noted);
        // 注釈のかたまりの、最初の行を名前とみなす。区切り線があれば、その下から数える。
        (int, string)? name = null;
        for (int i = at - 1, blanks = 0; i >= 0 && at - i < 40; i--)
        {
            var line = lines[i].Trim();
            if (line.Length == 0) { if (name is not null || ++blanks > 1) break; continue; }
            if (line[0] != (isScript ? '#' : ';')) break;
            var body = line.TrimStart(';', '#').Trim();
            if (CodeLine().IsMatch(body)) break; // 使うのをやめたコード
            if (Clean(line) is { } text) name = (i, text);
            else if (name is not null) break;
        }
        return name;
    }

    private static string? Clean(string comment)
    {
        var text = comment.Trim(';', ' ', '\t', '\u3000', '-', '=', '*', '#', '~', '/', '_', '■', '□', '●', '○', '◆', '◇', '―', '─', '━', '＝', '－', '|');
        return text.Any(char.IsLetterOrDigit) ? text.Length > 80 ? text[..80] : text : null;
    }

    public StateEntry? State(int number) => States.Find(s => s.Number == number && !s.IsIgnored);

    /// <summary>行を含むステート。</summary>
    public StateEntry? StateAt(string file, int line)
        => States.Where(s => s.File.Equals(file, StringComparison.OrdinalIgnoreCase) && s.Line <= line).MaxBy(s => s.Line);

    private IEnumerable<(string File, CnsBlock Block, int Line, string? Type, string Key, string Value)> Items()
    {
        foreach (var file in Files.StateFiles())
            foreach (var block in Files.Blocks(file))
            {
                var type = block.IsStatedef ? null : block.Value("type")?.ToLowerInvariant();
                foreach (var i in block.Items) yield return (file, block, i.Line, type, i.Key, i.Value);
            }
    }

    private CodePlace Place(string file, int line, CnsBlock? block = null, PlaceUse? use = null)
    {
        var text = Files.Lines(file)[line - 1].Trim();
        return new(file, line, block?.State, text.Length > MaxText ? text[..MaxText] : text, use, block is null ? null : HelperOf(block));
    }

    private static bool IsTrigger(string key) => key.StartsWith("trigger", StringComparison.Ordinal);

    // shortcut: 条件の書き方だけを見る。!(IsHelper(1) || …) のように括弧ごと否定したものは、ヘルパーと数えてしまう。
    private static string? HelperOf(CnsBlock block)
    {
        var found = block.Items.Where(i => IsTrigger(i.Key)).SelectMany(i => HelperTest().Matches(i.Value)).Select(m => m.Groups[1].Value.Trim()).Distinct().ToList();
        return found.Count == 0 ? null : string.Join(", ", found.Where(n => n.Length > 0));
    }

    /// <summary>自分の変数を使っている場所。相手やターゲットの変数は数えない。</summary>
    public List<VariableUse> Variables()
    {
        var found = new Dictionary<(string, int), List<CodePlace>>();
        foreach (var (file, block, line, type, key, value) in Items())
        {
            var used = new HashSet<(string, int, PlaceUse)>();
            if (type is "varset" or "varadd" or "parentvarset" or "parentvaradd" or "varrandom" && (key is "v" or "fv") && int.TryParse(value, out var direct)) used.Add((key == "v" ? "var" : "fvar", direct, PlaceUse.Set));
            foreach (var text in new[] { key, value })
                foreach (Match m in Variable().Matches(text))
                    if (!m.Groups[1].Success && int.TryParse(m.Groups[3].Value, out var n))
                        used.Add((m.Groups[2].Value.ToLowerInvariant(), n, (object)text == key || text.AsSpan(m.Index + m.Length).TrimStart().StartsWith(":=") ? PlaceUse.Set : IsTrigger(key) ? PlaceUse.Test : PlaceUse.Read));
            foreach (var (kind, number, use) in used)
            {
                if (!found.TryGetValue((kind, number), out var places)) found[(kind, number)] = places = [];
                places.Add(Place(file, line, block, use));
            }
        }
        string[] order = ["var", "fvar", "sysvar", "sysfvar"];
        return [.. found.Select(f => new VariableUse(f.Key.Item1, f.Key.Item2, f.Value)).OrderBy(v => Array.IndexOf(order, v.Kind)).ThenBy(v => v.Number)];
    }

    /// <summary>自分のSNDの音を鳴らす場所。番号が式で決まる所は null にする。</summary>
    public List<SoundUse> Sounds()
    {
        List<SoundUse> found = [];
        foreach (var (file, block, line, type, key, value) in Items())
        {
            var isPlay = type == "playsnd" && key == "value";
            if (!isPlay && key is not ("hitsound" or "guardsound" or "sound")) continue;
            // PlaySndは F を付けると、ほかは S を付けないと、キャラではなくMUGEN共通の音になる。
            var mark = SoundMark().Match(value);
            if (mark.Success ? mark.Value is "F" or "f" : !isPlay) continue;
            var (parts, depth, at) = (value[mark.Length..], 0, -1);
            for (var i = 0; i < parts.Length && at < 0; i++)
                if (parts[i] == '(') depth++; else if (parts[i] == ')') depth--; else if (parts[i] == ',' && depth == 0) at = i;
            int? Number(string s) => int.TryParse(s, out var n) ? n : null;
            found.Add(new(Place(file, line, block, PlaceUse.Set), Number(at < 0 ? parts : parts[..at]), at < 0 ? 0 : Number(parts[(at + 1)..])));
        }
        return found;
    }

    /// <param name="second">音と絵の、グループの中の番号。null ならグループ全体。</param>
    public List<CodePlace> References(ReferenceKind kind, int number, int? second = null)
    {
        List<CodePlace> found = [];
        if (kind == ReferenceKind.Sprite)
        {
            if (Files.Named("anim") is not { } air) return found;
            var lines = Files.Lines(air);
            for (var i = 0; i < lines.Length; i++)
                if (Picture().Match(lines[i]) is { Success: true } m && Same(m.Groups[1].Value, number) && (second is null || Same(m.Groups[2].Value, second.Value))) found.Add(Place(air, i + 1));
            return found;
        }
        foreach (var (file, block, line, type, key, value) in Items())
        {
            var isSet = kind == ReferenceKind.Sound || (kind == ReferenceKind.State ? IsStateNumber(type, key) : IsAnimNumber(type, key) || key is "sparkno" or "guard.sparkno");
            if (kind switch
            {
                ReferenceKind.State => IsStateNumber(type, key) ? HasNumber(value, number) : Compares(StateTest(), value, number),
                ReferenceKind.Anim => IsAnimNumber(type, key) ? HasNumber(value, number) : key is "sparkno" or "guard.sparkno" ? value.StartsWith('S') && HasNumber(value[1..], number) : Compares(AnimTest(), value, number) || AnimExists().Matches(value).Any(m => Same(m.Groups[1].Value, number)),
                _ => (type == "playsnd" && key == "value" || key is "hitsound" or "guardsound" or "sound") && Sound().Match(value) is { Success: true } s && Same(s.Groups[1].Value, number) && (second is null || Same(s.Groups[2].Value, second.Value)),
            }) found.Add(Place(file, line, block, isSet ? PlaceUse.Set : IsTrigger(key) ? PlaceUse.Test : PlaceUse.Read));
        }
        return found;
    }

    private static bool IsStateNumber(string? type, string key) => key is "stateno" or "p1stateno" or "p2stateno" or "partnerstateno" || (key == "value" && type is ("changestate" or "selfstate" or "targetstate"));
    private static bool IsAnimNumber(string? type, string key) => key is "anim" or "projanim" or "projhitanim" or "projremanim" or "projcancelanim" || (key == "value" && type is ("changeanim" or "changeanim2"));
    private static bool Same(string text, int number) => int.TryParse(text, out var n) && n == number;
    private static bool HasNumber(string value, int number) => Number().Matches(value).Any(m => Same(m.Value, number));

    private static bool Compares(Regex test, string value, int number) => test.Matches(value).Any(m => m.Groups[3].Success
        ? int.TryParse(m.Groups[2].Value, out var from) && int.TryParse(m.Groups[3].Value, out var to) && from <= number && number <= to
        : Same(m.Groups[2].Value, number));

    private const RegexOptions Any = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
    [GeneratedRegex(@"^\s*\[\s*statedef\s+-?\d+\s*,?([^\]]*)\]", Any)] private static partial Regex HeaderName();
    [GeneratedRegex(@"^([\w.()]+\s*=|\[[^\]]*\]\s*$)")] private static partial Regex CodeLine();
    [GeneratedRegex(@"^\s*name\s*=\s*""([^""]*)""", Any)] private static partial Regex CommandName();
    [GeneratedRegex(@"(\b(?:enemy|enemynear|target|partner|playerid)\s*(?:\([^()]*\))?\s*,\s*)?\b((?:sys)?f?var)\s*\(\s*(\d+)\s*\)", Any)] private static partial Regex Variable();
    // コンマの後ろは root, IsHelper のような相手の条件。! と = 0 は、ヘルパーでない時。
    [GeneratedRegex(@"\bishelper\b(?<![!,]\s*ishelper)(?:\s*\(([^()]*)\))?(?!\s*=\s*0\b)(?!\s*\()", Any)] private static partial Regex HelperTest();
    [GeneratedRegex(@"\b((?:prev|p2)?stateno)\s*(?:!?=|[<>]=?)\s*(?:[\[(]\s*(?=-?\d+\s*,))?(-?\d+)\b(?:\s*,\s*(-?\d+)\s*[\])])?", Any)] private static partial Regex StateTest();
    [GeneratedRegex(@"\b(anim)\s*(?:!?=|[<>]=?)\s*(?:[\[(]\s*(?=-?\d+\s*,))?(-?\d+)\b(?:\s*,\s*(-?\d+)\s*[\])])?", Any)] private static partial Regex AnimTest();
    [GeneratedRegex(@"\b(?:self)?animexist\s*\(\s*(\d+)\s*\)", Any)] private static partial Regex AnimExists();
    [GeneratedRegex(@"(?<![\w.(])-?\d+(?![\w.])|(?<=[(,]\s*)-?\d+(?![\w.])")] private static partial Regex Number();
    [GeneratedRegex(@"^[sSfF](?=[\s\d(+-])")] private static partial Regex SoundMark();
    [GeneratedRegex(@"^[sSfF]?\s*(\d+)\s*(?:,\s*(\d+))?")] private static partial Regex Sound();
    [GeneratedRegex(@"^\s*(-?\d+)\s*,\s*(-?\d+)\s*,")] private static partial Regex Picture();
}
