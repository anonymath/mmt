using Workbench.Formats;

namespace Workbench.App.Sprites;

/// <summary>絵の並びと中身を変える計算。元の並びは変えずに、新しいものを返す。</summary>
public static class SpriteEdits
{
    /// <summary>絵の中身を変える。同じ絵を指すものは、変えたあとも同じ絵を指す。</summary>
    private static Func<Sprite, Sprite> Redraw(Func<SpriteImage, (SpriteImage Image, Func<int, int, (int X, int Y)> Move)> draw, bool isCopyKept)
    {
        var made = new Dictionary<SpriteImage, (SpriteImage Image, Func<int, int, (int X, int Y)> Move)>();
        return s =>
        {
            if (s.Image.IsBroken) return s;
            if (!made.TryGetValue(s.Image, out var d)) made[s.Image] = d = draw(s.Image);
            var (x, y) = d.Move(s.AxisX, s.AxisY);
            return s with { Image = d.Image, AxisX = SpriteCommands.Short(x), AxisY = SpriteCommands.Short(y), IsCopy = s.IsCopy && isCopyKept, IsShared = s.IsShared || (s.IsCopy && !isCopyKept) };
        };
    }

    /// <summary>アニメの H や V と同じ場所で裏返す。</summary>
    /// <param name="areAllChosen">写しの元も一緒に変えるか。元だけ、写しだけを変える時は、写しをやめて別の絵にする。</param>
    public static Func<Sprite, Sprite> Flip(bool isVertical, bool areAllChosen) => Redraw(image =>
    {
        var (w, h, from) = (image.Width, image.Height, image.Pixels());
        var to = new byte[from.Length];
        for (var y = 0; y < h; y++)
            if (isVertical) from.AsSpan(y * w, w).CopyTo(to.AsSpan((h - 1 - y) * w));
            else for (var x = 0; x < w; x++) to[y * w + w - 1 - x] = from[y * w + x];
        return (SpriteImage.Create(to, w, h), isVertical ? (x, y) => (x, h - 1 - y) : (x, y) => (w - 1 - x, y));
    }, areAllChosen);

    /// <summary>90度回す。軸が指す点は変わらない。</summary>
    public static Func<Sprite, Sprite> Rotate(bool isRight, bool areAllChosen) => Redraw(image =>
    {
        var (w, h, from) = (image.Width, image.Height, image.Pixels());
        var to = new byte[from.Length];
        for (var y = 0; y < h; y++)
            for (var x = 0; x < w; x++) to[isRight ? x * h + h - 1 - y : (w - 1 - x) * h + y] = from[y * w + x];
        return (SpriteImage.Create(to, h, w), isRight ? (x, y) => (h - 1 - y, x) : (x, y) => (y, w - 1 - x));
    }, areAllChosen);

    public const int MaxPoints = 64_000_000;
    public static bool Fits(long width, long height) => width is >= 1 and <= ushort.MaxValue && height is >= 1 and <= ushort.MaxValue && width * height <= MaxPoints;

    /// <summary>透明でない点を囲む所。端の点も入る。何も描かれていない絵は、左上の1点。</summary>
    public static (int Left, int Top, int Right, int Bottom) Seen(SpriteImage image)
    {
        var (w, h, from) = (image.Width, image.Height, image.Pixels());
        int left = w, top = h, right = -1, bottom = -1;
        for (var y = 0; y < h; y++)
            for (var x = 0; x < w; x++)
                if (from[y * w + x] != 0) (left, top, right, bottom) = (Math.Min(left, x), Math.Min(top, y), Math.Max(right, x), Math.Max(bottom, y));
        return right < 0 ? (0, 0, 0, 0) : (left, top, right, bottom);
    }

