using System.Text;
using System.Text.RegularExpressions;

namespace Workbench.Formats;

/// <summary>何もない所から、そのまま試合に出せる一番小さなキャラを作る。</summary>
public static partial class NewCharacter
{
    // A=立ち、C=しゃがみ、J=空中、L=倒れている。絵は「グループ,番号,時間」。最後の数字の組に / が付くものは攻撃の判定。
    private const string Anims = """
        0|Standing|A|0,0,30 0,1,30
        5|Turning|A|5,0,4
        6|Turning while crouching|C|10,0,4
        10|Stand to crouch|C|10,0,4
        11|Crouching|C|11,0,-1
        12|Crouch to stand|C|10,0,4
        20|Walking forwards|A|20,0,7 20,1,7 20,2,7 20,3,7
        21|Walking backwards|A|20,3,7 20,2,7 20,1,7 20,0,7
        40|Jump start|A|10,0,-1
        41|Jump up|J|41,0,-1
        42|Jump forwards|J|41,0,-1
        43|Jump backwards|J|41,0,-1
        44|Coming down|J|41,1,-1
        45|Coming down (forwards)|J|41,1,-1
        46|Coming down (backwards)|J|41,1,-1
        47|Landing|C|10,0,4
        100|Run|A|100,0,5 100,1,5 100,2,5 100,3,5
        105|Hop back|J|105,0,-1
        120|Start guarding (standing)|A|120,0,3
        121|Start guarding (crouching)|C|121,0,3
        122|Start guarding (air)|J|122,0,3
        130|Guard (standing)|A|120,0,-1
        131|Guard (crouching)|C|121,0,-1
        132|Guard (air)|J|122,0,-1
        140|Stop guarding (standing)|A|120,0,3
        141|Stop guarding (crouching)|C|121,0,3
        142|Stop guarding (air)|J|122,0,3
        150|Guarding a hit (standing)|A|120,0,8
        151|Guarding a hit (crouching)|C|121,0,8
        152|Guarding a hit (air)|J|122,0,8
        170|Lose|A|170,0,-1
        175|Draw|A|170,0,-1
        180|Win|A|0,0,10 180,0,-1
        195|Taunt|A|195,0,40
        200|Standing punch|A|200,0,4 200,1,4/14,-86,48,-70 200,1,6 200,0,4
        230|Standing kick|A|230,0,5 230,1,5/12,-72,56,-44 230,1,6 230,0,5
        400|Crouching punch|C|11,0,3 400,0,4/14,-62,46,-44 400,0,5 11,0,3
        430|Crouching kick|C|11,0,4 430,0,4/12,-36,54,-4 430,0,6 11,0,4
        600|Jumping punch|J|41,0,3 600,0,8/10,-76,42,-40 600,0,-1
        630|Jumping kick|J|41,0,4 630,0,10/6,-56,46,-14 630,0,-1
        5000|Hit high (light)|A|5000,0,12
        5001|Hit high (medium)|A|5000,0,2 5000,10,12
        5002|Hit high (hard)|A|5000,0,2 5000,10,2 5000,20,14
        5005|Recover from high hit (light)|A|5000,0,4
        5006|Recover from high hit (medium)|A|5000,10,3 5000,0,4
        5007|Recover from high hit (hard)|A|5000,20,3 5000,10,3 5000,0,4
        5010|Hit low (light)|A|5010,0,12
        5011|Hit low (medium)|A|5010,0,2 5010,10,12
        5012|Hit low (hard)|A|5010,0,2 5010,10,2 5010,20,14
        5015|Recover from low hit (light)|A|5010,0,4
        5016|Recover from low hit (medium)|A|5010,10,3 5010,0,4
        5017|Recover from low hit (hard)|A|5010,20,3 5010,10,3 5010,0,4
        5020|Hit while crouching (light)|C|5020,0,12
        5021|Hit while crouching (medium)|C|5020,0,2 5020,10,12
        5022|Hit while crouching (hard)|C|5020,0,2 5020,10,2 5020,20,14
        5025|Recover while crouching (light)|C|5020,0,4
        5026|Recover while crouching (medium)|C|5020,10,3 5020,0,4
        5027|Recover while crouching (hard)|C|5020,20,3 5020,10,3 5020,0,4
        5030|Knocked back|J|5030,0,3 5030,10,14
        5035|Knocked back (transition)|J|5030,10,5
        5040|Air recover|J|41,1,-1
        5050|Falling|J|5030,10,4 5030,30,-1
        5060|Falling (coming down)|J|5030,40,-1
        5070|Tripped|J|5030,30,-1
        5080|Hit while lying|L|5040,20,-1
        5090|Hit while lying (into the air)|J|5030,30,-1
        5100|Hitting the ground|L|5040,0,3
        5110|Lying down|L|5040,10,-1
        5120|Getting up|C|11,0,8 10,0,5
        5160|Bouncing|J|5030,30,-1
        5170|Hitting the ground again|L|5040,0,3
        5200|Recovering near the ground|J|5030,10,3 41,1,-1
        5210|Recovering in the air|J|105,0,8 41,1,-1
        5300|Dizzy|A|5000,0,12 5000,10,12 5000,0,12 5010,0,12
        """;

