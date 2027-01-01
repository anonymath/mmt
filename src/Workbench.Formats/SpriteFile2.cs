using System.Buffers.Binary;

namespace Workbench.Formats;

/// <summary>SFF第2版の中の色の番号。同じ実体なら、色を書き換えた前と後。</summary>
/// <param name="Count">ファイルに入っていた色の数。</param>
public sealed record PalettePlace(int Group, int Number, int Count)
{
    /// <summary>試合で使う、キャラの色のグループ。1番が元の色。</summary>
    public const int PlayerGroup = 1;
    public bool IsPlayer => Group == PlayerGroup && Number is >= 1 and <= 12;
}

/// <summary>SFFの絵の並び。</summary>
/// <param name="palettes">第2版の色の表。どの絵も使わない色も入る。第1版には表がないので null。</param>
public sealed class SpriteList(IEnumerable<Sprite> sprites, IReadOnlyList<SpritePalette>? palettes) : List<Sprite>(sprites)
{
    public IReadOnlyList<SpritePalette>? Palettes => palettes;
    public SpritePalette? Player(int number) => palettes?.FirstOrDefault(p => p.Place is { IsPlayer: true } place && place.Number == number);
}

// 第2版 (MUGEN 1.0、1.1、IKEMEN GO)。公式の sff2png と照合した (m0/tools/verify_sff2.py)。
public sealed partial class SpriteFile
{
    private const int PaletteNode = 16, SpriteNode = 28, SmallCount = 32;

    public bool IsNew => _header[15] == 2;

    private delegate byte[] Part(long at, long length);

    /// <param name="wanted">1枚だけ読む時の番号。前に書いたものほど優先する。</param>
    /// <param name="player">その絵がキャラの色を使う時の、pal の番号。</param>
    private static SpriteList ReadNew(byte[] header, long size, Part part, (int Group, int Number)[]? wanted = null, int player = 1)
    {
        long At(int i) => BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(36 + i * 4));
        // 件数が壊れていても、ファイルにある分だけを読む。
        byte[] Table(long at, long count, int node) => at >= size ? [] : part(at, Math.Min(count, (size - at) / node) * node);
        byte[] Data(long start, long at, long length) => start + at >= size ? [] : part(start + at, Math.Min(length, size - start - at));
        var (sprites, palettes) = (Table(At(0), At(1), SpriteNode), Table(At(2), At(3), PaletteNode));
        var (literal, loaded) = (At(4), At(6));

        var table = new SpritePalette[palettes.Length / PaletteNode];
        SpritePalette Colors(int i)
        {
            if (i >= table.Length) return SpritePalette.Black;
            if (table[i] is { } known) return known;
            var p = palettes.AsSpan(i * PaletteNode, PaletteNode);
            var (count, length) = (Math.Min((int)U16(p, 4), 256), BinaryPrimitives.ReadUInt32LittleEndian(p[12..]));
            var place = new PalettePlace(Short(p, 0), Short(p, 2), count);
            if (length == 0 && U16(p, 6) is var same && same < i) return table[i] = new(Colors(same).Rgb, place, Colors(same).Alpha);
            var (bytes, rgb, alpha) = (Data(literal, BinaryPrimitives.ReadUInt32LittleEndian(p[8..]), Math.Min(length, 1024)), new byte[SpritePalette.Size], new byte[256]);
            for (var c = 0; c < bytes.Length / 4; c++)
            {
                bytes.AsSpan(c * 4, 3).CopyTo(rgb.AsSpan(c * 3));
                alpha[c] = bytes[c * 4 + 3];
            }
            return table[i] = new(rgb, place, alpha);
        }

        var all = sprites.Length / SpriteNode;
        ReadOnlySpan<byte> Node(int i) => sprites.AsSpan(i * SpriteNode, SpriteNode);
        static uint Length(ReadOnlySpan<byte> s) => BinaryPrimitives.ReadUInt32LittleEndian(s[20..]);
        static bool IsLink(ReadOnlySpan<byte> s, int i) => Length(s) == 0 && U16(s, 12) < i;
        var images = new SpriteImage[all];
        var places = new Dictionary<(long, uint, int), SpriteImage>();
        SpriteImage Image(int i)
        {
            // 写しの写しもある。必ず前を指すので終わる。
            while (images[i] is null && IsLink(Node(i), i)) i = U16(Node(i), 12);
            if (images[i] is { } known) return known;
            var s = Node(i);
            var (at, length, flags) = ((long)BinaryPrimitives.ReadUInt32LittleEndian(s[16..]), Length(s), U16(s, 26));
            var start = (flags & 1) != 0 ? loaded : literal;
            if (places.TryGetValue((start + at, length, s[15]), out known) && length > 0) return images[i] = known;
            return images[i] = places[(start + at, length, s[15])] = SpriteImage.Packed(s[14], s[15], (byte)flags, U16(s, 4), U16(s, 6), length == 0 ? [] : Data(start, at, length));
        }
        Sprite Made(int i)
        {
            var s = Node(i);
            var image = Image(i);
            return new() { Group = Short(s, 0), Number = Short(s, 2), AxisX = Short(s, 8), AxisY = Short(s, 10), Image = image, Palette = image.IsTrueColor ? SpritePalette.Black : Colors(U16(s, 24)), IsCopy = IsLink(s, i) };
        }