    /// <summary>周りに透明な所を足す。見える場所は変えない。</summary>
    public static Func<Sprite, Sprite> Pad(int left, int top, int right, int bottom, bool areAllChosen) => Redraw(image =>
        (Framed(image, left, top, image.Width + left + right, image.Height + top + bottom), (x, y) => (x + left, y + top)), areAllChosen);

    private static SpriteImage Framed(SpriteImage image, int left, int top, int width, int height)
    {
        var (w, h, from) = (image.Width, image.Height, image.Pixels());
        var to = new byte[width * height];
        for (var y = 0; y < h; y++) from.AsSpan(y * w, w).CopyTo(to.AsSpan((y + top) * width + left));
        return SpriteImage.Create(to, width, height);
    }

    /// <summary>軸の場所も大きさも同じになるように、余白を足す。大きくなりすぎる時は null。</summary>
    public static List<Sprite>? SameSize(IReadOnlyList<Sprite> sprites)
    {
        var good = sprites.Where(s => !s.Image.IsBroken).ToList();
        if (good.Count == 0) return [];
        // 軸が絵の外にあっても、軸の点は入れる。
        int left = Math.Max(0, good.Max(s => s.AxisX)), top = Math.Max(0, good.Max(s => s.AxisY));
        int width = left + Math.Max(1, good.Max(s => s.Image.Width - s.AxisX)), height = top + Math.Max(1, good.Max(s => s.Image.Height - s.AxisY));
        return Fits(width, height) ? good.ConvertAll(s => s with { Image = Framed(s.Image, left - s.AxisX, top - s.AxisY, width, height), AxisX = left, AxisY = top }) : null;
    }

    /// <summary>絵の大きさを変える。色番号をそのまま写すので、色は増えない。</summary>
    public static Func<Sprite, Sprite> Resize(double across, double down, bool areAllChosen) => Redraw(image =>
    {
        var (w, h, from) = (image.Width, image.Height, image.Pixels());
        var (nw, nh) = SizeOf(image, across, down);
        var to = new byte[nw * nh];
        for (var y = 0; y < nh; y++)
            for (var x = 0; x < nw; x++) to[y * nw + x] = from[(int)((y * 2L + 1) * h / (nh * 2L)) * w + (int)((x * 2L + 1) * w / (nw * 2L))];
        return (SpriteImage.Create(to, nw, nh), (x, y) => ((int)Math.Round(x * (double)nw / w), (int)Math.Round(y * (double)nh / h)));
    }, areAllChosen);

    public static (int Width, int Height) SizeOf(SpriteImage image, double across, double down) =>
        ((int)Math.Clamp(Math.Round(image.Width * across), 1, int.MaxValue), (int)Math.Clamp(Math.Round(image.Height * down), 1, int.MaxValue));

    /// <summary>
    /// 1つ前の絵と同じ色なのに、自分の色を別に持っている絵。顔 (9000) は除く。
    /// 共有にすると試合の色替えを受けるかどうかが変わる絵も、見た目が変わるので除く。
    /// </summary>
    public static List<int> ExtraPalettes(IReadOnlyList<Sprite> items)
    {
        List<int> found = [];
        var replaced = SpriteFile.Replaced(items).ToHashSet();
        SpritePalette? before = null;
        for (var i = 0; i < items.Count; i++)
        {
            var s = items[i];
            if (s.IsCopy || s.Image.IsTrueColor) continue;
            if (!s.IsShared && s.Group != 9000 && before is not null && s.Palette.IsSame(before) && replaced.Contains(s.Palette) == replaced.Contains(before)) found.Add(i);
            else before = s.Palette;
        }
        return found;
    }

    public static List<Sprite> SharePalettes(IReadOnlyList<Sprite> items, IReadOnlyList<int> extra)
    {
        var (chosen, moved) = (extra.ToHashSet(), new Dictionary<SpritePalette, SpritePalette>());
        SpritePalette? before = null;
        for (var i = 0; i < items.Count; i++)
            if (chosen.Contains(i)) moved[items[i].Palette] = before!;
            else if (!items[i].IsCopy && !items[i].Image.IsTrueColor && !moved.ContainsKey(items[i].Palette)) before = items[i].Palette;
        return [.. items.Select((s, i) => moved.TryGetValue(s.Palette, out var to) ? s with { Palette = to, IsShared = s.IsShared || chosen.Contains(i) } : s)];
    }

