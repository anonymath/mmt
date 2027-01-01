using System.Buffers.Binary;
using System.ComponentModel;
using System.Runtime.InteropServices;

namespace Workbench.Debug;

/// <summary>MUGENのアドレスで読めるもの。実行中のプロセスか、記録した1フレーム。</summary>
internal abstract class MemoryView
{
    /// <summary>読めない場所なら null。試合の切り替わりで普通に起こる。</summary>
    public abstract Block? Read(uint address, int size);

    /// <summary>用意した入れ物に読む。読めなければ偽で、中身は決まらない。</summary>
    public virtual bool Read(uint address, byte[] buffer)
    {
        if (Read(address, buffer.Length) is not { } read) return false;
        read.Data.CopyTo(buffer, 0);
        return true;
    }

    /// <summary>キャラの住所、コマンドの表の住所、件数から、書かれた順の名前。わからなければ空。</summary>
    public Func<uint, uint, int, string[]> CommandNames { get; init; } = (_, _, _) => [];

    /// <summary>位置や間合いが、WinMUGENの320ドット幅ではなく、MUGENの中の座標で入っている版。</summary>
    public virtual bool IsWide => false;

    /// <summary>メモリを読むのではなく、エンジンの中のLuaから値を受け取っている (IKEMEN)。</summary>
    public virtual bool IsScripted => false;

    /// <summary>WinMUGENでなければ、記録に残すエンジンの名前。</summary>
    public virtual string? EngineName => null;

    public virtual EngineCode Code => WinMugenLayout.Code;

    /// <summary>並びを直す前のメモリ。記録にはこちらを残す。</summary>
    public virtual MemoryView Raw => this;

    /// <summary>ほかのメモリを、これと同じ版として読む。</summary>
    public virtual MemoryView Over(MemoryView other) => other;

    /// <summary>MUGENの中での本当の住所。わからない場所は0。</summary>
    public virtual uint Physical(uint address) => address;

    protected virtual int RecordSize => WinMugenLayout.CharacterCache.Size;

    public uint Pointer(uint address) => Read(address, 4)?.U32(0) ?? 0;

    /// <summary>使用中のキャラの記録の住所。表は select.def に登録した数だけ並び、使用中のものは離れていることがある。</summary>
    public virtual uint[] CharacterRecords()
    {
        if (CharacterTable() is not { } pool) return [];
        var (capacity, count) = (Math.Clamp(pool.I32(4), 0, 100_000), pool.I32(8));
        List<uint> found = [];
        for (var i = 0; i < capacity && found.Count < count; i++)
        {
            var at = pool.U32(0) + (uint)(i * RecordSize);
            if (IsUsed(at)) found.Add(at);
        }
        return [.. found];
    }

    /// <summary>表の住所、並んでいる数、使用中の数。</summary>
    protected Block? CharacterTable() => Read(Pointer(WinMugenLayout.GamePointer) + WinMugenLayout.Game.CharacterCache, 12);
    protected bool IsUsed(uint record) => Read(record, 4)?.I32(0) is not (null or 0);
}

/// <summary>他プロセスの読み取り専用メモリ。書き込み権限は要求しない。</summary>
internal sealed class ProcessMemory : MemoryView, IDisposable
{
    private const uint VmRead = 0x0010, QueryLimited = 0x1000;
    private readonly nint _handle;
    private volatile bool _closed;

    /// <param name="engineFolder">コマンドの名前を引くための、MUGENのフォルダー。</param>
    public ProcessMemory(int pid, string? engineFolder = null)
    {
        if (engineFolder is not null) CommandNames = new CommandNames(this, engineFolder).Of;
        _handle = OpenProcess(VmRead | QueryLimited, false, pid);
        if (_handle == 0) throw new Win32Exception();
    }

    public override Block? Read(uint address, int size)
    {
        if (address < 0x10000 || _closed) return null;
        var buffer = new byte[size];
        return Read(address, buffer) ? new Block(buffer) : null;
    }

    public override bool Read(uint address, byte[] buffer)
        => address >= 0x10000 && !_closed && ReadProcessMemory(_handle, (nint)address, buffer, buffer.Length, out var read) && read == buffer.Length;

    private volatile Tuple<uint, uint[]>? _records;

    /// <summary>毎フレーム呼ばれるので、読み込んだキャラが変わるまでは、前に見つけた場所を使う。</summary>
    public override uint[] CharacterRecords()
    {
        if (CharacterTable() is not { } pool) return [];
        if (_records is { } known && known.Item1 == pool.U32(0) && known.Item2.Length == pool.I32(8) && known.Item2.All(IsUsed)) return known.Item2;
        var found = base.CharacterRecords();
        _records = new(pool.U32(0), found);
        return found;
    }

    /// <summary>表示中の値があとから表を読みに来ることがあるので、閉じたことを覚えておく。</summary>
    public void Dispose()
    {
        if (_closed) return;
        _closed = true;
        CloseHandle(_handle);
    }

    [DllImport("kernel32", SetLastError = true)]
    private static extern nint OpenProcess(uint access, bool inherit, int pid);

    [DllImport("kernel32", SetLastError = true)]
    private static extern bool ReadProcessMemory(nint process, nint address, byte[] buffer, nint size, out nint read);

    [DllImport("kernel32")]
    private static extern bool CloseHandle(nint handle);
}

/// <summary>読み取ったひとかたまり。</summary>
internal readonly struct Block(byte[] data)
{
    public byte[] Data => data;
    public int I32(int at) => BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(at));
    public uint U32(int at) => BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(at));
    public float F32(int at) => BinaryPrimitives.ReadSingleLittleEndian(data.AsSpan(at));
    public byte U8(int at) => data[at];

    /// <param name="at">負なら、小数として書く。</param>
    public void Put(int at, double value)
    {
        if (at < 0) BinaryPrimitives.WriteSingleLittleEndian(data.AsSpan(-at), (float)value);
        else BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(at), (int)Math.Clamp(value, int.MinValue, int.MaxValue));
    }

    public ReadOnlySpan<byte> Bytes(int at, int length) => data.AsSpan(at, length);
    public T[] Array<T>(int at, int count) where T : unmanaged
        => MemoryMarshal.Cast<byte, T>(data.AsSpan(at, count * 4)).ToArray();
}
