using System.Buffers;
using System.Buffers.Binary;
using System.Numerics;
using System.Runtime.InteropServices;

namespace Workbench.Debug;

/// <summary>
/// 1フレーム分のメモリ。読まれた場所を4KBのページ単位で写し取り、同じ内容をあとから何度でも読める。
/// 解釈前の形で残すため、値の位置が新しく判明しても古い記録に適用できる。
/// </summary>
/// <param name="before">前のフレーム。変わっていないページを共有し、毎フレームのメモリの使い捨てを減らす。</param>
internal sealed class FramePages(MemoryView? source, bool isScripted = false, FramePages? before = null) : MemoryView
{
    private MemoryView? _source = source;
    private FramePages? _before = before;
    private byte[]? _spare;
    /// <summary>写し取る間に何度も読まれる、大きな場所。読む側は書き換えない。</summary>
    private readonly Dictionary<(uint, int), Block> _large = [];
    private readonly bool _isScripted = source?.IsScripted ?? isScripted;
    public override bool IsScripted => _isScripted;

    /// <summary>これ以上は写し取らない。あとから読んで、別のフレームの内容が混ざるのを防ぐ。</summary>
    public void Close()
    {
        (_source, _before, _spare) = (null, null, null);
        _large.Clear();
    }

    private const int PageSize = 0x1000, LargeSize = 0x400, HeadSize = 5;
    private enum Kind : byte { Same, Changed, Full }

    private readonly Dictionary<uint, byte[]> _pages = [];

    public override Block? Read(uint address, int size)
    {
        if (address < 0x10000) return null;
        var isShared = _source is not null && size >= LargeSize;
        if (isShared && _large.TryGetValue((address, size), out var known)) return known;
        var data = new byte[size];
        for (var done = 0; done < size;)
        {
            var at = address + (uint)done;
            var offset = (int)(at % PageSize);
            if (Page(at - (uint)offset) is not { } page) return null;
            var n = Math.Min(size - done, PageSize - offset);
            page.AsSpan(offset, n).CopyTo(data.AsSpan(done));
            done += n;
        }
        if (isShared) _large[(address, size)] = new Block(data);
        return new Block(data);
    }

    /// <summary>写し取る間は元から引く。登録の数だけ並んだ表を、丸ごと残さないため。</summary>
    public override uint[] CharacterRecords() => _source?.CharacterRecords() ?? base.CharacterRecords();

    private byte[]? Page(uint start)
    {
        if (_pages.TryGetValue(start, out var page)) return page;
        if (_source is null || !_source.Read(start, _spare ??= new byte[PageSize])) return null;
        if (_before?._pages.GetValueOrDefault(start) is { } old && old.AsSpan().SequenceEqual(_spare)) page = old;
        else (page, _spare) = (_spare, null);
        _pages.Add(start, page);
        return page;
    }

    /// <summary>前のフレームとの差だけを書き出す。使い終わったら ArrayPool に返す。</summary>
    public ArraySegment<byte> Encode(FramePages? previous)
    {
        var output = ArrayPool<byte>.Shared.Rent(_pages.Count * (HeadSize + PageSize));
        var at = 0;
        foreach (var (start, page) in _pages)
        {
            var old = previous?._pages.GetValueOrDefault(start);
            var kind = old is null ? Kind.Full : ReferenceEquals(page, old) || page.AsSpan().SequenceEqual(old) ? Kind.Same : Kind.Changed;
            BinaryPrimitives.WriteUInt32LittleEndian(output.AsSpan(at), start);
            output[at + 4] = (byte)kind;
            at += HeadSize;
            if (kind == Kind.Same) continue;
            if (kind == Kind.Full) page.CopyTo(output, at);
            else Delta.Xor(page, old!, output.AsSpan(at, PageSize));
            at += PageSize;
        }
        return new(output, 0, at);
    }

    /// <param name="names">記録に残してあるコマンドの名前。</param>
    /// <exception cref="InvalidDataException">壊れている。</exception>
    public static FramePages Decode(ReadOnlySpan<byte> data, FramePages? previous, Func<uint, uint, int, string[]> names, bool isScripted)
    {
        var frame = new FramePages(null, isScripted) { CommandNames = names };
        while (data.Length > 0)
        {
            if (data.Length < 5) throw new InvalidDataException();
            var start = BinaryPrimitives.ReadUInt32LittleEndian(data);
            var kind = (Kind)data[4];
            data = data[5..];
            var old = kind == Kind.Full ? null : previous?._pages.GetValueOrDefault(start) ?? throw new InvalidDataException();
            if (kind == Kind.Same)
            {
                frame._pages[start] = old!;
                continue;
            }
            if (data.Length < PageSize) throw new InvalidDataException();
            var page = data[..PageSize].ToArray();
            frame._pages[start] = old is null ? page : Delta.Xor(page, old);
            data = data[PageSize..];
        }
        return frame;
    }
}

internal static class Delta
{
    public static byte[] Xor(byte[] a, byte[] b)
    {
        var result = new byte[a.Length];
        Xor(a, b, result);
        return result;
    }

    public static void Xor(byte[] a, byte[] b, Span<byte> result)
    {
        var x = MemoryMarshal.Cast<byte, Vector<byte>>(a.AsSpan());
        var y = MemoryMarshal.Cast<byte, Vector<byte>>(b.AsSpan());
        var r = MemoryMarshal.Cast<byte, Vector<byte>>(result);
        for (var i = 0; i < r.Length; i++) r[i] = x[i] ^ y[i];
        for (var i = r.Length * Vector<byte>.Count; i < a.Length; i++) result[i] = (byte)(a[i] ^ b[i]);
    }
}
