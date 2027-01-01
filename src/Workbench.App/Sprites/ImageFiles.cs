using System.IO;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Workbench.Formats;

namespace Workbench.App.Sprites;

/// <summary>画像ファイルから読んだ1枚。色が256を超える時は Palette が null で、Colors に青緑赤透明の順で入る。</summary>
public sealed record LoadedPicture(int Width, int Height, byte[] Indexes, SpritePalette? Palette, byte[]? Colors);

/// <summary>画像ファイルと絵の間の変換。</summary>
public static partial class ImageFiles
{
    public const string Filter = "*.png;*.bmp;*.gif;*.pcx;*.jpg;*.jpeg;*.tif;*.tiff";

    public static bool IsPicture(string path) => Path.GetExtension(path).ToLowerInvariant() is { Length: > 1 } e && Filter.Split(';').Contains("*" + e);

    /// <summary>200-3.png のような名前なら、グループと番号。</summary>
    public static (int Group, int Number)? NumberOf(string path)
        => NameForm().Match(Path.GetFileNameWithoutExtension(path)) is { Success: true } m && short.TryParse(m.Groups[1].Value, out var g) && short.TryParse(m.Groups[2].Value, out var n) ? (g, n) : null;

    [GeneratedRegex(@"^(\d{1,5})[-_](\d{1,5})$")] private static partial Regex NameForm();

    /// <summary>動くGIFは、コマの数だけ返す。</summary>
    public static List<LoadedPicture> Load(string path)
    {
        var bytes = File.ReadAllBytes(path);
        if (Path.GetExtension(path).Equals(".pcx", StringComparison.OrdinalIgnoreCase))
        {
            var (image, palette) = SpriteImage.FromPcx(bytes);
            if (image.IsBroken) throw new InvalidDataException(path);
            return [new(image.Width, image.Height, image.Pixels(), palette ?? SpritePalette.Black, null)];
        }
        using var stream = new MemoryStream(bytes);
        var decoder = BitmapDecoder.Create(stream, BitmapCreateOptions.PreservePixelFormat | BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.None);
        return decoder.Frames.Count > 1 && decoder is GifBitmapDecoder ? Moving(decoder) : [One(decoder.Frames[0])];
    }

    /// <summary>小さなファイルでも大きさは好きに書けるので、メモリを取る前に断る。</summary>
    private static void Check(long points)
    {
        if (points > 256_000_000) throw new InvalidDataException();
    }