    [GeneratedRegex("^(?!(CON|PRN|AUX|NUL|COM[0-9]|LPT[0-9])$)[A-Za-z0-9_-]{1,30}$", RegexOptions.IgnoreCase)]
    private static partial Regex FolderRule();

    /// <summary>MUGENはフォルダーの名前の空白で読む所を区切り、ほかの言語のパソコンでは日本語の名前が化ける。</summary>
    public static bool IsUsableFolder(string name) => FolderRule().IsMatch(name);

    /// <summary>DEFの "" の中に書ける名前か。</summary>
    public static bool IsUsableTitle(string title) => title.Trim().Length > 0 && !title.Any(c => c is '"' or ';' || char.IsControl(c));

    /// <param name="folder">まだないフォルダー。</param>
    /// <returns>作ったDEFの場所。</returns>
    /// <exception cref="EncoderFallbackException">名前に、ふだんの文字コードで書けない文字がある。</exception>
    public static string Create(string folder, string title, string author)
    {
        if (Path.Exists(folder)) throw new IOException(folder);
        var name = Path.GetFileName(folder);
        var encoding = Encoding.GetEncoding(TextFile.Usual, EncoderFallback.ExceptionFallback, DecoderFallback.ReplacementFallback);
        var (first, second) = (Mannequin.Palette(215), Mannequin.Palette(0));
        var sprites = Mannequin.Sprites(first);
        // 名前が書けるかは、フォルダーを作る前に確かめる。
        List<(string Name, Action<Stream> Write)> files =
        [
            (name + ".def", Text(Template("def").Replace("{name}", name).Replace("{title}", title.Trim()).Replace("{author}", author.Trim()).Replace("{date}", DateTime.Now.ToString("MM,dd,yyyy", System.Globalization.CultureInfo.InvariantCulture)))),
            (name + ".cns", Text(Template("cns"))), (name + ".cmd", Text(Template("cmd"))), (name + ".air", Text(Air())),
            (name + ".sff", s => SpriteFile.Empty().Write(s, sprites)), (name + ".snd", s => SoundFile.Read([]).Write(s, [])),
            (name + "1.act", s => s.Write(first.ToAct())), (name + "2.act", s => s.Write(second.ToAct())),
        ];
        Directory.CreateDirectory(folder);
        try
        {
            foreach (var (file, write) in files)
            {
                using var stream = new FileStream(Path.Combine(folder, file), FileMode.CreateNew);
                write(stream);
            }
        }
        catch { Directory.Delete(folder, true); throw; } // 上で自分が作ったフォルダーだけ
        return Path.Combine(folder, name + ".def");

        Action<Stream> Text(string text) { var bytes = encoding.GetBytes(text.ReplaceLineEndings("\r\n")); return s => s.Write(bytes); }
    }

    private static string Template(string kind)
    {
        using var reader = new StreamReader(typeof(NewCharacter).Assembly.GetManifestResourceStream("Workbench.Formats.NewCharacter." + kind)!);
        return reader.ReadToEnd();
    }

    private static string Air()
    {
        var air = new StringBuilder();
        foreach (var line in Anims.ReplaceLineEndings("\n").Split('\n'))
        {
            var parts = line.Split('|');
            var body = parts[2] switch { "A" => "-13, -96, 13, 0", "C" => "-15, -70, 17, 0", "J" => "-15, -92, 15, -12", _ => "-45, -18, 40, 0" };
            air.Append($"; {parts[1]}\n[Begin Action {parts[0]}]\nClsn2Default: 1\n Clsn2[0] = {body}\n");
            foreach (var frame in parts[3].Split(' '))
            {
                var at = frame.Split('/');
                if (at.Length > 1) air.Append($"Clsn1: 1\n Clsn1[0] = {at[1].Replace(",", ", ")}\n");
                var numbers = at[0].Split(',');
                air.Append($"{numbers[0]}, {numbers[1]}, 0, 0, {numbers[2]}\n");
            }
            air.Append('\n');
        }
        return air.ToString();
    }
}
