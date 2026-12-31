using System.Buffers.Binary;
using System.Numerics;
using System.Runtime.InteropServices;

namespace Workbench.Debug;

/// <summary>
/// 1フレーム分のメモリ。読まれた場所を4KBのページ単位で写し取り、同じ内容をあとから何度でも読める。
/// 解釈前の形で残すため、値の位置が新しく判明しても古い記録に適用できる。
/// </summary>
internal sealed class FramePages(MemoryView? source) : MemoryView
{
    private MemoryView? _source = source;

    /// <summary>これ以上は写し取らない。あとから読んで、別のフレームの内容が混ざるのを防ぐ。</summary>
    public void Close() => _source = null;

    private const int PageSize = 0x1000;
    private enum Kind : byte { Same, Changed, Full }

    private readonly Dictionary<uint, byte[]> _pages = [];

    public override Block? Read(uint address, int size)
    {
        if (address < 0x10000) return null;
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
        return new Block(data);
    }

    /// <summary>写し取る間は元から引く。登録の数だけ並んだ表を、丸ごと残さないため。</summary>
    public override uint[] CharacterRecords() => _source?.CharacterRecords() ?? base.CharacterRecords();

    private byte[]? Page(uint start)
    {
        if (_pages.TryGetValue(start, out var page)) return page;
        page = _source?.Read(start, PageSize)?.Data;
        if (page is not null) _pages.Add(start, page);
        return page;
    }

    /// <summary>前のフレームとの差だけを書き出す。</summary>
    public byte[] Encode(FramePages? previous)
    {
        var output = new MemoryStream();
        Span<byte> head = stackalloc byte[5];
        foreach (var (start, page) in _pages)
        {
            var old = previous?._pages.GetValueOrDefault(start);
            var kind = old is null ? Kind.Full : page.AsSpan().SequenceEqual(old) ? Kind.Same : Kind.Changed;
            BinaryPrimitives.WriteUInt32LittleEndian(head, start);
            head[4] = (byte)kind;
            output.Write(head);
            if (kind == Kind.Full) output.Write(page);
            else if (kind == Kind.Changed) output.Write(Delta.Xor(page, old!));
        }
        return output.ToArray();
    }

    /// <param name="names">記録に残してあるコマンドの名前。</param>
    /// <exception cref="InvalidDataException">壊れている。</exception>
    public static FramePages Decode(ReadOnlySpan<byte> data, FramePages? previous, Func<uint, uint, int, string[]> names)
    {
        var frame = new FramePages(null) { CommandNames = names };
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
        var x = MemoryMarshal.Cast<byte, Vector<byte>>(a.AsSpan());
        var y = MemoryMarshal.Cast<byte, Vector<byte>>(b.AsSpan());
        var r = MemoryMarshal.Cast<byte, Vector<byte>>(result.AsSpan());
        for (var i = 0; i < r.Length; i++) r[i] = x[i] ^ y[i];
        for (var i = r.Length * Vector<byte>.Count; i < a.Length; i++) result[i] = (byte)(a[i] ^ b[i]);
        return result;
    }
}
