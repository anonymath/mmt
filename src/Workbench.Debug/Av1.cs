using System.IO.Compression;
using System.Runtime.InteropServices;

namespace Workbench.Debug;

/// <summary>一続きの動画。最初の絵から順に戻す。ほかの一続きがなくても読める。</summary>
/// <param name="Frames">それぞれの絵が、記録の何番目のフレームのものか。</param>
internal sealed record VideoClip(int Width, int Height, int[] Frames, byte[][] Packets)
{
    public byte[] ToBytes()
    {
        var output = new MemoryStream();
        using var w = new BinaryWriter(output);
        w.Write((ushort)Width); w.Write((ushort)Height); w.Write(Frames.Length);
        foreach (var f in Frames) w.Write(f);
        foreach (var p in Packets) { w.Write(p.Length); w.Write(p); }
        return output.ToArray();
    }

    public IEnumerable<ScreenImage> Images()
    {
        using var decoder = new Av1Decoder();
        foreach (var packet in Packets) yield return decoder.Decode(packet, Width, Height);
    }

    /// <exception cref="InvalidDataException">壊れている。</exception>
    public static VideoClip Read(byte[] raw)
    {
        var (width, height, count) = Head(raw);
        var (frames, packets) = (new int[count], new byte[count][]);
        var at = 8;
        for (var i = 0; i < count; i++, at += 4) frames[i] = BitConverter.ToInt32(raw, at);
        for (var i = 0; i < count; i++)
        {
            var size = at + 4 <= raw.Length ? BitConverter.ToInt32(raw, at) : -1;
            if (size < 0 || size > raw.Length - at - 4) throw new InvalidDataException();
            packets[i] = raw[(at + 4)..(at + 4 + size)];
            at += 4 + size;
        }
        return new(width, height, frames, packets);
    }

    internal static (int Width, int Height, int Count) Head(byte[] raw)
    {
        if (raw.Length < 8) throw new InvalidDataException();
        var (w, h, n) = (BitConverter.ToUInt16(raw, 0), BitConverter.ToUInt16(raw, 2), BitConverter.ToInt32(raw, 4));
        return w >= Av1Encoder.Least && h >= Av1Encoder.Least && w <= 8192 && h <= 8192 && n is > 0 and <= Av1Encoder.ClipFrames && raw.Length >= 8 + n * 4L ? (w, h, n) : throw new InvalidDataException();
    }
}

/// <summary>劣化なしの画面の一続き。前の絵との差を並べて、まとめて縮めてある。</summary>
internal static class ScreenClip
{
    public const int MaxFrames = 60;

    public static byte[] ToBytes(int width, int height, List<int> frames, MemoryStream packed)
    {
        var output = new MemoryStream();
        using var w = new BinaryWriter(output);
        w.Write((ushort)width); w.Write((ushort)height); w.Write(frames.Count);
        foreach (var f in frames) w.Write(f);
        packed.WriteTo(output);
        return output.ToArray();
    }

    /// <exception cref="InvalidDataException">壊れている。</exception>
    public static int[] FramesOf(byte[] raw)
    {
        if (raw.Length < 8 || BitConverter.ToInt32(raw, 4) is not (> 0 and <= MaxFrames and var count) || raw.Length < 8 + count * 4) throw new InvalidDataException();
        return [.. Enumerable.Range(0, count).Select(i => BitConverter.ToInt32(raw, 8 + i * 4))];
    }

    public static (int Width, int Height) SizeOf(byte[] raw) => (BitConverter.ToUInt16(raw, 0), BitConverter.ToUInt16(raw, 2));

    /// <exception cref="InvalidDataException">壊れている。</exception>
    public static IEnumerable<ScreenImage> Images(byte[] raw)
    {
        var count = FramesOf(raw).Length;
        var (width, height) = SizeOf(raw);
        using var data = new BrotliStream(new MemoryStream(raw, 8 + count * 4, raw.Length - 8 - count * 4), CompressionMode.Decompress);
        byte[]? last = null;
        for (var i = 0; i < count; i++)
        {
            var pixels = new byte[(width * 2 + 3) / 4 * 4 * height];
            try { data.ReadExactly(pixels); }
            catch (Exception e) when (e is EndOfStreamException or InvalidOperationException) { throw new InvalidDataException("screens", e); }
            yield return new(width, height, last = last is null ? pixels : Delta.Xor(pixels, last));
        }
    }
}

/// <summary>画面をAV1の動画にする。部品は libaom (native フォルダー)。ドット絵がにじむので、色は間引かない (4:4:4)。</summary>
internal static class Av1Encoder
{
    /// <summary>この枚数ごとに、単独で読める一続きにする。戻す時に待たせる長さも、これで決まる。</summary>
    public const int ClipFrames = 120;
    public const int Least = 64;

    /// <summary>この大きさを動画にできるか。</summary>
    public static bool Fits(int width, int height) => width is >= Least and <= 8192 && height is >= Least and <= 8192;

