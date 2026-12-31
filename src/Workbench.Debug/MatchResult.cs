using System.Text.RegularExpressions;

namespace Workbench.Debug;

/// <summary>MUGENの -log が書いた勝敗。</summary>
/// <param name="Rounds">ラウンドごとの勝った側。0は引き分け。</param>
public sealed partial record MatchResult(int[] Rounds)
{
    public int Wins(int side) => Rounds.Count(r => r == side);
    public string Score => $"{Wins(1)} - {Wins(2)}";

    /// <summary>勝った側。0は引き分け、null は決着の前に終わったか、書かれていない。</summary>
    /// <param name="needed">先に取れば勝ちになる数。引き分けが続いて終わることもある (実測、survey_match.py)。</param>
    public int? Winner(int needed) => Wins(1) >= needed ? 1 : Wins(2) >= needed ? 2 : Rounds.Length > 0 && Rounds[^1] == 0 ? 0 : null;

    public static MatchResult Parse(string text) => new([.. Line().Matches(text).Select(m => int.Parse(m.Groups[1].Value))]);

    /// <summary>読めなければ、1ラウンドも書かれていないものとして返す。</summary>
    public static MatchResult Read(string path)
    {
        try { return Parse(File.ReadAllText(path, System.Text.Encoding.Latin1)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return new([]); }
    }

    [GeneratedRegex(@"^winningteam = (\d+)", RegexOptions.Multiline)] private static partial Regex Line();
}
