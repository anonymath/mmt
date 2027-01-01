using System.Buffers.Binary;
using System.IO.Compression;

namespace Workbench.Formats;

/// <summary>SFF第2版の、点の詰め方。</summary>
internal static class PackedPixels
{
    public const byte Raw = 0, Rle8 = 2, Rle5 = 3, Lz5 = 4, Png8 = 10, Png24 = 11, Png32 = 12;

    /// <summary>1点1バイトの番号に戻す。途中で切れていれば、そこまでを戻す。</summary>
    public static void Unpack(byte format, ReadOnlySpan<byte> data, byte[] pixels, int width, int height)
    {
        // Raw のほかは、先頭の4バイトが戻した後の大きさ。
        try
        {
            switch (format)
            {
                case Raw: data[..Math.Min(data.Length, pixels.Length)].CopyTo(pixels); break;
                case Rle8: UnpackRle8(data[4..], pixels); break;
                case Rle5: UnpackRle5(data[4..], pixels); break;
                case Lz5: UnpackLz5(data[4..], pixels); break;
                case Png8: UnpackPng(data[4..], pixels, width, height); break;
            }
        }
        catch (Exception e) when (e is ArgumentOutOfRangeException or IndexOutOfRangeException or InvalidDataException) { }
    }

    private static void UnpackRle8(ReadOnlySpan<byte> from, byte[] to)
    {
        for (int i = 0, j = 0; i < from.Length && j < to.Length;)
        {
            int value = from[i++], run = 1;
            if ((value & 0xC0) == 0x40) (run, value) = (value & 0x3F, from[i++]);
            run = Math.Min(run, to.Length - j);
            to.AsSpan(j, run).Fill((byte)value);
            j += run;
        }
    }

    private static void UnpackRle5(ReadOnlySpan<byte> from, byte[] to)
    {
        for (int i = 0, j = 0; i < from.Length && j < to.Length;)
        {
            int run = from[i++], count = from[i] & 0x7F, color = (from[i++] & 0x80) != 0 ? from[i++] : 0;
            while (true)
            {
                run = Math.Min(run + 1, to.Length - j);
                to.AsSpan(j, run).Fill((byte)color);
                j += run;
                if (count-- == 0) break;
                (color, run) = (from[i] & 0x1F, from[i++] >> 5);
            }
        }
    }

    private static void UnpackLz5(ReadOnlySpan<byte> from, byte[] to)
    {
        // 短い写しの距離は、4回分の上の2ビットを集めて、4回目の距離にする。
        int i = 0, j = 0, kept = 0, shift = 0;
        while (j < to.Length && i < from.Length)
        {
            int kinds = from[i++];
            for (var k = 0; k < 8 && j < to.Length; k++)
            {
                int d = from[i++], run;
                if ((kinds & 1 << k) == 0)
                {
                    (run, d) = (d & 0xE0) == 0 ? (from[i++] + 8, d) : (d >> 5, d & 0x1F);
                    run = Math.Min(run, to.Length - j);
                    to.AsSpan(j, run).Fill((byte)d);
                    j += run;
                    continue;
                }
                if ((d & 0x3F) == 0)
                {
                    d = (d << 2 | from[i++]) + 1;
                    run = from[i++] + 3;
                }
                else
                {
                    kept |= (d & 0xC0) >> shift;
                    shift += 2;
                    run = (d & 0x3F) + 1;
                    if (shift < 8) d = from[i++] + 1;
                    else (d, kept, shift) = (kept + 1, 0, 0);
                }
                // 重なる写しは、写したばかりの点をくり返す。
                for (; run > 0 && j < to.Length; run--, j++) to[j] = to[j - d];
            }
        }
    }