    /// <summary>1つの一続きにする。途中で止めた時は null。</summary>
    /// <exception cref="InvalidOperationException">エンコーダーが受け付けなかった。</exception>
    /// <exception cref="DllNotFoundException">部品がない。</exception>
    public static byte[][]? Encode(int width, int height, int count, IEnumerable<ScreenImage> images, CancellationToken stop)
    {
        // 設定の構造体は、libaom 3.15 での int の並び。大きさは約1KBなので、多めに取る。
        var config = new int[1024];
        var codec = aom_codec_av1_cx();
        Check(aom_codec_enc_config_default(codec, config, 0));
        (config[1], config[2], config[3], config[4]) = (1, 1, width, height);  // スレッド数、色を間引かない種類、大きさ
        (config[10], config[11], config[14], config[24], config[48]) = (1, 60, 19, 3, 9999); // 1/60秒、先を見る枚数 (多いとメモリーを使う)、画質を決めて縮める、途中に単独の絵を入れない
        var (context, buffer) = (Marshal.AllocHGlobal(256), Marshal.AllocHGlobal(width * height * 3));
        nint image = 0;
        var isOpen = false;
        try
        {
            Marshal.Copy(new byte[256], 0, context, 256);
            // 25 = libaom 3.15 の番号。部品を替えたら、合わせて変える。
            Check(aom_codec_enc_init_ver(context, codec, config, 0, 25));
            isOpen = true;
            foreach (var (name, value) in new[] { ("cpu-used", "6"), ("cq-level", "46") }) Check(aom_codec_set_option(context, name, value));
            image = aom_img_wrap(0, 0x106, (uint)width, (uint)height, 1, buffer);
            if (image == 0) throw new InvalidOperationException("libaom");
            var packets = new List<byte[]>(count);
            var sent = 0;
            var yuv = new byte[width * height * 3];
            foreach (var picture in images)
            {
                if (stop.IsCancellationRequested) return null;
                ToYuv(picture, yuv);
                Marshal.Copy(yuv, 0, buffer, yuv.Length);
                Check(aom_codec_encode(context, image, sent++, 1, 0));
                Take(context, packets);
            }
            for (var before = -1; before != packets.Count;)
            {
                if (stop.IsCancellationRequested) return null;
                before = packets.Count;
                Check(aom_codec_encode(context, 0, 0, 0, 0));
                Take(context, packets);
            }
            return packets.Count == count ? [.. packets] : throw new InvalidOperationException("libaom");
        }
        finally
        {
            if (image != 0) aom_img_free(image);
            if (isOpen) aom_codec_destroy(context);
            Marshal.FreeHGlobal(context);
            Marshal.FreeHGlobal(buffer);
        }
    }

    private static void Take(nint context, List<byte[]> packets)
    {
        nint at = 0;
        while (aom_codec_get_cx_data(context, ref at) is not 0 and var found)
        {
            if (Marshal.ReadInt32(found) != 0) continue;
            var data = new byte[(int)Marshal.ReadIntPtr(found, 16)];
            Marshal.Copy(Marshal.ReadIntPtr(found, 8), data, 0, data.Length);
            packets.Add(data);
        }
    }

    private static void Check(int result) { if (result != 0) throw new InvalidOperationException($"libaom: {result}"); }

    /// <summary>色を、明るさと2つの色差に分ける。BT.601、0〜255。</summary>
    internal static void ToYuv(ScreenImage image, byte[] yuv)
    {
        var (w, h, stride) = (image.Width, image.Height, (image.Width * 2 + 3) / 4 * 4);
        for (var y = 0; y < h; y++)
        {
            var row = MemoryMarshal.Cast<byte, ushort>(image.Pixels.AsSpan(y * stride, w * 2));
            for (var x = 0; x < w; x++)
            {
                var c = row[x];
                var (r, g, b) = (c >> 11, c >> 5 & 63, c & 31);
                (r, g, b) = (r << 3 | r >> 2, g << 2 | g >> 4, b << 3 | b >> 2);
                var l = 19595 * r + 38470 * g + 7471 * b + 32768 >> 16;
                var at = y * w + x;
                yuv[at] = (byte)l;
                yuv[w * h + at] = (byte)Math.Clamp(128 + ((b - l) * 36962 + 32768 >> 16), 0, 255);
                yuv[w * h * 2 + at] = (byte)Math.Clamp(128 + ((r - l) * 46727 + 32768 >> 16), 0, 255);
            }
        }
    }

