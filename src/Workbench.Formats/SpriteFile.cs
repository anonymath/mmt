using System.Buffers.Binary;

namespace Workbench.Formats;

public enum SpriteFileProblem { NotSprites, NewVersion }

public sealed class SpriteFileException(SpriteFileProblem problem) : Exception(problem.ToString())
{
    public SpriteFileProblem Problem => problem;
}

/// <summary>SFFの中の1枚。書き換える時は新しいものを作るので、前の並びを取っておけば元に戻せる。</summary>
public sealed record Sprite
{
    public required int Group { get; init; }
    public required int Number { get; init; }
    public required int AxisX { get; init; }
    public required int AxisY { get; init; }
    public required SpriteImage Image { get; init; }

    /// <summary>この絵に実際に使われる色。</summary>
    public required SpritePalette Palette { get; init; }

    /// <summary>自分の色を持たず、前の絵の色を使う。</summary>
    public bool IsShared { get; init; }

    /// <summary>中身を持たず、前にある同じ絵を指す。色も指した先のものになる。</summary>
    public bool IsCopy { get; init; }

    /// <summary>読んだ時のままの姿。変えていない絵を1バイトも変えずに書くために使う。</summary>
    internal Original? Source { get; init; }

    /// <summary>読んだファイルに入っていた、絵にも色にも使われない余りの大きさ。</summary>
    public int Waste => Source is not { } s || !ReferenceEquals(s.Image, Image) || Image.IsBroken ? 0
        : s.CopyOf >= 0 ? s.Data.Length : Math.Max(0, s.Data.Length - Image.Pcx.Length - (s.IsShared ? 1 : 1 + SpritePalette.Size));

    /// <summary>読んだ時の姿を引き継がずに、書き直すもの。</summary>
    public Sprite Rebuilt(SpriteImage image) => this with { Image = image, Source = null };

    internal sealed record Original(ReadOnlyMemory<byte> Header, ReadOnlyMemory<byte> Data, bool IsShared, SpriteImage Image, SpritePalette Palette, int CopyOf);
}

/// <summary>SFF。ここは WinMUGEN の第1版で、第2版は SpriteFile2.cs。共有の決まりは WinMUGEN で実測したもの (m0/tools/survey_sprites.py)。</summary>
public sealed partial class SpriteFile
{
    private const int HeaderSize = 512, SubHeaderSize = 32;
    private static readonly byte[] Signature = "ElecbyteSpr\0"u8.ToArray();

    private readonly byte[] _header;
    private readonly bool _endsWithZero, _hadRightGroups;

    public SpriteList Sprites { get; }