    /// <summary>使われない余りを除き、点を圧縮し直す。読めない絵は、そのまま残す。</summary>
    public static List<Sprite> Rebuild(IReadOnlyList<Sprite> items)
    {
        var made = items.Select(s => s.Image).Distinct().Where(i => !i.IsBroken).AsParallel().Select(i => (i, SpriteImage.Create(i.Pixels(), i.Width, i.Height))).ToDictionary();
        return [.. items.Select(s => made.TryGetValue(s.Image, out var image) ? s.Rebuilt(image) : s)];
    }

    /// <summary>周りの透明な所を切り取り、見える場所は変えない。</summary>
    public static Func<Sprite, Sprite> Crop(bool areAllChosen) => Redraw(image =>
    {
        var (w, h, from) = (image.Width, image.Height, image.Pixels());
        var (left, top, right, bottom) = Seen(image);
        if ((left, top, right, bottom) == (0, 0, w - 1, h - 1)) return (image, (x, y) => (x, y));
        var (nw, nh) = (right - left + 1, bottom - top + 1);
        var to = new byte[nw * nh];
        for (var y = 0; y < nh; y++) from.AsSpan((y + top) * w + left, nw).CopyTo(to.AsSpan(y * nw));
        return (SpriteImage.Create(to, nw, nh), (x, y) => (x - left, y - top));
    }, areAllChosen);

    /// <summary>選んだ絵の、写しと元がそろって選ばれているか。</summary>
    public static bool HasWholeCopies(IReadOnlyList<Sprite> items, int[] chosen)
    {
        var inside = chosen.ToHashSet();
        var images = chosen.Select(i => items[i].Image).ToHashSet();
        return !items.Where((s, i) => !inside.Contains(i) && images.Contains(s.Image)).Any();
    }

    /// <summary>色を palette に合わせ、一番近い色に置き換える。</summary>
    public static Func<Sprite, Sprite> Recolor(SpritePalette palette)
    {
        var made = new Dictionary<(SpriteImage, SpritePalette), SpriteImage>();
        return s =>
        {
            if (s.Image.IsBroken || s.Palette.IsSame(palette)) return s with { Palette = palette, IsShared = true, IsCopy = s.IsCopy };
            if (!made.TryGetValue((s.Image, s.Palette), out var image)) made[(s.Image, s.Palette)] = image = SpriteImage.Create(Match(s.Image.Pixels(), s.Palette, palette), s.Image.Width, s.Image.Height);
            return s with { Image = image, Palette = palette, IsShared = true, IsCopy = false };
        };
    }

    /// <summary>点の番号を map で置き換える。見た目が変わらない絵は、そのままにする。</summary>
    public static Dictionary<SpriteImage, SpriteImage> Renumber(IEnumerable<SpriteImage> images, byte[] map) => images.Distinct().Where(i => !i.IsBroken).AsParallel().Select(image =>
    {
        var pixels = image.Pixels();
        var isChanged = false;
        for (var i = 0; i < pixels.Length; i++) if (map[pixels[i]] is var next && next != pixels[i]) (pixels[i], isChanged) = (next, true);
        return (image, isChanged ? SpriteImage.Create(pixels, image.Width, image.Height) : image);
    }).ToDictionary();

    /// <summary>どれかの絵が使っている番号。</summary>
    public static bool[] UsedColors(IEnumerable<SpriteImage> images)
    {
        var used = new bool[256];
        images.Distinct().AsParallel().ForAll(image => { foreach (var p in image.Pixels()) used[p] = true; });
        return used;
    }