    /// <summary>1から8ビットの番号だけを読む。色はSFFの表のものを使う。</summary>
    private static void UnpackPng(ReadOnlySpan<byte> png, byte[] to, int width, int height)
    {
        using var packed = new MemoryStream();
        var (bits, isLaced) = (0, false);
        for (var at = 8; at + 12 <= png.Length;)
        {
            var length = (int)Math.Min(BinaryPrimitives.ReadUInt32BigEndian(png[at..]), (uint)(png.Length - at - 12));
            var kind = png.Slice(at + 4, 4);
            var data = png.Slice(at + 8, length);
            if (kind.SequenceEqual("IHDR"u8))
            {
                // 大きさが見出しと違うもの、色の番号ではないものは読まない。
                if (BinaryPrimitives.ReadInt32BigEndian(data) != width || BinaryPrimitives.ReadInt32BigEndian(data[4..]) != height || data[9] is not (0 or 3) || data[8] > 8) throw new InvalidDataException();
                (bits, isLaced) = (data[8], data[12] != 0);
            }
            else if (kind.SequenceEqual("IDAT"u8)) packed.Write(data);
            else if (kind.SequenceEqual("IEND"u8)) break;
            at += length + 12;
        }
        if (bits == 0) throw new InvalidDataException();
        packed.Position = 0;
        using var zip = new ZLibStream(packed, CompressionMode.Decompress);
        (int X, int Y, int Dx, int Dy)[] passes = isLaced ? [(0, 0, 8, 8), (4, 0, 8, 8), (0, 4, 4, 8), (2, 0, 4, 4), (0, 2, 2, 4), (1, 0, 2, 2), (0, 1, 1, 2)] : [(0, 0, 1, 1)];
        foreach (var (x0, y0, dx, dy) in passes)
        {
            var across = (width - x0 + dx - 1) / dx;
            if (across <= 0) continue;
            var (row, before) = (new byte[(across * bits + 7) / 8], new byte[(across * bits + 7) / 8]);
            for (var y = y0; y < height; y += dy)
            {
                var filter = zip.ReadByte();
                if (filter < 0 || zip.ReadAtLeast(row, row.Length, false) < row.Length) return;
                for (var i = 0; i < row.Length; i++)
                {
                    int left = i > 0 ? row[i - 1] : 0, up = before[i], corner = i > 0 ? before[i - 1] : 0;
                    row[i] += (byte)(filter switch { 1 => left, 2 => up, 3 => (left + up) / 2, 4 => Paeth(left, up, corner), _ => 0 });
                }
                for (var i = 0; i < across; i++) to[y * width + x0 + i * dx] = (byte)(row[i * bits / 8] >> 8 - bits - i * bits % 8 & (1 << bits) - 1);
                (row, before) = (before, row);
            }
        }
    }

    private static int Paeth(int a, int b, int c)
    {
        var (pa, pb, pc) = (Math.Abs(b - c), Math.Abs(a - c), Math.Abs(a + b - 2 * c));
        return pa <= pb && pa <= pc ? a : pb <= pc ? b : c;
    }

    private static MemoryStream Packing(int length)
    {
        var to = new MemoryStream(length / 2 + 4);
        Span<byte> size = stackalloc byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(size, length);
        to.Write(size);
        return to;
    }

    private static int RunAt(ReadOnlySpan<byte> pixels, int at, int most)
    {
        var run = 1;
        while (run < most && at + run < pixels.Length && pixels[at + run] == pixels[at]) run++;
        return run;
    }

    // shortcut: 変えた絵は、1.0から読める RLE5 と RLE8 だけで詰める。大きさが問題になったら、LZ5を足す。

    /// <summary>0〜31番だけの絵。長い続きを1つと、8点までの短い続きを127個まで、1組にする。</summary>
    public static byte[] PackRle5(ReadOnlySpan<byte> pixels)
    {
        using var to = Packing(pixels.Length);
        for (var i = 0; i < pixels.Length;)
        {
            var (color, run) = (pixels[i], RunAt(pixels, i, 256));
            i += run;
            List<byte> rest = [];
            while (i < pixels.Length && rest.Count < 127 && RunAt(pixels, i, 9) is <= 8 and var n)
            {
                rest.Add((byte)(n - 1 << 5 | pixels[i]));
                i += n;
            }
            to.WriteByte((byte)(run - 1));
            to.WriteByte((byte)((color != 0 ? 0x80 : 0) | rest.Count));
            if (color != 0) to.WriteByte(color);
            to.Write(rest.ToArray());
        }
        return to.ToArray();
    }

    public static byte[] PackRle8(ReadOnlySpan<byte> pixels)
    {
        using var to = Packing(pixels.Length);
        for (var i = 0; i < pixels.Length;)
        {
            var (color, run) = (pixels[i], RunAt(pixels, i, 63));
            if (run > 1 || (color & 0xC0) == 0x40) to.WriteByte((byte)(0x40 | run));
            to.WriteByte(color);
            i += run;
        }
        return to.ToArray();
    }
}