    private SpriteFile(byte[] header, bool endsWithZero, IReadOnlyList<Sprite> sprites)
    {
        (_header, _endsWithZero, Sprites) = (header, endsWithZero, sprites as SpriteList ?? new(sprites, null));
        _hadRightGroups = BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(16)) == Groups(sprites);
    }

    private static int Groups(IEnumerable<Sprite> sprites) => sprites.Select(s => s.Group).Distinct().Count();

    /// <param name="isNew">第2版 (2.0.1) にする。</param>
    public static SpriteFile Empty(bool isNew = false)
    {
        var header = new byte[HeaderSize];
        Signature.CopyTo(header, 0);
        (header[13], header[15], header[32]) = (1, 1, 1);
        if (isNew)
        {
            (header[15], header[27], header[32]) = (2, 2, 0);
            return new(header, false, new SpriteList([], []));
        }
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(24), HeaderSize);
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(28), SubHeaderSize);
        return new(header, false, []);
    }

    /// <exception cref="SpriteFileException">SFFではない、または新しい版。</exception>
    public static SpriteFile Read(byte[] file)
    {
        if (file.Length == 0) return Empty(); // 空のファイルを置いたキャラもある
        if (file.Length < HeaderSize || !file.AsSpan().StartsWith(Signature)) throw new SpriteFileException(SpriteFileProblem.NotSprites);
        if (file[15] is not (1 or 2) || file[14] != 0) throw new SpriteFileException(SpriteFileProblem.NewVersion);
        if (file[15] == 2) return new(file[..HeaderSize], false, ReadNew(file, file.Length, (at, length) => file.AsSpan((int)at, (int)length).ToArray()));
        List<Sprite> sprites = [];
        var palette = SpritePalette.Black;
        long at = BinaryPrimitives.ReadUInt32LittleEndian(file.AsSpan(24));
        var endsWithZero = false;
        while (at >= 36 && at + SubHeaderSize <= file.Length)
        {
            var head = file.AsMemory((int)at, SubHeaderSize);
            var h = head.Span;
            long next = BinaryPrimitives.ReadUInt32LittleEndian(h), length = BinaryPrimitives.ReadUInt32LittleEndian(h[4..]);
            var body = at + SubHeaderSize;
            // 長さの欄は間違っていることが多く、次の絵の場所の方が正しい。
            var end = next >= body && next <= file.Length ? next : Math.Min(body + length, file.Length);
            var copyOf = BinaryPrimitives.ReadUInt16LittleEndian(h[16..]);
            var isCopy = length == 0 && copyOf < sprites.Count;
            var isShared = h[18] != 0;
            SpriteImage image;
            SpritePalette own;
            var data = file.AsMemory((int)body, (int)(end - body));
            if (isCopy) (image, own) = (sprites[copyOf].Image, sprites[copyOf].Palette);
            else
            {
                (image, var inside) = isShared ? (new(data), null) : SpriteImage.FromPcx(data);
                palette = own = isShared ? palette : inside ?? SpritePalette.Black;
            }
            sprites.Add(new()
            {
                Group = Short(h, 12), Number = Short(h, 14), AxisX = Short(h, 8), AxisY = Short(h, 10), Image = image, Palette = own, IsShared = isShared, IsCopy = isCopy,
                Source = new(head, data, isShared, image, own, isCopy ? copyOf : -1),
            });
            // 後ろへ戻る壊れたファイルで、終わらなくなるのを防ぐ。
            if (next <= at) { endsWithZero = next == 0; break; }
            at = next;
        }
        return new(file[..HeaderSize], endsWithZero, sprites);
    }

    /// <summary>ファイルを丸ごと読まずに、1枚だけ取り出す。前に書いた番号ほど優先する。なければ null。</summary>
    /// <exception cref="SpriteFileException">SFFではない、または新しい版。</exception>
    /// <param name="player">SFF第2版で、キャラの色を使う絵に付ける pal の番号。</param>
    public static Sprite? ReadOne(string path, int player, params (int Group, int Number)[] wanted)
    {
        using var file = File.OpenHandle(path);
        var size = RandomAccess.GetLength(file);
        byte[] Bytes(long at, long length)
        {
            var bytes = new byte[length];
            var done = 0;
            while (done < length && RandomAccess.Read(file, bytes.AsSpan(done), at + done) is > 0 and var n) done += n;
            return bytes;
        }
        var header = Bytes(0, Math.Min(size, HeaderSize));
        if (header.Length >= HeaderSize && header[15] == 2 && header.AsSpan().StartsWith(Signature)) return ReadNew(header, size, Bytes, wanted, player).FirstOrDefault();
        Read(header); // 形式の確認だけ
        if (header.Length == 0) return null;
        List<(long At, long End, int Group, int Number, int CopyOf, bool IsShared)> all = [];
        for (long at = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(24)); at >= 36 && at + SubHeaderSize <= size;)
        {
            var h = Bytes(at, SubHeaderSize);
            long next = BinaryPrimitives.ReadUInt32LittleEndian(h), length = BinaryPrimitives.ReadUInt32LittleEndian(h.AsSpan(4));
            var (body, copyOf) = (at + SubHeaderSize, BinaryPrimitives.ReadUInt16LittleEndian(h.AsSpan(16)));
            all.Add((at, next >= body && next <= size ? next : Math.Min(body + length, size), Short(h, 12), Short(h, 14), length == 0 && copyOf < all.Count ? copyOf : -1, h[18] != 0));
            if (next <= at) break;
            at = next;
        }
        var found = wanted.Select(w => all.FindIndex(s => (s.Group, s.Number) == w)).FirstOrDefault(i => i >= 0, -1);
        if (found < 0) return null;
        while (all[found].CopyOf >= 0) found = all[found].CopyOf;
        // 色を前の絵から借りている時は、その絵も入れる。2枚までの小さなSFFにして、いつもの読み方に任せる。
        var lender = all[found].IsShared ? all.FindLastIndex(found, s => !s.IsShared && s.CopyOf < 0) : -1;
        using var small = new MemoryStream();
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(24), HeaderSize);
        small.Write(header);
        foreach (var i in lender < 0 ? new[] { found } : [lender, found])
        {
            var part = Bytes(all[i].At, all[i].End - all[i].At);
            BinaryPrimitives.WriteUInt32LittleEndian(part, (uint)(small.Length + part.Length));
            small.Write(part);
        }
        return Read(small.ToArray()).Sprites[^1];
    }

    private static int Short(ReadOnlySpan<byte> h, int at) => BinaryPrimitives.ReadInt16LittleEndian(h[at..]);

    /// <summary>
    /// 並びを変えたあとも、どの絵の色も変わらないようにする。前の絵と色が違ってしまった共有の絵には、自分の色を持たせる。
    /// 指していた絵が前からなくなった写しと、元の絵と色が違ってしまった写しは、中身を持つ絵に戻す。
    /// </summary>
    public static List<Sprite> Arrange(IEnumerable<Sprite> sprites)
    {
        List<Sprite> result = [];
        var holders = new Dictionary<SpriteImage, Sprite>();
        var before = SpritePalette.Black;
        var owned = new HashSet<SpritePalette>();
        (SpritePalette From, SpritePalette To)? split = null;
        foreach (var original in sprites)
        {
            var s = original;
            // 元の絵の色だけが変わった時は、写しをやめて前の色を保つ。
            if (s.IsCopy && holders.TryGetValue(s.Image, out var holder) && s.Palette.IsSame(holder.Palette))
            {
                result.Add(ReferenceEquals(s.Palette, holder.Palette) ? s : s with { Palette = holder.Palette });
                continue;
            }
            if (s.IsCopy) s = s with { IsCopy = false, IsShared = true };
            if (!s.IsShared && !ReferenceEquals(s.Palette, SpritePalette.Black) && owned.Contains(s.Palette))
            {
                // 切り貼りで、同じ色を持つ絵が増えた時。MUGENは、別々に書かれた色を同じものとは見ない。
                if (ReferenceEquals(s.Palette, before)) s = s with { IsShared = true };
                else
                {
                    split = (s.Palette, s.Palette.Copy());
                    s = s with { Palette = split.Value.To };
                }
            }
            if (s.IsShared && !ReferenceEquals(s.Palette, before))
            {
                if (s.Palette.IsSame(before)) s = s with { Palette = before };
                else if (split is { } made && ReferenceEquals(made.From, s.Palette) && ReferenceEquals(made.To, before)) s = s with { Palette = before };
                else
                {
                    // 元の共有の並びから離れるので、別の色として扱う。
                    split = (s.Palette, s.Palette.Copy());
                    s = s with { IsShared = false, Palette = split.Value.To };
                }
            }
            holders.TryAdd(s.Image, s);
            before = s.Palette;
            if (!s.IsShared) owned.Add(before);
            result.Add(s);
        }
        return result;
    }

    /// <summary>試合で pal1〜pal12 の色に置き換わるパレット。(0,0) と (9000,0) が使うもの。</summary>
    public static List<SpritePalette> Replaced(IReadOnlyList<Sprite> sprites)
        => sprites is SpriteList { Palettes: not null } list ? list.Player(1) is { } first ? [first] : []
            : [.. new[] { 0, 9000 }.Select(g => sprites.FirstOrDefault(s => s.Group == g && s.Number == 0)?.Palette).OfType<SpritePalette>().Distinct()];

    public void Write(Stream file, IReadOnlyList<Sprite> sprites)
    {
        if (IsNew) { WriteNew(file, sprites); return; }
        var header = _header.ToArray();
        if (sprites.Count != Sprites.Count || !ReferenceEquals(sprites, Sprites)) BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(20), sprites.Count);
        if (_hadRightGroups || sprites.Count != Sprites.Count) BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(16), Groups(sprites));
        // 見出しの大きさが違うファイルは、512に揃える。
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(24), HeaderSize);
        file.Write(header);
        long at = HeaderSize;
        var holders = new Dictionary<SpriteImage, int>();
        var before = SpritePalette.Black;
        Span<byte> head = stackalloc byte[SubHeaderSize];
        for (var i = 0; i < sprites.Count; i++)
        {
            var s = sprites[i];
            head.Clear();
            s.Source?.Header.Span.CopyTo(head);
            ReadOnlyMemory<byte> data = default, palette = default;
            var (copyOf, length) = (0, 0u);
            var isShared = s.IsShared;
            var source = s.Source;
            if (s.IsCopy && holders.TryGetValue(s.Image, out copyOf))
            {
                // 写しの写しを指していたものは、そのまま残す。
                if (source is { CopyOf: >= 0 and var old } && old < i && ReferenceEquals(sprites[old].Image, s.Image)) copyOf = old;
                if (source is { CopyOf: >= 0 }) data = source.Data;
            }
            else
            {
                isShared = s.IsShared && s.Palette.IsSame(before);
                holders.TryAdd(s.Image, i);
                if (source is { CopyOf: < 0 } && source.IsShared == isShared && ReferenceEquals(source.Image, s.Image) && (isShared || source.Palette.IsSame(s.Palette)))
                {
                    data = source.Data;
                    copyOf = BinaryPrimitives.ReadUInt16LittleEndian(source.Header.Span[16..]);
                    length = BinaryPrimitives.ReadUInt32LittleEndian(source.Header.Span[4..]);
                }
                else
                {
                    data = s.Image.Pcx;
                    // 共有の絵にも、ほかのツールと同じく目印の1バイトだけは付ける。
                    palette = isShared ? (byte[])[12] : (byte[])[12, .. s.Palette.Rgb];
                    length = (uint)(data.Length + palette.Length);
                    copyOf = 0;
                }
                before = s.Palette;
            }
            var next = at + SubHeaderSize + data.Length + palette.Length;
            if (next > uint.MaxValue) throw new IOException("4GB");
            BinaryPrimitives.WriteUInt32LittleEndian(head, i == sprites.Count - 1 && _endsWithZero ? 0 : (uint)next);
            BinaryPrimitives.WriteUInt32LittleEndian(head[4..], length);
            BinaryPrimitives.WriteInt16LittleEndian(head[8..], (short)s.AxisX);
            BinaryPrimitives.WriteInt16LittleEndian(head[10..], (short)s.AxisY);
            BinaryPrimitives.WriteInt16LittleEndian(head[12..], (short)s.Group);
            BinaryPrimitives.WriteInt16LittleEndian(head[14..], (short)s.Number);
            BinaryPrimitives.WriteUInt16LittleEndian(head[16..], (ushort)copyOf);
            if (head[18] != 0 != isShared) head[18] = isShared ? (byte)1 : (byte)0;
            file.Write(head);
            file.Write(data.Span);
            file.Write(palette.Span);
            at = next;
        }
    }
}