    /// <summary>
    /// AngleDraw で見える形を、軸を合わせた1枚の絵にする。点の番号をそのまま使うので、色は変わらない。大きすぎれば null。
    /// 倍率を掛けてから回す順も、点の拾い方も、WinMUGENと同じ (SceneCanvas)。直角だけは、MUGENで欠けることがある端の点も残す。
    /// </summary>
    public static (SpriteImage Image, int AxisX, int AxisY)? Turn(Sprite s, AngleLook look, bool flipX = false, bool flipY = false)
    {
        var (from, w, h) = (s.Image.Pixels(), s.Image.Width, s.Image.Height);
        var (xs, ys) = (look.ScaleX / (flipX ? -100.0 : 100), look.ScaleY / (flipY ? -100.0 : 100));
        var isStraight = look.Angle % 180 == 0;
        if (look.Angle % 360 is 180 or -180) (xs, ys) = (-xs, -ys);
        var (sin, cos) = isStraight ? (0, 1) : Math.SinCos(look.Angle * Math.PI / 180);
        double left = double.MaxValue, right = double.MinValue, top = left, bottom = right;
        foreach (var (x, y) in new[] { (-s.AxisX, -s.AxisY), (w - s.AxisX, -s.AxisY), (-s.AxisX, h - s.AxisY), (w - s.AxisX, h - s.AxisY) })
        {
            var (px, py) = (x * xs * cos + y * ys * sin, y * ys * cos - x * xs * sin);
            (left, right, top, bottom) = (Math.Min(left, px), Math.Max(right, px), Math.Min(top, py), Math.Max(bottom, py));
        }
        int x0 = (int)Math.Floor(left) - 1, y0 = (int)Math.Floor(top) - 1, across = (int)Math.Ceiling(right) + 2 - x0, down = (int)Math.Ceiling(bottom) + 2 - y0;
        if (across > ushort.MaxValue || down > ushort.MaxValue || (long)across * down > 64_000_000) return null;
        var (columns, rows) = isStraight ? (Stretch(s.AxisX, w, xs, x0, across), Stretch(s.AxisY, h, ys, y0, down)) : ([], []);
        var to = new byte[across * down];
        int first = across, up = down, last = -1, low = -1;
        for (var y = 0; y < down; y++)
            for (var x = 0; x < across; x++)
            {
                int dx = x0 + x, dy = y0 + y;
                // 直角に回した時に、計算の端数で隣の点を拾わないようにする。
                var (u, v) = isStraight ? (columns[x], rows[y]) : ((int)Math.Floor(s.AxisX + (dx * cos - dy * sin) / xs + 1e-6), (int)Math.Floor(s.AxisY + (dx * sin + dy * cos) / ys + 1e-6));
                if ((uint)u >= (uint)w || (uint)v >= (uint)h || from[v * w + u] == 0) continue;
                to[y * across + x] = from[v * w + u];
                (first, up, last, low) = (Math.Min(first, x), Math.Min(up, y), Math.Max(last, x), y);
            }
        // 小さくしすぎて、何も残らなかった。
        if (last < 0) return (SpriteImage.Create(new byte[1], 1, 1), 0, 0);
        var (nw, nh) = (last - first + 1, low - up + 1);
        var cut = new byte[nw * nh];
        for (var y = 0; y < nh; y++) to.AsSpan((y + up) * across + first, nw).CopyTo(cut.AsSpan(y * nw));
        return (SpriteImage.Create(cut, nw, nh), -x0 - first, -y0 - up);
    }

