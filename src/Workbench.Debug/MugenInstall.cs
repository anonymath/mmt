using System.Buffers;
using System.Text;
using System.Text.RegularExpressions;

namespace Workbench.Debug;

/// <summary>1人分の対戦設定。Life と Power は null ならMUGENの既定値。</summary>
public sealed record PlayerSetup(string Character, int Color = 1, bool IsAi = false, int? Life = null, int? Power = null);

/// <summary>P1とP3、P2とP4が組む。</summary>
/// <param name="Rounds">先に取れば勝ちになる数。null なら、終わらせるまで続く。</param>
/// <param name="Time">制限時間 (秒)。0なら無制限、null ならMUGENの設定のまま。</param>
public sealed record MatchSetup(PlayerSetup P1, PlayerSetup P2, string Stage, int? Rounds = null, PlayerSetup? P3 = null, PlayerSetup? P4 = null, int? Time = null)
{
    public IEnumerable<(int Number, PlayerSetup Player)> Players() => new[] { (1, P1), (2, P2), (3, P3), (4, P4) }.Where(p => p.Item2 is not null).Select(p => (p.Item1, p.Item2!));

    /// <summary>全員がAI。MUGENのWATCHと同じ対戦。</summary>
    public bool IsWatch => Players().All(p => p.Player.IsAi);

    /// <summary>MUGENの中の数え方での制限時間。99秒の時に5999になるのに合わせる (実測、survey_match.py)。</summary>
    internal int? Ticks => Time is not { } seconds ? null : seconds == 0 ? -1 : seconds * 60 + 59;
}

/// <param name="Path">select.def の場所。</param>
public sealed record SelectScreen(string Path, int Columns, int Rows);

/// <summary>登録されたMUGENのフォルダー。読み取りだけを行う。</summary>
public sealed partial class MugenInstall(string exePath)
{
    public string ExePath => exePath;
    public bool IsIkemen { get; } = Workbench.Formats.Words.KindOf(exePath) == Workbench.Formats.EngineKind.Ikemen;
    public string Folder { get; } = Path.GetDirectoryName(Path.GetFullPath(exePath))!;

    /// <summary>chars の中のキャラ。chars からの相対パスで返す。</summary>
    public List<string> Characters() => Definitions("chars", CommandLine());

    /// <summary>起動した時にだけ読まれる、設定のファイル。</summary>
    public string ConfigPath => IsIkemen ? Path.Combine(Folder, "external", "script", "main.lua") : Path.Combine(Folder, "data", "mugen.cfg");

    /// <summary>このフォルダーのゲームが動いているか。</summary>
    public bool IsRunning() => System.Diagnostics.Process.GetProcessesByName(Path.GetFileNameWithoutExtension(ExePath)).Any(p =>
    {
        using (p)
            try { return string.Equals(p.MainModule?.FileName, Path.GetFullPath(ExePath), StringComparison.OrdinalIgnoreCase); }
            catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException) { return false; } // 終わる所か、見る許しがない
    });

    /// <summary>今の画面パックのキャラセレクト。select.def が見つからなければ null。</summary>
    public SelectScreen? SelectScreen() => new SceneFiles(Folder, []).Screen();

    /// <summary>select.def に書いてあるキャラを、書いてある順に。</summary>
    public List<string> RegisteredCharacters() => [.. new SceneFiles(Folder, []).Registered().Select(f => Path.GetRelativePath(Path.Combine(Folder, "chars"), f).Replace('\\', '/')).Distinct(StringComparer.OrdinalIgnoreCase)];

    /// <summary>stages の中のステージ。stages からの相対パスで、.def は付けない。</summary>
    public List<string> Stages() => [.. Definitions("stages", StageHeader()).Select(s => s[..^4])];

    /// <summary>1試合に読み込める、違うキャラの数。mugen.cfg の PlayerCache に2人分を足した数になる (実測、survey_match.py)。読めなければ null。</summary>
    public int? CharacterLimit()
    {
        try { return CacheLine().Match(File.ReadAllText(Path.Combine(Folder, "data", "mugen.cfg"), Encoding.Latin1)) is { Success: true } m ? 2 + int.Parse(m.Groups[1].Value) : null; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or OverflowException) { return null; }
    }

    [GeneratedRegex(@"^[ \t]*PlayerCache[ \t]*=[ \t]*(\d+)", RegexOptions.Multiline | RegexOptions.IgnoreCase)] private static partial Regex CacheLine();

    /// <summary>クイックVSの引数。MUGENの -h に載っているものだけを使う。</summary>
    /// <param name="log">勝敗を書いてもらうファイル。</param>
    public static List<string> Arguments(MatchSetup setup, string? log = null, bool isIkemen = false)
    {
        // -loadmotif がないと、値を送るLuaが読み込まれる前に試合が始まる。
        List<string> args = isIkemen ? ["-loadmotif", "-windowed"] : [];
        foreach (var (n, p) in setup.Players())
        {
            args.AddRange([$"-p{n}", CharacterArgument(p.Character), $"-p{n}.color", $"{p.Color}"]);
            if (p.IsAi) args.AddRange([$"-p{n}.ai", isIkemen ? "8" : "1"]);
            if (p.Life is { } life) args.AddRange([isIkemen ? $"-p{n}.lifeMax" : $"-p{n}.life", $"{life}"]); // IKEMENの life は1本目だけに効く。MUGENは最大体力ごと変わる
            if (p.Power is { } power) args.AddRange([$"-p{n}.power", $"{power}"]);
        }
        args.AddRange(["-s", setup.Stage]);
        if (setup.Rounds is { } rounds) args.AddRange(["-rounds", $"{rounds}"]);
        if (log is not null) args.AddRange(["-log", log]);
        return args;
    }

    /// <summary>「名前/名前.def」は名前だけにする。それ以外は相対パスのまま渡せる。</summary>
    private static string CharacterArgument(string character)
    {
        var parts = character.Split('/');
        return parts.Length == 2 && parts[1].Equals(parts[0] + ".def", StringComparison.OrdinalIgnoreCase) ? parts[0] : character;
    }

    private List<string> Definitions(string sub, Regex marker)
    {
        var root = Path.Combine(Folder, sub);
        if (!Directory.Exists(root)) return [];
        var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, MatchCasing = MatchCasing.CaseInsensitive };
        return [.. Directory.EnumerateFiles(root, "*.def", options).AsParallel().WithDegreeOfParallelism(Math.Min(4, Environment.ProcessorCount)).Where(f => Matches(f, marker))
            .Select(f => Path.GetRelativePath(root, f).Replace('\\', '/')).OrderBy(f => f, StringComparer.CurrentCultureIgnoreCase)];
    }

    private static bool Matches(string file, Regex marker)
    {
        try
        {
            // DEFの判別に使う行は英数字だけなので、文字コードによらず1バイトずつ読めばよい。
            using var reader = new StreamReader(file, Encoding.Latin1);
            var head = ArrayPool<char>.Shared.Rent(256 * 1024);
            try { return marker.IsMatch(head.AsSpan(0, reader.ReadBlock(head, 0, 256 * 1024))); }
            finally { ArrayPool<char>.Shared.Return(head); }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    [GeneratedRegex(@"^[ \t]*cmd[ \t]*=", RegexOptions.Multiline | RegexOptions.IgnoreCase)] private static partial Regex CommandLine();
    [GeneratedRegex(@"^[ \t]*\[[ \t]*StageInfo", RegexOptions.Multiline | RegexOptions.IgnoreCase)] private static partial Regex StageHeader();
}
