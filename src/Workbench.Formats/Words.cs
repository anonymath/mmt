namespace Workbench.Formats;

/// <param name="Kind">ctl コントローラー、trg トリガー、red 参照先、key と def と prm は項目の名前。</param>
/// <param name="Needed">コントローラーなら、必ず書く項目と初めの値。</param>
public sealed record Word(string Kind, string Name, (string Key, string Value)[] Needed, string[] Others, string Suffix, string Japanese, string English, string Chinese)
{
    public string Text(string language) => language switch { "ja" => Japanese, "zh-Hans" => Chinese, _ => English };
    public IEnumerable<string> Keys => Needed.Select(n => n.Key).Concat(Others);
    public override string ToString() => Name;
}

/// <summary>CNSで使える名前。名前は WinMUGEN 2002.04.14 の実行ファイルの中の文字と、付属の説明書で確かめたもの。</summary>
public static class Words
{
    public static Dictionary<string, Word> Controllers { get; } = new(StringComparer.OrdinalIgnoreCase);
    public static Dictionary<string, Word> Triggers { get; } = new(StringComparer.OrdinalIgnoreCase);
    public static Dictionary<string, Word> StatedefKeys { get; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>どのコントローラーにも書ける項目。</summary>
    public static Dictionary<string, Word> CommonKeys { get; } = new(StringComparer.OrdinalIgnoreCase);
    public static Dictionary<string, Word> Parameters { get; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>決まった中から選ぶ値。</summary>
    public static Dictionary<string, string[]> Values { get; } = new(StringComparer.OrdinalIgnoreCase);

    static Words()
    {
        using var reader = new StreamReader(typeof(Words).Assembly.GetManifestResourceStream("Workbench.Formats.Words.tsv")!);
        while (reader.ReadLine() is { } line)
        {
            if (line.Length == 0 || line[0] == '#') continue;
            var c = line.Split('\t');
            if (c[0] == "val") { Values[c[1]] = c[2].Split(','); continue; }
            var isController = c[0] == "ctl";
            var word = new Word(c[0], c[1],
                isController ? [.. c[2].Split(';', StringSplitOptions.RemoveEmptyEntries).Select(p => p.Split('=', 2)).Select(p => (p[0], p[1]))] : [],
                c[3].Split(',', StringSplitOptions.RemoveEmptyEntries), isController ? "" : c[2], c[4], c[5], c[6]);
            (c[0] switch { "ctl" => Controllers, "def" => StatedefKeys, "key" => CommonKeys, "prm" => Parameters, _ => Triggers })[c[1]] = word;
        }
        // 飛び道具には、攻撃の項目もすべて書ける。
        var (projectile, hit) = (Controllers["Projectile"], Controllers["HitDef"]);
        Controllers["Projectile"] = projectile with { Others = [.. projectile.Others, .. hit.Keys.Except(projectile.Keys)] };
        Controllers["ReversalDef"] = Controllers["ReversalDef"] with { Others = [.. hit.Keys.Where(k => k != "attr").Except(Controllers["ReversalDef"].Keys)] };
    }
}
