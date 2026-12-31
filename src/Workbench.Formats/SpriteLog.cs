namespace Workbench.Formats;

/// <summary>
/// 作業の履歴に絵を書く。同じ実体は番号で指し、2度は書かない。
/// 読む時は、書いた時と同じ順に作り直すので、どの絵がどの色を分け合うかも元のままになる。書く時と読む時で、別々に1つずつ使う。
/// </summary>
public sealed class SpriteLog
{
    private const int New = -1, None = -2;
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

    private void Write(BinaryWriter to, SpriteImage image) { if (IsNew(to, image)) { WriteBytes(to, image.Pcx.Span); Add(image); } }
    private void Write(BinaryWriter to, SpritePalette palette) { if (IsNew(to, palette)) { to.Write(palette.Rgb); Add(palette); } }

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
    private SpritePalette ReadPalette(BinaryReader from) => IsNew(from, out var known) ? Add(new SpritePalette(from.ReadBytes(SpritePalette.Size) is { Length: SpritePalette.Size } rgb ? rgb : throw new InvalidDataException())) : (SpritePalette)known;
}
