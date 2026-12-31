using System.Buffers.Binary;

namespace Workbench.Formats;

/// <summary>256色。同じ1つを共有している絵は、同じ実体を指す。</summary>
public sealed class SpritePalette(byte[] rgb)
{
    public const int Size = 768;

    /// <summary>MUGENが色を見つけられない絵は、真っ黒になる (実測)。</summary>
    public static SpritePalette Black { get; } = new(new byte[Size]);

    /// <summary>赤緑青の順に256色。0番は透明。書き換えない。</summary>
    public byte[] Rgb => rgb;

    public bool IsSame(SpritePalette other) => ReferenceEquals(this, other) || rgb.AsSpan().SequenceEqual(other.Rgb);

    public SpritePalette Copy() => new(rgb);

    /// <summary>ACTは255番から逆の順に並ぶ。</summary>
    public static SpritePalette FromAct(ReadOnlySpan<byte> act)
    {
        if (act.Length < Size) throw new InvalidDataException();
        var rgb = new byte[Size];
        for (var i = 0; i < 256; i++) act.Slice((255 - i) * 3, 3).CopyTo(rgb.AsSpan(i * 3));
        return new(rgb);
    }

    public byte[] ToAct()
    {
        var act = new byte[Size];
        for (var i = 0; i < 256; i++) rgb.AsSpan(i * 3, 3).CopyTo(act.AsSpan((255 - i) * 3));
        return act;
    }

    /// <summary>一番近い色の番号。0番は透明なので選ばない。</summary>
    public int Nearest(int r, int g, int b)
    {
        var (best, least) = (1, int.MaxValue);
        for (var i = 1; i < 256; i++)
        {
            var (dr, dg, db) = (rgb[i * 3] - r, rgb[i * 3 + 1] - g, rgb[i * 3 + 2] - b);
            var distance = dr * dr * 3 + dg * dg * 4 + db * db * 2;
            if (distance < least) (best, least) = (i, distance);
            if (distance == 0) break;
        }
        return best;
    }
}

/// <summary>絵1枚の点の並び。同じ絵として扱うものは、同じ実体を指す。中身は変わらない。</summary>
public sealed class SpriteImage
{
    private const int HeaderSize = 128;
    private readonly ReadOnlyMemory<byte> _data;
    private int _end;

    /// <summary>PCXの、見出しと点のデータだけ。うしろの目印やパレットは含まない。</summary>
    internal ReadOnlyMemory<byte> Pcx => _data[..End];

    /// <summary>点のデータの終わり。</summary>
    private int End
    {
        get
        {
            if (_end == 0) _end = IsBroken ? _data.Length : Decode(null);
            return _end;
        }
    }

    public int Width { get; }
    public int Height { get; }

    internal SpriteImage(ReadOnlyMemory<byte> pcx)
    {
        _data = pcx;
        if (pcx.Length < HeaderSize) return;
        var h = pcx.Span;
        var (width, height) = (BinaryPrimitives.ReadUInt16LittleEndian(h[8..]) - BinaryPrimitives.ReadUInt16LittleEndian(h[4..]) + 1, BinaryPrimitives.ReadUInt16LittleEndian(h[10..]) - BinaryPrimitives.ReadUInt16LittleEndian(h[6..]) + 1);
        // 壊れた絵は大きさ0とし、ほかの絵は見られるようにする。
        if (h[0] == 10 && h[3] == 8 && width > 0 && height > 0 && (long)width * height <= 64_000_000) (Width, Height) = (width, height);
    }

    public bool IsBroken => Width == 0;
    /// <summary>点が圧縮されているか。</summary>
    public bool IsPacked => !IsBroken && _data.Span[2] == 1;

    /// <summary>左上から並べた色の番号。</summary>
    public byte[] Pixels()
    {
        var pixels = new byte[Width * Height];
        if (!IsBroken) _end = Decode(pixels);
        return pixels;
    }

    /// <returns>点のデータの終わり。</returns>
    private int Decode(byte[]? pixels)
    {
        var data = _data.Span;
        var (planes, stride) = (Math.Max((int)data[65], 1), (int)BinaryPrimitives.ReadUInt16LittleEndian(data[66..]));
        if (stride == 0) stride = Width;
        var line = stride * planes;
        var isPacked = data[2] == 1;
        int x = 0, y = 0;
        var at = HeaderSize;
        while (at < data.Length && y < Height)
        {
            int value = data[at++], run = 1;
            if (isPacked && value >= 0xC0)
            {
                if (at >= data.Length) break;
                (run, value) = (value & 0x3F, data[at++]);
            }
            // 1続きが行をまたぐことがある。
            while (run > 0 && y < Height)
            {
                var part = Math.Min(run, line - x);
                if (x < Width && pixels is not null) pixels.AsSpan(y * Width + x, Math.Min(part, Width - x)).Fill((byte)value);
                (x, run) = (x + part, run - part);
                if (x >= line) (x, y) = (0, y + 1);
            }
        }
        return at;
    }

    public static SpriteImage Create(byte[] pixels, int width, int height)
    {
        if (width is < 1 or > ushort.MaxValue || height is < 1 or > ushort.MaxValue || pixels.Length != width * height) throw new ArgumentException("大きさ", nameof(pixels));
        using var result = new MemoryStream(HeaderSize + pixels.Length);
        Span<byte> head = stackalloc byte[HeaderSize];
        head.Clear();
        (head[0], head[1], head[2], head[3], head[65], head[68]) = (10, 5, 1, 8, 1, 1);
        BinaryPrimitives.WriteUInt16LittleEndian(head[8..], (ushort)(width - 1));
        BinaryPrimitives.WriteUInt16LittleEndian(head[10..], (ushort)(height - 1));
        BinaryPrimitives.WriteUInt16LittleEndian(head[12..], (ushort)width);
        BinaryPrimitives.WriteUInt16LittleEndian(head[14..], (ushort)height);
        BinaryPrimitives.WriteUInt16LittleEndian(head[66..], (ushort)width);
        result.Write(head);
        for (var y = 0; y < height; y++)
        {
            var row = pixels.AsSpan(y * width, width);
            for (var x = 0; x < width;)
            {
                var run = 1;
                while (run < 63 && x + run < width && row[x + run] == row[x]) run++;
                if (run > 1 || row[x] >= 0xC0) result.WriteByte((byte)(0xC0 | run));
                result.WriteByte(row[x]);
                x += run;
            }
        }
        return new(result.ToArray());
    }

    /// <summary>
    /// 点のデータのうしろで最初の 0x0C を探し、その次からの768バイトを色とする。余りのバイトがあっても、MUGENと同じ所を読む (m0/tools/survey_sprites.py pal6)。
    /// </summary>
    public static (SpriteImage Image, SpritePalette? Palette) FromPcx(ReadOnlyMemory<byte> data)
    {
        var image = new SpriteImage(data);
        if (data.Length < HeaderSize) return (image, null);
        var mark = image.End + data.Span[image.End..].IndexOf((byte)12);
        return (image, mark >= image.End && mark + 1 + SpritePalette.Size <= data.Length ? new(data.Slice(mark + 1, SpritePalette.Size).ToArray()) : null);
    }

    /// <summary>単独のPCXファイルにする。</summary>
    public byte[] ToPcx(SpritePalette palette) => [.. Pcx.Span, 12, .. palette.Rgb];
}