    private const string Library = "libaom";
    [DllImport(Library)] private static extern nint aom_codec_av1_cx();
    [DllImport(Library)] private static extern int aom_codec_enc_config_default(nint codec, int[] config, uint usage);
    [DllImport(Library)] private static extern int aom_codec_enc_init_ver(nint context, nint codec, int[] config, int flags, int version);
    [DllImport(Library, CharSet = CharSet.Ansi)] private static extern int aom_codec_set_option(nint context, string name, string value);
    [DllImport(Library)] private static extern int aom_codec_encode(nint context, nint image, long time, uint duration, int flags);
    [DllImport(Library)] private static extern nint aom_codec_get_cx_data(nint context, ref nint at);
    [DllImport(Library)] private static extern nint aom_img_wrap(nint image, int format, uint width, uint height, uint align, nint data);
    [DllImport(Library)] private static extern void aom_img_free(nint image);
    [DllImport(Library)] private static extern int aom_codec_destroy(nint context);
}

/// <summary>AV1の一続きを、前から順に絵へ戻す。部品は libaom (native フォルダー)。</summary>
internal sealed class Av1Decoder : IDisposable
{
    private readonly nint _context = Marshal.AllocHGlobal(256);
    private bool _isOpen;

    public Av1Decoder()
    {
        Marshal.Copy(new byte[256], 0, _context, 256);
        var config = new Config { Threads = 2, AllowLow = 1 };
        // 22 = libaom 3.15 の番号 (6 + 7 + 9)。部品を替えたら、合わせて変える。
        if (aom_codec_dec_init_ver(_context, aom_codec_av1_dx(), ref config, 0, 22) != 0) { Marshal.FreeHGlobal(_context); throw new InvalidOperationException("libaom"); }
        _isOpen = true;
    }

    /// <exception cref="InvalidDataException">読めない。</exception>
    public ScreenImage Decode(byte[] packet, int width, int height)
    {
        nint at = 0;
        if (aom_codec_decode(_context, packet, packet.Length, 0) != 0 || aom_codec_get_frame(_context, ref at) is not (not 0 and var found)) throw new InvalidDataException();
        var image = Marshal.PtrToStructure<Image>(found);
        if (image.BitDepth != 8 || image.ShiftX > 1 || image.ShiftY != image.ShiftX || image.Mono != 0 || image.Width < width || image.Height < height) throw new InvalidDataException();
        // β8までの動画は、色が縦横半分になっている。
        return ToImage(width, height, (int)image.ShiftX, image.Y, image.YStride, image.U, image.UStride, image.V, image.VStride);
    }

    /// <summary>明るさと2つの色差から、画面に戻す。</summary>
    internal static ScreenImage ToImage(int width, int height, int shift, nint yAt, int yStride, nint uAt, int uStride, nint vAt, int vStride)
    {
        var (halfW, stride) = (width + shift >> shift, (width * 2 + 3) / 4 * 4);
        var pixels = new byte[stride * height];
        Parallel.For(0, height, () => (L: new byte[width], U: new byte[halfW], V: new byte[halfW]), (y, _, row) =>
        {
            var (l, u, v) = row;
            Marshal.Copy(yAt + y * yStride, l, 0, width);
            Marshal.Copy(uAt + (y >> shift) * uStride, u, 0, halfW);
            Marshal.Copy(vAt + (y >> shift) * vStride, v, 0, halfW);
            for (var x = 0; x < width; x++)
            {
                var (cb, cr) = (u[x >> shift] - 128, v[x >> shift] - 128);
                var r = Math.Clamp(l[x] + (cr * 91915 + 32768 >> 16), 0, 255);
                var g = Math.Clamp(l[x] - (cb * 22592 + cr * 46802 + 32768 >> 16), 0, 255);
                var b = Math.Clamp(l[x] + (cb * 116198 + 32768 >> 16), 0, 255);
                var c = (r * 31 + 127) / 255 << 11 | (g * 63 + 127) / 255 << 5 | (b * 31 + 127) / 255;
                (pixels[y * stride + x * 2], pixels[y * stride + x * 2 + 1]) = ((byte)c, (byte)(c >> 8));
            }
            return row;
        }, _ => { });
        return new(width, height, pixels);
    }

    public void Dispose()
    {
        if (!_isOpen) return;
        _isOpen = false;
        aom_codec_destroy(_context);
        Marshal.FreeHGlobal(_context);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Config { public uint Threads, Width, Height, AllowLow; }

    [StructLayout(LayoutKind.Sequential)]
    private struct Image
    {
        public int Format, Primaries, Transfer, Matrix, Mono, ChromaAt, Range;
        public uint StoredWidth, StoredHeight, BitDepth, Width, Height, RenderWidth, RenderHeight, ShiftX, ShiftY;
        public nint Y, U, V;
        public int YStride, UStride, VStride;
    }

    private const string Library = "libaom";
    [DllImport(Library)] private static extern nint aom_codec_av1_dx();
    [DllImport(Library)] private static extern int aom_codec_dec_init_ver(nint context, nint codec, ref Config config, int flags, int version);
    [DllImport(Library)] private static extern int aom_codec_decode(nint context, byte[] data, nint size, nint user);
    [DllImport(Library)] private static extern nint aom_codec_get_frame(nint context, ref nint at);
    [DllImport(Library)] private static extern int aom_codec_destroy(nint context);
}
