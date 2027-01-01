namespace Workbench.Formats;

/// <param name="Kind">ctl コントローラー、trg トリガー、red 参照先、key と def と prm は項目の名前。</param>
/// <param name="Needed">コントローラーなら、必ず書く項目と初めの値。</param>
public sealed record Word(string Kind, string Name, (string Key, string Value)[] Needed, string[] Others, string Suffix, string Japanese, string English, string Chinese)
{
    public string Text(string language) => language switch { "ja" => Japanese, "zh-Hans" => Chinese, _ => English };
    public IEnumerable<string> Keys => Needed.Select(n => n.Key).Concat(Others);
    public override string ToString() => Name;
}

/// <summary>書き方の決まりが違うエンジン。</summary>
public enum EngineKind { WinMugen, Mugen11, Ikemen }

/// <summary>
/// CNSで使える名前。エンジンごとに違う。WinMUGEN と 1.1 は実行ファイルの中の文字と付属の説明書、IKEMEN GO は本体のソースで確かめたもの。
/// </summary>
public sealed class Words
{
    private static readonly Words[] All = [.. Enum.GetValues<EngineKind>().Select(k => new Words(k))];

    /// <summary>選んでいるエンジンの辞書。画面はこれを使う。</summary>
    public static Words Current { get; private set; } = All[0];
    public static event Action? Changed;

    public static Words For(EngineKind kind) => All[(int)kind];

    public static void Use(EngineKind kind)
    {
        if (Current.Engine == kind) return;
        Current = For(kind);
        Changed?.Invoke();
    }

    /// <summary>実行ファイルの周りのファイルから、どのエンジンかを決める。</summary>
    // shortcut: M.U.G.E.N 1.0 も 1.1 とみなす, 1.0 に対応する時に分ける
    public static EngineKind KindOf(string exePath)
    {
        var folder = Path.GetDirectoryName(Path.GetFullPath(exePath))!;
        return Directory.Exists(Path.Combine(folder, "external", "script")) ? EngineKind.Ikemen
            : Directory.Exists(Path.Combine(folder, "Elecbyte.MUGEN.libs")) ? EngineKind.Mugen11 : EngineKind.WinMugen;
    }

    /// <summary>それがあるエンジンの名前。どこにもなければ空。</summary>
    public static string Having(Func<Words, bool> has) => string.Join(", ", All.Where(has).Select(w => w.EngineName));

    public string EngineName => Engine switch { EngineKind.WinMugen => "WinMUGEN", EngineKind.Mugen11 => "M.U.G.E.N 1.1", _ => "IKEMEN GO" };

    public EngineKind Engine { get; }
    public Dictionary<string, Word> Controllers { get; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, Word> Triggers { get; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, Word> StatedefKeys { get; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>どのコントローラーにも書ける項目。</summary>
    public Dictionary<string, Word> CommonKeys { get; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, Word> Parameters { get; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>決まった中から選ぶ値。</summary>
    public Dictionary<string, string[]> Values { get; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>ないと読み込みが止まる項目。/ で区切ったものは、どれか1つでよい。</summary>
    public Dictionary<string, string[]> Musts { get; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>DEFの mugenversion がこれより古いと、読み込みが止まる名前。</summary>
    public Dictionary<string, Version> Since { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>説明書にないが、実行ファイルには文字がある項目。読まれるかどうかを言い切らない。</summary>
    public HashSet<string> Unsure { get; } = new(StringComparer.OrdinalIgnoreCase);

    private Words(EngineKind engine)
    {
        Engine = engine;
        bool Mine(string engines) => engines.AsSpan().IndexOfAny(engine switch { EngineKind.WinMugen => "w", EngineKind.Mugen11 => "1", _ => "in" }) >= 0;
        using var reader = new StreamReader(typeof(Words).Assembly.GetManifestResourceStream("Workbench.Formats.Words.tsv")!);
        while (reader.ReadLine() is { } line)
        {
            if (line.Length == 0 || line[0] == '#') continue;
            var c = line.Split('\t');
            if (c[0] is "val") { Values[c[1]] = c[2].Split(','); continue; }
            if (c[0] is "add" or "del" or "must" or "ver" or "addval" or "quiet")
            {
                if (!Mine(c[2])) continue;
                var names = c[3].Split(',');
                switch (c[0])
                {
                    case "add": Controllers[c[1]] = Controllers[c[1]] with { Others = [.. Controllers[c[1]].Others, .. names] }; break;
                    case "del": Controllers[c[1]] = Controllers[c[1]] with { Others = [.. Controllers[c[1]].Others.Except(names)] }; break;
                    case "quiet": Unsure.UnionWith(names); break;
                    case "must": Musts[c[1]] = names; break;
                    case "ver": Since[c[1]] = Version.Parse(c[3]); break;
                    default: Values[c[1]] = [.. Values.GetValueOrDefault(c[1]) ?? [], .. names]; break;
                }
                continue;
            }
            if (c.Length > 7 && !Mine(c[7])) continue;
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
