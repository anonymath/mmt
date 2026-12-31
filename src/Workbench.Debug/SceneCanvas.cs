using System.Runtime.InteropServices;

namespace Workbench.Debug;

internal enum Blend { None = 0, Add = 1, Subtract = 2, AddAlpha = 3 }

/// <summary>絵の濃淡。中身は1ピクセル1バイトで、0 は透明。</summary>
internal sealed record ScenePixels(int Width, int Height, byte[] Data);

/// <summary>MUGENと同じ16ビット色 (RGB565) で絵を重ねる。端数の扱いも、WinMUGENの命令を読んで合わせてある。</summary>
internal sealed class SceneCanvas(int width, int height)
{
    private const double Eighth = Math.PI / 1440;

    private readonly int _stride = (width * 2 + 3) / 4 * 2;
    private readonly ushort[] _pixels = new ushort[(width * 2 + 3) / 4 * 2 * height];
    private readonly ushort[] _colors = new ushort[256];
    private (int Left, int Top, int Right, int Bottom) _clip = (0, 0, width - 1, height - 1);

    public int Width => width;
    public int Height => height;

    public ScreenImage ToImage() => new(width, height, MemoryMarshal.AsBytes(_pixels.AsSpan()).ToArray());

    /// <summary>描いてよい範囲。右下の端も含む。</summary>
    public void Clip(int left, int top, int right, int bottom) => _clip = (Math.Max(0, left), Math.Max(0, top), Math.Min(width - 1, right), Math.Min(height - 1, bottom));

    public void ClipAll() => Clip(0, 0, width - 1, height - 1);

    public void Fill(ushort color) => Fill(_clip.Left, _clip.Top, _clip.Right, _clip.Bottom, color);

    public void Fill(int left, int top, int right, int bottom, ushort color)
    {
        (left, right) = (Math.Max(left, _clip.Left), Math.Min(right, _clip.Right));
        for (var y = Math.Max(top, _clip.Top); y <= Math.Min(bottom, _clip.Bottom) && left <= right; y++) _pixels.AsSpan(y * _stride + left, right - left + 1).Fill(color);
    }

    /// <summary>軸を (x, y) に合わせて描く。倍率が負なら裏返す。角度は度。</summary>
    /// <param name="squash">回したあとに、さらに縦へ掛ける倍率 (影)。</param>
    /// <param name="opaque">0番の色も描く (背景の mask = 0)。</param>
    public void Sprite(ScenePixels image, int axisX, int axisY, ReadOnlySpan<ushort> palette, float x, float y, float xs, float ys, float angle = 0,
        Blend blend = Blend.None, int source = 256, int target = 256, float squash = 1, bool opaque = false)
    {
        if (blend == Blend.AddAlpha) palette = Dim(palette, source);
        var turn = (int)(angle * 8) % 2880;
        if (turn < 0) turn += 2880;
        if (turn == 1440) (turn, xs, ys) = (0, -xs, -ys);
        if (turn == 0) Straight(image, axisX, axisY, palette, x, y, xs, ys * squash, blend, target, opaque);
        else Turned(image, axisX, axisY, palette, x, y, xs, ys, turn * Eighth, blend, target, squash);
    }

    private ReadOnlySpan<ushort> Dim(ReadOnlySpan<ushort> palette, int source)
    {
        if (source == 256) return palette;
        for (var i = 0; i < 256; i++) _colors[i] = Scale(palette[i], source);
        return _colors;
    }

    /// <summary>色ごとに amount/256 を掛ける。</summary>
    public static ushort Scale(int c, int amount) => (ushort)(((c & 0xF800) * amount >> 8 & 0xF800) | ((c & 0x7E0) * amount >> 8 & 0x7E0) | ((c & 0x1F) * amount >> 8 & 0x1F));

    private void Straight(ScenePixels image, int axisX, int axisY, ReadOnlySpan<ushort> palette, float x, float y, float xs, float ys, Blend blend, int target, bool opaque)
    {
        float w = image.Width * Math.Abs(xs), h = image.Height * Math.Abs(ys);
        if (w <= 0 || h <= 0) return;
        var (ax, ay) = (xs < 0 ? image.Width - axisX - 1 : axisX, ys < 0 ? image.Height - axisY - 1 : axisY);
        (int First, int Last, int From, int Step) h1, v1;
        if (Math.Abs(image.Width - w) < 0.001 && Math.Abs(image.Height - h) < 0.001)
        {
            h1 = Same((int)x - ax, image.Width, _clip.Left, _clip.Right);
            v1 = Same((int)y - ay, image.Height, _clip.Top, _clip.Bottom);
        }
        else
        {
            h1 = Stretch((float)(x - (double)ax * w / image.Width), image.Width, w, _clip.Left, _clip.Right);
            v1 = Stretch((float)(y - (double)ay * h / image.Height), image.Height, h, _clip.Top, _clip.Bottom);
        }
        for (var (row, from) = (v1.First, v1.From); row <= v1.Last; row++, from += v1.Step)
        {
            var line = from >> 16;
            if (line >= image.Height) break;
            var pixels = image.Data.AsSpan((ys < 0 ? image.Height - 1 - line : line) * image.Width, image.Width);
            var output = _pixels.AsSpan(row * _stride, width);
            for (var (column, at) = (h1.First, h1.From); column <= h1.Last; column++, at += h1.Step)
            {
                var n = at >> 16;
                if (n >= pixels.Length) break;
                var color = pixels[xs < 0 ? pixels.Length - 1 - n : n];
                if (color != 0 || opaque) Mix(ref output[column], palette[color], blend, target);
            }
        }
    }

