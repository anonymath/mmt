using Workbench.Formats;

namespace Workbench.App.Sprites;

/// <summary>まとめて変える量。すべて0なら変わらない。</summary>
/// <param name="Hue">-180〜180。</param>
/// <param name="Vivid">彩度。-100〜100。</param>
/// <param name="Light">明度。-100〜100。</param>
/// <param name="IsOneHue">一番鮮やかな色の色相に、全部をそろえてから動かす。灰色の部分にも、まとまった色が付く。</param>
public sealed record ColorShift(int Hue = 0, int Vivid = 0, int Light = 0, int Red = 0, int Green = 0, int Blue = 0, bool IsOneHue = false);

/// <summary>パレットの色の計算。元のパレットは変えない。</summary>
public static class PaletteEdits
{
    public static (byte R, byte G, byte B) ColorAt(this SpritePalette p, int i) => (p.Rgb[i * 3], p.Rgb[i * 3 + 1], p.Rgb[i * 3 + 2]);

    /// <summary>色が違う番号の数。</summary>
    public static int Differences(SpritePalette a, SpritePalette b) => Enumerable.Range(0, 256).Count(i => a.ColorAt(i) != b.ColorAt(i));

    /// <summary>選んだ番号の色だけを替える。</summary>
    public static SpritePalette With(this SpritePalette from, IEnumerable<(int Index, (byte R, byte G, byte B) Color)> changes)
    {
        var rgb = (byte[])from.Rgb.Clone();
        foreach (var (i, c) in changes) (rgb[i * 3], rgb[i * 3 + 1], rgb[i * 3 + 2]) = c;
        return from.Changed(rgb);
    }

    public static SpritePalette Adjust(SpritePalette from, IReadOnlyCollection<int> chosen, ColorShift shift)
    {
        var hue = 0.0;
        if (shift.IsOneHue && chosen.Count > 0)
            hue = chosen.Select(i => from.ColorAt(i)).Select(c => (Hsv: ToHsv(c), Chroma: Math.Max(c.R, Math.Max(c.G, c.B)) - Math.Min(c.R, Math.Min(c.G, c.B)))).MaxBy(x => x.Chroma).Hsv.H;
        return from.With(chosen.Select(i => (i, Shift(from.ColorAt(i)))));

        (byte, byte, byte) Shift((byte R, byte G, byte B) c)
        {
            if (shift.IsOneHue || shift.Hue != 0 || shift.Vivid != 0 || shift.Light != 0)
            {
                var (h, s, v) = ToHsv(c);
                // 灰色には色相がないので、彩度を足しても赤くしない。
                if (s > 0 || shift.IsOneHue) s = Math.Clamp(s + shift.Vivid / 100.0, 0, 1);
                c = FromHsv((shift.IsOneHue ? hue : h) + shift.Hue, s, Math.Clamp(v + shift.Light / 100.0, 0, 1));
            }
            return (Clamp(c.R + shift.Red), Clamp(c.G + shift.Green), Clamp(c.B + shift.Blue));
        }
    }

    /// <summary>両端の色はそのままで、間を同じ間隔の色にする。</summary>
    public static SpritePalette Blend(SpritePalette from, IReadOnlyList<int> chosen)
    {
        if (chosen.Count < 3) return from;
        var (a, b, last) = (from.ColorAt(chosen[0]), from.ColorAt(chosen[^1]), chosen.Count - 1.0);
        byte Between(byte x, byte y, int i) => (byte)Math.Round(x + (y - x) * i / last);
        return from.With(chosen.Select((c, i) => (c, (Between(a.R, b.R, i), Between(a.G, b.G, i), Between(a.B, b.B, i)))));
    }

    public static SpritePalette Reverse(SpritePalette from, IReadOnlyList<int> chosen) => from.With(chosen.Select((c, i) => (c, from.ColorAt(chosen[chosen.Count - 1 - i]))));

    private static byte Clamp(double v) => (byte)Math.Clamp(Math.Round(v), 0, 255);

    /// <summary>選んだ色を to 番から並べ、ほかの色を順に詰める。透明の0番は動かさない。</summary>
    /// <returns>元の番号ごとの、新しい番号。</returns>
    public static byte[] Moving(IReadOnlyCollection<int> chosen, int to)
    {
        var order = Enumerable.Range(1, 255).Except(chosen).ToList();
        order.InsertRange(Math.Clamp(to - 1, 0, order.Count), chosen);
        var map = new byte[256];
        for (var i = 0; i < order.Count; i++) map[order[i]] = (byte)(i + 1);
        return map;
    }

    /// <summary>選んだ色と、to 番からの同じ数の色を入れ替える。重なるか、はみ出す時は null。</summary>
    public static byte[]? Swapping(IReadOnlyList<int> chosen, int to)
    {
        if (to < 1 || to + chosen.Count > 256 || chosen.Any(c => c >= to && c < to + chosen.Count)) return null;
        var map = Same();
        for (var k = 0; k < chosen.Count; k++) (map[chosen[k]], map[to + k]) = ((byte)(to + k), (byte)chosen[k]);
        return map;
    }

    public static byte[] Same() => [.. Enumerable.Range(0, 256).Select(i => (byte)i)];

    /// <summary>色を、map の番号へ移す。</summary>
    public static SpritePalette Moved(this SpritePalette from, byte[] map) => from.With(Enumerable.Range(0, 256).Select(i => ((int)map[i], from.ColorAt(i))));

    /// <summary>どの表でも同じ色の番号を、一番小さい番号に寄せる。</summary>
    public static byte[] Merging(IReadOnlyCollection<SpritePalette> all)
    {
        var map = Same();
        for (var i = 2; i < 256; i++)
            for (var k = 1; k < i; k++) if (all.All(p => p.ColorAt(i) == p.ColorAt(k))) { map[i] = (byte)k; break; }
        return map;
    }

    /// <summary>H は0〜360、ほかは0〜1。</summary>
    public static (double H, double S, double V) ToHsv((byte R, byte G, byte B) c)
    {
        double max = Math.Max(c.R, Math.Max(c.G, c.B)), d = max - Math.Min(c.R, Math.Min(c.G, c.B));
        if (d == 0) return (0, 0, max / 255);
        var h = max == c.R ? (c.G - c.B) / d : max == c.G ? (c.B - c.R) / d + 2 : (c.R - c.G) / d + 4;
        return ((h * 60 + 360) % 360, d / max, max / 255);
    }

    public static (byte R, byte G, byte B) FromHsv(double h, double s, double v)
    {
        h = (h % 360 + 360) % 360 / 60;
        byte At(double n) { var k = (n + h) % 6; return Clamp(255 * (v - v * s * Math.Clamp(Math.Min(k, 4 - k), 0, 1))); }
        return (At(5), At(3), At(1));
    }
}
