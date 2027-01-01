namespace Workbench.Formats;

/// <summary>
/// 作業の履歴に絵を書く。同じ実体は番号で指し、2度は書かない。
/// 読む時は、書いた時と同じ順に作り直すので、どの絵がどの色を分け合うかも元のままになる。書く時と読む時で、別々に1つずつ使う。
/// </summary>
public sealed class SpriteLog
{
    private const int New = -1, None = -2, NewPlaced = -3;
    private readonly Dictionary<object, int> _ids = new(ReferenceEqualityComparer.Instance);
    private readonly List<object> _made = [];

    // 色のない絵の黒は、実体で見分けている。
    public SpriteLog() => Add(SpritePalette.Black);

    private T Add<T>(T made) where T : notnull
    {
        _ids[made] = _made.Count;
        _made.Add(made);
        return made;
    }

    private bool IsNew(BinaryWriter to, object item)
    {
        var known = _ids.TryGetValue(item, out var id);
        to.Write(known ? id : New);
        return !known;
    }

    private bool IsNew(BinaryReader from, out object known)
    {
        var id = from.ReadInt32();
        known = id >= 0 && id < _made.Count ? _made[id] : null!;
        return known is null ? id == New ? true : throw new InvalidDataException() : false;
    }

    private static void WriteBytes(BinaryWriter to, ReadOnlySpan<byte> bytes) { to.Write(bytes.Length); to.Write(bytes); }
    private static byte[] ReadBytes(BinaryReader from)
    {
        var length = from.ReadInt32();
        return length >= 0 && from.ReadBytes(length) is var bytes && bytes.Length == length ? bytes : throw new InvalidDataException();
    }

    public void Write(BinaryWriter to, Sprite sprite)
    {
        if (!IsNew(to, sprite)) return;
        if (sprite.Source is not { } source) to.Write(None);
        else if (IsNew(to, source))
        {
            WriteBytes(to, source.Header.Span);
            WriteBytes(to, source.Data.Span);
            to.Write(source.IsShared);
            to.Write(source.CopyOf);
            // 読んだままの絵は、上に書いた中身から作れる。
            var isInside = source.CopyOf < 0 && !_ids.ContainsKey(source.Image);
            to.Write(isInside);
            if (isInside) Add(source.Image); else Write(to, source.Image);
            Write(to, source.Palette);
            Add(source);
        }
        Write(to, sprite.Image);
        Write(to, sprite.Palette);
        foreach (var value in new[] { sprite.Group, sprite.Number, sprite.AxisX, sprite.AxisY }) to.Write(value);
        to.Write(sprite.IsShared);
        to.Write(sprite.IsCopy);
        Add(sprite);
    }

    private void Write(BinaryWriter to, SpriteImage image) { if (IsNew(to, image)) { WriteBytes(to, image.Stored.Span); Add(image); } }
    private void Write(BinaryWriter to, SpritePalette palette)
    {
        if (palette.Place is not { } place || _ids.ContainsKey(palette)) { if (IsNew(to, palette)) { to.Write(palette.Rgb); Add(palette); } return; }
        to.Write(NewPlaced);
        // 色を書き換えた前と後は、同じ番号の実体を指す。
        if (IsNew(to, place)) { foreach (var value in new[] { place.Group, place.Number, place.Count }) to.Write(value); Add(place); }
        to.Write(palette.Alpha is not null);
        if (palette.Alpha is { } alpha) to.Write(alpha);
        to.Write(palette.Rgb);
        Add(palette);
    }

    /// <summary>SFF第2版の色の表。</summary>
    public void WriteTable(BinaryWriter to, IReadOnlyList<SpritePalette> table)
    {
        to.Write(table.Count);
        foreach (var palette in table) Write(to, palette);
    }

    public List<SpritePalette> ReadTable(BinaryReader from) => from.ReadInt32() is >= 0 and <= ushort.MaxValue and var n ? [.. Enumerable.Range(0, n).Select(_ => ReadPalette(from))] : throw new InvalidDataException();

    public Sprite Read(BinaryReader from)
    {
        if (!IsNew(from, out var known)) return (Sprite)known;
        Sprite.Original? source = null;
        var id = from.ReadInt32();
        if (id == New)
        {
            var (header, data, isShared, copyOf) = (ReadBytes(from), ReadBytes(from), from.ReadBoolean(), from.ReadInt32());
            var inside = from.ReadBoolean() ? Add(new SpriteImage(data)) : ReadImage(from);
            source = Add(new Sprite.Original(header, data, isShared, inside, ReadPalette(from), copyOf));
        }
        else if (id != None) source = id >= 0 && id < _made.Count ? (Sprite.Original)_made[id] : throw new InvalidDataException();
        return Add(new Sprite
        {
            Source = source, Image = ReadImage(from), Palette = ReadPalette(from),
            Group = from.ReadInt32(), Number = from.ReadInt32(), AxisX = from.ReadInt32(), AxisY = from.ReadInt32(), IsShared = from.ReadBoolean(), IsCopy = from.ReadBoolean(),
        });
    }

    private SpriteImage ReadImage(BinaryReader from) => IsNew(from, out var known) ? Add(new SpriteImage(ReadBytes(from))) : (SpriteImage)known;
    private SpritePalette ReadPalette(BinaryReader from)
    {
        static byte[] Bytes(BinaryReader from, int length) => from.ReadBytes(length) is var bytes && bytes.Length == length ? bytes : throw new InvalidDataException();
        var id = from.ReadInt32();
        if (id >= 0) return id < _made.Count ? (SpritePalette)_made[id] : throw new InvalidDataException();
        if (id == New) return Add(new SpritePalette(Bytes(from, SpritePalette.Size)));
        if (id != NewPlaced) throw new InvalidDataException();
        var place = IsNew(from, out var known) ? Add(new PalettePlace(from.ReadInt32(), from.ReadInt32(), from.ReadInt32())) : (PalettePlace)known;
        var alpha = from.ReadBoolean() ? Bytes(from, 256) : null;
        return Add(new SpritePalette(Bytes(from, SpritePalette.Size), place, alpha));
    }
}