    private static LoadedPicture One(BitmapSource source)
    {
        var (w, h) = (source.PixelWidth, source.PixelHeight);
        Check((long)w * h);
        if (source.Format.BitsPerPixel <= 8 && source.Palette is { } colors && source.Format != PixelFormats.Gray8)
        {
            // 1、2、4ビットの絵も8ビットにする。番号は変えない。
            var indexes = new byte[w * h];
            var bits = source.Format.BitsPerPixel;
            var stride = (w * bits + 7) / 8;
            var raw = new byte[stride * h];
            source.CopyPixels(raw, stride, 0);
            for (var y = 0; y < h; y++)
                for (var x = 0; x < w; x++)
                    indexes[y * w + x] = bits == 8 ? raw[y * stride + x] : (byte)(raw[y * stride + x * bits / 8] >> (8 - bits - x * bits % 8) & ((1 << bits) - 1));
            var rgb = new byte[SpritePalette.Size];
            var clear = -1;
            for (var i = 0; i < Math.Min(256, colors.Colors.Count); i++)
            {
                var c = colors.Colors[i];
                (rgb[i * 3], rgb[i * 3 + 1], rgb[i * 3 + 2]) = (c.R, c.G, c.B);
                if (c.A == 0 && clear < 0) clear = i;
            }
            if (clear > 0) SwapWithZero(indexes, rgb, clear);
            return new(w, h, indexes, new(rgb), null);
        }
        var pixels = new byte[w * h * 4];
        new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0).CopyPixels(pixels, w * 4, 0);
        return Count(w, h, pixels);
    }

    /// <summary>MUGENでは0番が透明になる。</summary>
    private static void SwapWithZero(byte[] indexes, byte[] rgb, int clear)
    {
        for (var i = 0; i < indexes.Length; i++) if (indexes[i] == 0) indexes[i] = (byte)clear; else if (indexes[i] == clear) indexes[i] = 0;
        for (var k = 0; k < 3; k++) (rgb[k], rgb[clear * 3 + k]) = (rgb[clear * 3 + k], rgb[k]);
    }

    /// <summary>255色までなら、そのままの色でパレットを作る。</summary>
    private static LoadedPicture Count(int w, int h, byte[] bgra)
    {
        var known = new Dictionary<int, byte>();
        var indexes = new byte[w * h];
        var rgb = new byte[SpritePalette.Size];
        rgb[0] = rgb[2] = 255; // 透明の色は、見分けやすい色にする
        for (var i = 0; i < indexes.Length; i++)
        {
            if (bgra[i * 4 + 3] < 128) continue;
            var color = bgra[i * 4 + 2] << 16 | bgra[i * 4 + 1] << 8 | bgra[i * 4];
            if (!known.TryGetValue(color, out var at))
            {
                if (known.Count == 255) return new(w, h, [], null, bgra);
                known[color] = at = (byte)(known.Count + 1);
                (rgb[at * 3], rgb[at * 3 + 1], rgb[at * 3 + 2]) = ((byte)(color >> 16), (byte)(color >> 8), (byte)color);
            }
            indexes[i] = at;
        }
        // 元の絵にパレットはなかったので、取り込む先の色に合わせてよい印として Colors も渡す。
        return new(w, h, indexes, new(rgb), bgra);
    }

    /// <summary>前のコマとの差だけが入っているので、重ねて1枚ずつにする。</summary>
    private static List<LoadedPicture> Moving(BitmapDecoder decoder)
    {
        static int Number(BitmapFrame f, string query, int otherwise)
        {
            try { return f.Metadata is BitmapMetadata m && m.GetQuery(query) is { } v ? Convert.ToInt32(v) : otherwise; }
            catch (Exception e) when (e is NotSupportedException or ArgumentException or InvalidOperationException or IOException) { return otherwise; }
        }
        int w = decoder.Frames[0].PixelWidth, h = decoder.Frames[0].PixelHeight;
        try
        {
            if (decoder.Metadata is { } all) (w, h) = (Convert.ToInt32(all.GetQuery("/logscrdesc/Width")), Convert.ToInt32(all.GetQuery("/logscrdesc/Height")));
        }
        catch (Exception e) when (e is NotSupportedException or ArgumentException or InvalidOperationException or IOException) { }
        Check((long)w * h * decoder.Frames.Count);
        List<LoadedPicture> result = [];
        var canvas = new byte[w * h * 4];
        foreach (var frame in decoder.Frames)
        {
            var (left, top, disposal) = (Number(frame, "/imgdesc/Left", 0), Number(frame, "/imgdesc/Top", 0), Number(frame, "/grctlext/Disposal", 0));
            var before = disposal == 3 ? canvas.ToArray() : null;
            var (fw, fh) = (frame.PixelWidth, frame.PixelHeight);
            var part = new byte[fw * fh * 4];
            new FormatConvertedBitmap(frame, PixelFormats.Bgra32, null, 0).CopyPixels(part, fw * 4, 0);
            for (var y = 0; y < fh && y + top < h; y++)
                for (var x = 0; x < fw && x + left < w; x++)
                    if (part[(y * fw + x) * 4 + 3] >= 128) part.AsSpan((y * fw + x) * 4, 4).CopyTo(canvas.AsSpan(((y + top) * w + x + left) * 4));
            result.Add(Count(w, h, canvas.ToArray()));
            if (before is not null) canvas = before;
            else if (disposal == 2)
                for (var y = top; left < w && y < Math.Min(h, top + fh); y++) canvas.AsSpan((y * w + left) * 4, Math.Min(fw, w - left) * 4).Clear();
        }
        // すべてのコマで同じパレットを使えるなら、そうする。
        var shared = Reduce(result, exact: true);
        return shared is null ? result : result.ConvertAll(p => p with { Indexes = Fit(p.Colors!, shared), Palette = shared });
    }

    /// <summary>たくさんの色を、代表の255色にまとめる。</summary>
    /// <param name="exact">まとめずに全部の色が入る時だけ作る。</param>
    public static SpritePalette? Reduce(IEnumerable<LoadedPicture> pictures, bool exact = false)
    {
        var counts = new Dictionary<int, int>();
        foreach (var bgra in pictures.Select(p => p.Colors).OfType<byte[]>())
            for (var i = 0; i < bgra.Length; i += 4)
                if (bgra[i + 3] >= 128) { var c = bgra[i + 2] << 16 | bgra[i + 1] << 8 | bgra[i]; counts[c] = counts.GetValueOrDefault(c) + 1; }
        List<List<(int Color, int Count)>> groups = [[.. counts.Select(c => (c.Key, c.Value))]];
        if (counts.Count > 255)
        {
            if (exact) return null;
            // 色の幅が一番広い組を、真ん中で2つに分けていく。
            while (groups.Count < 255)
            {
                var (wide, channel, best) = (-1, 0, 0L);
                for (var g = 0; g < groups.Count; g++)
                    for (var c = 0; c < 3 && groups[g].Count > 1; c++)
                    {
                        var shift = 16 - c * 8;
                        var (min, max) = (255, 0);
                        foreach (var (color, _) in groups[g]) { var v = color >> shift & 255; (min, max) = (Math.Min(min, v), Math.Max(max, v)); }
                        var score = (long)(max - min) * (max - min) * (long)Math.Sqrt(groups[g].Sum(x => (long)x.Count));
                        if (score > best) (wide, channel, best) = (g, shift, score);
                    }
                if (wide < 0) break;
                var sorted = groups[wide].OrderBy(x => x.Color >> channel & 255).ToList();
                var (half, sum, cut) = (sorted.Sum(x => (long)x.Count) / 2, 0L, 0);
                while (cut < sorted.Count - 1 && sum < half) sum += sorted[cut++].Count;
                cut = Math.Clamp(cut, 1, sorted.Count - 1);
                groups[wide] = sorted[..cut];
                groups.Add(sorted[cut..]);
            }
        }
        else groups = [.. groups[0].Select(x => new List<(int, int)> { x })];
        var rgb = new byte[SpritePalette.Size];
        rgb[0] = rgb[2] = 255;
        for (var g = 0; g < groups.Count; g++)
        {
            var total = groups[g].Sum(x => (double)x.Count);
            if (total == 0) continue;
            for (var c = 0; c < 3; c++) rgb[(g + 1) * 3 + c] = (byte)Math.Round(groups[g].Sum(x => (x.Color >> (16 - c * 8) & 255) * (double)x.Count) / total);
        }
        return new(rgb);
    }

    /// <summary>一番近い色の番号に置き換える。</summary>
    public static byte[] Fit(byte[] bgra, SpritePalette palette)
    {
        var known = new Dictionary<int, byte>();
        var result = new byte[bgra.Length / 4];
        for (var i = 0; i < result.Length; i++)
        {
            if (bgra[i * 4 + 3] < 128) continue;
            var c = bgra[i * 4 + 2] << 16 | bgra[i * 4 + 1] << 8 | bgra[i * 4];
            if (!known.TryGetValue(c, out var at)) known[c] = at = (byte)palette.Nearest(c >> 16, c >> 8 & 255, c & 255);
            result[i] = at;
        }
        return result;
    }

    /// <summary>Fit で置き換えても、見える点の色がどれも変わっていないか。</summary>
    public static bool IsSame(byte[] bgra, byte[] indexes, SpritePalette palette)
    {
        for (var i = 0; i < indexes.Length; i++)
        {
            if (bgra[i * 4 + 3] < 128) continue;
            var rgb = palette.Rgb.AsSpan(indexes[i] * 3, 3);
            if (indexes[i] == 0 || (rgb[0], rgb[1], rgb[2]) != (bgra[i * 4 + 2], bgra[i * 4 + 1], bgra[i * 4])) return false;
        }
        return true;
    }

    // ---- 書き出し ----

    public static void Save(string path, Sprite sprite, SpritePalette colors)
    {
        byte[] bytes;
        // shortcut: フルカラーの絵は、選んだ形式に関わらずPNGのまま書く。ほかの形式が要ると言われたら直す。
        if (sprite.Image.Png is { } png) (path, bytes) = (Path.ChangeExtension(path, ".png"), png.ToArray());
        else if (Path.GetExtension(path).ToLowerInvariant() is ".pcx") bytes = SpriteImage.Create(sprite.Image.Pixels(), sprite.Image.Width, sprite.Image.Height).ToPcx(colors);
        else if (Path.GetExtension(path).ToLowerInvariant() is ".gif")
        {
            using var memory = new MemoryStream();
            var gif = new GifWriter(memory, sprite.Image.Width, sprite.Image.Height, colors, false);
            gif.Add(sprite.Image.Pixels(), 0);
            gif.End();
            bytes = memory.ToArray();
        }
        else
        {
            var isPng = Path.GetExtension(path).ToLowerInvariant() is ".png";
            BitmapEncoder encoder = isPng ? new PngBitmapEncoder() : new BmpBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(Pictures.Make(sprite.Image.Pixels(), sprite.Image.Width, sprite.Image.Height, colors, isClear: isPng)));
            using var memory = new MemoryStream();
            encoder.Save(memory);
            bytes = memory.ToArray();
        }
        SafeFile.Write(path, f => f.Write(bytes), null);
    }
}