        if (wanted is not null)
        {
            foreach (var (group, number) in wanted)
                for (var i = 0; i < all; i++) if (Short(Node(i), 0) == group && Short(Node(i), 2) == number)
                {
                    var one = Made(i);
                    if (one.Palette.Place is { IsPlayer: true, Number: 1 })
                        for (var p = 0; p < table.Length; p++) if (Colors(p) is { Place: { IsPlayer: true } at } colors && at.Number == player) one = one with { Palette = colors };
                    return new([one], null);
                }
            return new([], null);
        }
        var made = Enumerable.Range(0, all).Select(Made).ToList();
        return ArrangeNew(made, [.. Enumerable.Range(0, table.Length).Select(Colors)]);
    }

    private static ushort U16(ReadOnlySpan<byte> h, int at) => BinaryPrimitives.ReadUInt16LittleEndian(h[at..]);

    /// <summary>ファイルの版に合わせて、並びを保存できる形にする。</summary>
    /// <param name="table">今の色の表。</param>
    public SpriteList Arrange(IEnumerable<Sprite> sprites, IReadOnlyList<SpritePalette>? table) => IsNew ? ArrangeNew(sprites, table ?? []) : new(Arrange(sprites), null);

    /// <summary>
    /// 第2版は、どの絵も表の色を番号で指すので、並びを変えても色は変わらない。表にない色だけを足す。
    /// 使う絵がなくなった色も残す。ステートの RemapPal が、番号で使うことがある。
    /// </summary>
    private static SpriteList ArrangeNew(IEnumerable<Sprite> sprites, IReadOnlyList<SpritePalette> table)
    {
        var (items, next) = (sprites.ToList(), table.ToList());
        var used = items.Select(s => s.Palette).ToHashSet();
        var known = next.ToHashSet();
        var moved = new Dictionary<SpritePalette, SpritePalette>();
        var (images, colors) = (new HashSet<SpriteImage>(), new HashSet<SpritePalette>());
        for (var i = 0; i < items.Count; i++)
        {
            var (s, isColored) = (items[i], !items[i].Image.IsTrueColor);
            var palette = isColored ? s.Palette : SpritePalette.Black;
            if (isColored && !known.Contains(palette) && !moved.TryGetValue(palette, out palette!))
            {
                palette = s.Palette;
                // 色を書き換えた時は、前の色と入れ替える。前の色を使う絵が残っていれば、別の色になったもの。
                var at = palette.Place is { } place ? next.FindIndex(p => ReferenceEquals(p.Place, place) && !used.Contains(p)) : -1;
                if (at >= 0) next[at] = palette;
                else next.Add(moved[palette] = palette = new(palette.Rgb, Free(next, s), palette.Alpha));
                known.Add(palette);
            }
            var (isCopy, isShared) = (!images.Add(s.Image) && s.IsCopy, isColored && !colors.Add(palette));
            if (!ReferenceEquals(palette, s.Palette) || isCopy != s.IsCopy || isShared != s.IsShared || s.Source is not null) items[i] = s with { Palette = palette, IsCopy = isCopy, IsShared = isShared, Source = null };
        }
        return new(items, next);
    }

    /// <summary>公式の道具と同じく、最初に使う絵の番号を付ける。キャラの色のグループには入れない。</summary>
    private static PalettePlace Free(List<SpritePalette> table, Sprite sprite)
    {
        var group = sprite.Group == PalettePlace.PlayerGroup ? 9999 : sprite.Group;
        var taken = table.Where(p => p.Place?.Group == group).Select(p => p.Place!.Number).ToHashSet();
        var number = Math.Max(sprite.Number, 0);
        while (taken.Contains(number)) number = number >= short.MaxValue ? 0 : number + 1;
        return new(group, number, sprite.Image.NeedsEightBits ? 256 : SmallCount);
    }

    private void WriteNew(Stream file, IReadOnlyList<Sprite> sprites)
    {
        var list = sprites as SpriteList is { Palettes: not null } ready ? ready : ArrangeNew(sprites, Sprites.Palettes ?? []);
        var table = list.Palettes!;
        if (list.Count > ushort.MaxValue || table.Count > ushort.MaxValue) throw new IOException("65535");
        var number = new Dictionary<SpritePalette, int>();
        for (var i = 0; i < table.Count; i++) number.TryAdd(table[i], i);

        // 32色の表は5ビットの絵、256色の表は8ビットの絵だけが使うようにそろえる。混ざると、公式の道具では16番からの色が出ない (実測)。
        var uses = list.Where(s => !s.Image.IsBroken).Select(s => (s.Image, s.Palette)).Distinct().ToList();
        var wide = table.Where(p => p.Place!.Count > SmallCount || p.Rgb.AsSpan(SmallCount * 3).ContainsAnyExcept((byte)0)).ToHashSet();
        var deep = uses.Select(u => u.Image).Distinct().Where(i => i.NeedsEightBits).ToHashSet();
        for (var before = -1; before != wide.Count + deep.Count;)
        {
            before = wide.Count + deep.Count;
            foreach (var (image, palette) in uses) if (deep.Contains(image) || wide.Contains(palette)) { deep.Add(image); wide.Add(palette); }
        }
        var isOpaque = _header[13] > 0; // 2.0.1 からは、0番だけが透明
        List<byte[]> colors = [];
        foreach (var p in table)
        {
            var count = p.Place!.Count;
            if (wide.Contains(p)) count = 256;
            var bytes = new byte[count * 4];
            for (var c = 0; c < count; c++)
            {
                p.Rgb.AsSpan(c * 3, 3).CopyTo(bytes.AsSpan(c * 4));
                bytes[c * 4 + 3] = p.Alpha is { } alpha && (c < p.Place.Count || p.Place.Count == 0) ? alpha[c] : isOpaque && c > 0 ? (byte)255 : (byte)0;
            }
            colors.Add(bytes);
        }

        var places = new Dictionary<SpriteImage, (int First, long At, int Length, byte Format, byte Depth, byte Flags)>();
        var (literal, loaded) = (colors.Sum(c => (long)c.Length), 0L);
        List<(ReadOnlyMemory<byte> Data, bool IsLoaded)> parts = [];
        var nodes = new byte[table.Count * PaletteNode + list.Count * SpriteNode];
        var at = 0L;
        for (var i = 0; i < table.Count; i++)
        {
            var p = nodes.AsSpan(i * PaletteNode);
            var place = table[i].Place!;
            BinaryPrimitives.WriteInt16LittleEndian(p, (short)place.Group);
            BinaryPrimitives.WriteInt16LittleEndian(p[2..], (short)place.Number);
            BinaryPrimitives.WriteUInt16LittleEndian(p[4..], (ushort)(colors[i].Length / 4));
            BinaryPrimitives.WriteUInt32LittleEndian(p[8..], (uint)at);
            BinaryPrimitives.WriteUInt32LittleEndian(p[12..], (uint)colors[i].Length);
            at += colors[i].Length;
        }
        for (var i = 0; i < list.Count; i++)
        {
            var s = list[i];
            var n = nodes.AsSpan(table.Count * PaletteNode + i * SpriteNode);
            var isFirst = !places.TryGetValue(s.Image, out var place);
            if (isFirst)
            {
                var (data, format, depth, flags) = s.Image.ToPacked(deep.Contains(s.Image));
                var isLoaded = (flags & 1) != 0;
                places[s.Image] = place = (i, isLoaded ? loaded : literal, data.Length, format, depth, flags);
                parts.Add((data, isLoaded));
                if (isLoaded) loaded += data.Length; else literal += data.Length;
            }
            var isLink = !isFirst && s.IsCopy;
            BinaryPrimitives.WriteInt16LittleEndian(n, (short)s.Group);
            BinaryPrimitives.WriteInt16LittleEndian(n[2..], (short)s.Number);
            BinaryPrimitives.WriteUInt16LittleEndian(n[4..], (ushort)s.Image.StoredWidth);
            BinaryPrimitives.WriteUInt16LittleEndian(n[6..], (ushort)s.Image.StoredHeight);
            BinaryPrimitives.WriteInt16LittleEndian(n[8..], (short)s.AxisX);
            BinaryPrimitives.WriteInt16LittleEndian(n[10..], (short)s.AxisY);
            BinaryPrimitives.WriteUInt16LittleEndian(n[12..], (ushort)(isLink ? place.First : 0));
            (n[14], n[15]) = (place.Format, place.Depth);
            BinaryPrimitives.WriteUInt32LittleEndian(n[16..], (uint)place.At);
            BinaryPrimitives.WriteUInt32LittleEndian(n[20..], isLink ? 0 : (uint)place.Length);
            BinaryPrimitives.WriteUInt16LittleEndian(n[24..], (ushort)number.GetValueOrDefault(s.Palette));
            BinaryPrimitives.WriteUInt16LittleEndian(n[26..], place.Flags);
        }

        var start = (long)HeaderSize + nodes.Length;
        if (start + literal + loaded > uint.MaxValue) throw new IOException("4GB");
        var header = _header.ToArray();
        long[] fields = [HeaderSize + table.Count * PaletteNode, list.Count, HeaderSize, table.Count, start, literal, loaded > 0 ? start + literal : 0, loaded];
        for (var i = 0; i < fields.Length; i++) BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(36 + i * 4), (uint)fields[i]);
        file.Write(header);
        file.Write(nodes);
        foreach (var c in colors) file.Write(c);
        foreach (var isLoaded in new[] { false, true })
            foreach (var p in parts) if (p.IsLoaded == isLoaded) file.Write(p.Data.Span);
    }
}
