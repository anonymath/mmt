using System.Text.RegularExpressions;

namespace Workbench.Formats;

/// <summary>[Command] 1つ。</summary>
public sealed record CommandEntry(CnsBlock Block)
{
    public string Name => Block.Value("name")?.Trim('"') ?? "";
    public string Input => Block.Value("command") ?? "";
    /// <summary>省略した時は null。[Defaults] の値が使われる。</summary>
    public int? Time => int.TryParse(Block.Value("time"), out var n) ? n : null;
    public int? Buffer => int.TryParse(Block.Value("buffer.time"), out var n) ? n : null;
}

/// <summary>[Statedef -1] の中の [State] 1つ。</summary>
/// <param name="Start">すぐ上に付いた注釈も含めた、最初の行。</param>
public sealed record CommandMove(CnsBlock Block, int Start, string Name)
{
    public string Type => Block.Value("type") ?? "";
    public bool IsMove => Type.Equals("ChangeState", StringComparison.OrdinalIgnoreCase);
    public string? Value => Block.Value("value");
    public List<CnsItem> Triggers { get; } = Block.Items.FindAll(i => i.Key.StartsWith("trigger", StringComparison.Ordinal));
    /// <summary>条件に書かれたコマンドの名前。</summary>
    public List<string> Commands { get; } = [.. Block.Items.SelectMany(i => CommandFile.UsedIn(i.Value)).Distinct()];
}

/// <summary>CMDの中身。読み取りだけを行う。</summary>
public sealed partial class CommandFile
{
    /// <summary>名前の種類の上限。本体は128と言うが、2つは本体が使う (実測)。同じ名前は何個あってもよい。</summary>
    public const int MaxNames = 126;

    public List<CommandEntry> Commands { get; } = [];
    /// <summary>書かれた順。上にあるものほど優先される。</summary>
    public List<CommandMove> Moves { get; } = [];
    /// <summary>[Statedef -1] の行。</summary>
    public int? StatedefLine { get; }
    public int DefaultTime { get; } = 15;
    public int DefaultBuffer { get; } = 1;
    public int NameCount => Commands.Select(c => c.Name).Distinct().Count();

    public CommandFile(string[] lines)
    {
        CnsBlock? now = null;
        var (isDefaults, isMinusOne) = (false, false);
        for (var i = 0; i < lines.Length; i++)
        {
            var s = CharacterFiles.Code(lines[i]).Trim();
            if (s.Length == 0) continue;
            if (s[0] == '[')
            {
                (now, isDefaults) = (null, false);
                if (CharacterFiles.SectionOf(s) is not { } section) continue;
                if (section == "command") Commands.Add(new(now = new(i + 1, false, null, s, [])));
                else if (section == "defaults") isDefaults = true;
                else if (Statedef().Match(section) is { Success: true } d)
                {
                    // 同じ番号の2つ目は使われない。
                    isMinusOne = d.Groups[1].Value == "-1" && StatedefLine is null;
                    if (isMinusOne) StatedefLine = i + 1;
                }
                else if (isMinusOne && section.StartsWith("state", StringComparison.Ordinal))
                {
                    var start = i;
                    while (start > 0 && lines[start - 1].TrimStart().StartsWith(';')) start--;
                    var name = s.IndexOf(',') is > 0 and var comma ? s[(comma + 1)..].TrimEnd(']').Trim() : "";
                    _moves.Add((now = new(i + 1, false, -1, s, []), start + 1, name));
                }
            }
            else if (s.IndexOf('=') is > 0 and var at)
            {
                var item = new CnsItem(i + 1, s[..at].Trim().ToLowerInvariant(), s[(at + 1)..].Trim());
                now?.Items.Add(item);
                if (isDefaults && int.TryParse(item.Value, out var n))
                {
                    if (item.Key == "command.time") DefaultTime = n;
                    else if (item.Key == "command.buffer.time") DefaultBuffer = n;
                }
            }
        }
        Moves.AddRange(_moves.Select(m => new CommandMove(m.Block, m.Start, m.Name)));
    }

    private readonly List<(CnsBlock Block, int Start, string Name)> _moves = [];

    /// <summary>条件式の中で使われているコマンドの名前。</summary>
    public static IEnumerable<string> UsedIn(string code) => Use().Matches(code).Select(m => m.Groups[2].Value);

    /// <summary>条件式の中の名前を替える。</summary>
    public static string Rename(string code, string from, string to) => Use().Replace(code, m => m.Groups[2].Value == from ? $"{m.Groups[1].Value}\"{to}\"" : m.Value);

    /// <summary>入力を、順番に分けたもの。</summary>
    public static List<string> Split(string input) => input.Trim().Length == 0 ? [] : [.. input.Split(',').Select(p => p.Trim())];

    /// <summary>決まった書き方か。そうでない時は、起動が止まるか、読めた所より後ろが無視される (実測、survey_cmd.py)。</summary>
    public static bool IsPlain(string part) => Part().IsMatch(part);

    [GeneratedRegex(@"^statedef\s+(-?\d+)")] private static partial Regex Statedef();
    [GeneratedRegex(@"((?<![\w.])command\s*!?=\s*)""([^""]*)""", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex Use();
    [GeneratedRegex(@"^[>~/$N\d]*(?:[UD][BF]|[BF][UD]|[UDBFN]|[abcxyzs])(?:\+(?:[UD][BF]|[BF][UD]|[UDBF]|[abcxyzs]))*$")] private static partial Regex Part();
}

/// <summary>入力の1つ分。記号と、同時に押すキー。</summary>
/// <param name="Charge">離すまでに押し続けるフレーム。</param>
public sealed partial record CommandPart(bool IsStrict, bool IsRelease, int Charge, bool IsHold, bool IsWide, string Keys)
{
    /// <summary>記号の並びが決まった形でなければ null。その部分には触らない。</summary>
    public static CommandPart? Read(string text) => Form().Match(text) is { Success: true } m
        ? new(m.Groups[1].Length > 0, m.Groups[2].Length > 0, int.TryParse(m.Groups[3].Value, out var n) ? n : 0, m.Groups[4].Length > 0, m.Groups[5].Length > 0, m.Groups[6].Value) : null;

    public override string ToString() => (IsStrict ? ">" : "") + (IsRelease ? "~" + (Charge > 0 ? Charge : "") : IsHold ? "/" : "") + (IsWide ? "$" : "") + Keys;

    [GeneratedRegex(@"^(>?)(?:(~)(\d*)|(/))?(\$?)([A-Za-z]+(?:\+[A-Za-z]+)*)$")] private static partial Regex Form();
}