    private static (int, int, int, int) Same(int start, int size, int low, int high)
    {
        var first = Math.Max(start, low);
        return (first, Math.Min(start + size - 1, high), first - start << 16, 0x10000);
    }

    private static (int, int, int, int) Stretch(float start, int size, float length, int low, int high)
    {
        if (start > high || start + length - 0.5 < low) return (0, -1, 0, 0);
        var first = (int)Math.Floor(start);
        var from = 0;
        if (first < start)
        {
            if (first < start - 0.5) first++;
            from = (int)((first - (double)start) * size / length * 65536);
        }
        if (first < low)
        {
            from += (int)((low - first) * size / (double)length * 65536);
            first = low;
        }
        var last = Math.Min((int)Math.Floor(start + (double)length - 0.5), high);
        var step = (int)((size << 16) / (double)length);
        while (from < 0 && first <= last && step > 0) (from, first) = (from + step, first + 1);
        return (first, last, Math.Max(0, from), step);
    }

    /// <summary>描く先の1点ごとに、元の絵のどこかを逆に求める。</summary>
    private void Turned(ScenePixels image, int axisX, int axisY, ReadOnlySpan<ushort> palette, float x, float y, float xs, float ys, double angle, Blend blend, int target, float squash)
    {
        if (Math.Abs(xs) * image.Width < 1 || Math.Abs(ys) * image.Height < 1 || squash == 0) return;
        var (sin, cos) = Math.SinCos(angle);
        double left = double.MaxValue, right = double.MinValue, top = left, bottom = right;
        foreach (var (cx, cy) in new[] { (-axisX, -axisY), (image.Width - axisX, -axisY), (-axisX, image.Height - axisY), (image.Width - axisX, image.Height - axisY) })
        {
            var (px, py) = (cx * xs * cos + cy * ys * sin, (cy * ys * cos - cx * xs * sin) * squash);
            (left, right, top, bottom) = (Math.Min(left, px), Math.Max(right, px), Math.Min(top, py), Math.Max(bottom, py));
        }
        var (ox, oy) = ((int)Math.Floor(x + 0.5), (int)Math.Floor(y + 0.5));
        int first = Math.Max(_clip.Left, Whole(ox + left) - 1), last = Math.Min(_clip.Right, Whole(ox + right) + 1);
        for (var row = Math.Max(_clip.Top, Whole(oy + top) - 1); row <= Math.Min(_clip.Bottom, Whole(oy + bottom) + 1); row++)
        {
            var output = _pixels.AsSpan(row * _stride, width);
            var dy = (row - oy) / (double)squash;
            for (var column = first; column <= last; column++)
            {
                double dx = column - ox;
                var u = (int)Math.Floor(axisX + (dx * cos - dy * sin) / xs);
                var v = (int)Math.Floor(axisY + (dx * sin + dy * cos) / ys);
                if ((uint)u >= (uint)image.Width || (uint)v >= (uint)image.Height) continue;
                var color = image.Data[v * image.Width + u];
                if (color != 0) Mix(ref output[column], palette[color], blend, target);
            }
        }
    }

    private static int Whole(double value) => (int)Math.Clamp(Math.Floor(value), -100000, 100000);

    private static void Mix(ref ushort under, int over, Blend blend, int target)
    {
        if (blend == Blend.None) { under = (ushort)over; return; }
        int below = under;
        if (blend == Blend.AddAlpha && target != 256) below = Scale(below, target);
        int r, g, b;
        if (blend == Blend.Subtract)
            (r, g, b) = (Math.Max(0, (below & 0xF800) - (over & 0xF800)), Math.Max(0, (below & 0x7E0) - (over & 0x7E0)), Math.Max(0, (below & 0x1F) - (over & 0x1F)));
        else
            (r, g, b) = (Math.Min(0xF800, (below & 0xF800) + (over & 0xF800)), Math.Min(0x7E0, (below & 0x7E0) + (over & 0x7E0)), Math.Min(0x1F, (below & 0x1F) + (over & 0x1F)));
        under = (ushort)(r | g | b);
    }

    /// <summary>縦横2倍にして、全体に写す。</summary>
    public void Double(SceneCanvas half)
    {
        for (var y = 0; y < Math.Min(height, half.Height * 2); y++)
            for (var x = 0; x < Math.Min(width, half.Width * 2); x++) _pixels[y * _stride + x] = half._pixels[y / 2 * half._stride + x / 2];
    }

    /// <summary>1行ぶんを横に並べて写す (横に伸び縮みする床)。</summary>
    /// <param name="tile">横に繰り返す幅。0 なら1回だけ。</param>
    public void Line(ReadOnlySpan<byte> pixels, ReadOnlySpan<ushort> palette, int x, int y, int tile, bool opaque = false)
    {
        if (y < _clip.Top || y > _clip.Bottom || pixels.Length == 0) return;
        if (tile > 0 && (x < -tile || x > 0)) x = x % tile is > 0 and var over ? over - tile : x % tile;
        do
        {
            for (var i = Math.Max(0, _clip.Left - x); i < pixels.Length && x + i <= _clip.Right; i++)
                if (pixels[i] != 0 || opaque) _pixels[y * _stride + x + i] = palette[pixels[i]];
            x += tile;
        }
        while (tile > 0 && x <= _clip.Right);
    }
}