    /// <summary>回さずに伸び縮みさせる時に、描く点ごとの元の点。なければ -1。</summary>
    private static int[] Stretch(int axis, int size, double scale, int from, int count)
    {
        var map = new int[count];
        Array.Fill(map, -1);
        var length = size * Math.Abs(scale);
        var start = -(scale < 0 ? size - axis - 1 : axis) * Math.Abs(scale);
        var first = (int)Math.Floor(start);
        if (first < start - .5) first++;
        var (at, step) = (first == start ? 0 : (int)((first - start) * size / length * 65536), (int)((size << 16) / length));
        for (var i = first; i <= (int)Math.Floor(start + length - .5); i++, at += step)
            if (at >= 0 && at >> 16 < size && i >= from && i < from + count) map[i - from] = scale < 0 ? size - 1 - (at >> 16) : at >> 16;
        return map;
    }

    /// <summary>つながっている同じ色を塗る。</summary>
    public static void Flood(byte[] pixels, int width, int x, int y, byte color)
    {
        var (height, old) = (pixels.Length / width, pixels[y * width + x]);
        if (old == color) return;
        var left = new Stack<(int X, int Y)>([(x, y)]);
        while (left.TryPop(out var p))
        {
            if (p.X < 0 || p.Y < 0 || p.X >= width || p.Y >= height || pixels[p.Y * width + p.X] != old) continue;
            pixels[p.Y * width + p.X] = color;
            left.Push((p.X + 1, p.Y)); left.Push((p.X - 1, p.Y)); left.Push((p.X, p.Y + 1)); left.Push((p.X, p.Y - 1));
        }
    }

    public static byte[] Match(byte[] pixels, SpritePalette from, SpritePalette to)
    {
        var map = new int[256];
        Array.Fill(map, -1);
        map[0] = 0;
        var result = new byte[pixels.Length];
        for (var i = 0; i < pixels.Length; i++)
        {
            int p = pixels[i];
            if (map[p] < 0) map[p] = to.Nearest(from.Rgb[p * 3], from.Rgb[p * 3 + 1], from.Rgb[p * 3 + 2]);
            result[i] = (byte)map[p];
        }
        return result;
    }

    /// <summary>グループの中で空いている一番小さい番号。</summary>
    public static int FreeNumber(ISet<(int, int)> used, int group, int from = 0)
    {
        while (used.Contains((group, from))) from++;
        used.Add((group, from));
        return from;
    }

    public static HashSet<(int, int)> Used(IEnumerable<Sprite> items) => [.. items.Select(s => (s.Group, s.Number))];

    /// <summary>同じ点と同じ色なのに、別々に入っている絵。先に出てくるものと組にする。</summary>
    public static List<(int First, int Second)> SamePictures(IReadOnlyList<Sprite> items)
    {
        List<(int, int)> found = [];
        var known = new Dictionary<(int, int, long), List<int>>();
        for (var i = 0; i < items.Count; i++)
        {
            if (items[i].IsCopy || items[i].Image.IsBroken) continue;
            var pixels = items[i].Image.Pixels();
            var hash = new HashCode();
            hash.AddBytes(pixels);
            var key = (items[i].Image.Width, items[i].Image.Height, (long)hash.ToHashCode());
            if (!known.TryGetValue(key, out var list)) known[key] = list = [];
            var same = list.FindIndex(k => items[k].Palette.IsSame(items[i].Palette) && (ReferenceEquals(items[k].Image, items[i].Image) || items[k].Image.Pixels().AsSpan().SequenceEqual(pixels)));
            if (same >= 0) found.Add((list[same], i));
            else list.Add(i);
        }
        return found;
    }

    /// <summary>2枚目からを、1枚目の写しにする。</summary>
    public static List<Sprite> Merge(IReadOnlyList<Sprite> items, IEnumerable<(int First, int Second)> pairs)
    {
        var result = items.ToList();
        foreach (var (first, second) in pairs)
        {
            var old = result[second].Image;
            for (var i = second; i < result.Count; i++)
                if (ReferenceEquals(result[i].Image, old) && (i == second || result[i].IsCopy)) result[i] = result[i] with { Image = result[first].Image, Palette = result[first].Palette, IsCopy = true };
        }
        return result;
    }
}
