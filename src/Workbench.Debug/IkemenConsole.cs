using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace Workbench.Debug;

/// <summary>
/// IKEMENのデバッグ表示に出る行。試合中の警告はここにしか残らず、Luaからは読めないので、本体のメモリから読む。
/// 置き場所は版ごとに違う。はじめに目印の1行だけを書かせ、それを指している所を探す。
/// </summary>
/// <param name="process">値を読む間は、返事を待って止まっているので、途中で変わらない。</param>
internal sealed class IkemenConsole(Process process)
{
    private const int MaxLines = 1000, MaxText = 2000;
    private nint _at;
    private long _last;

    /// <summary>表示にある行が、目印だけの時に呼ぶ。</summary>
    /// <returns>見つからなければ偽。その時は、あとの Read が何も返さない。</returns>
    public bool Find(string mark)
    {
        // 書き込める区画だけを見る。
        if (process.MainModule is not { } module || Bytes(module.BaseAddress, 0x1000) is not { } head) return false;
        var pe = BitConverter.ToInt32(head, 0x3C);
        var sections = pe + 24 + BitConverter.ToUInt16(head, pe + 20);
        for (var i = 0; i < BitConverter.ToUInt16(head, pe + 6); i++)
        {
            var section = sections + i * 40;
            if (section + 40 > head.Length) break;
            if ((BitConverter.ToUInt32(head, section + 36) & 0x80000000) == 0) continue;
            var start = module.BaseAddress + BitConverter.ToInt32(head, section + 12);
            if (Bytes(start, BitConverter.ToInt32(head, section + 8)) is not { } data) continue;
            var words = MemoryMarshal.Cast<byte, long>(data);
            // Goの一覧は、場所、数、置ける数の順に並ぶ。
            for (var w = 0; w + 2 < words.Length; w++)
                if (words[w + 1] == 1 && words[w + 2] == 1 && words[w] > 0x10000 && Lines((nint)words[w], 1) is [var only] && only.Size == mark.Length && Text(only) == mark)
                {
                    _at = start + w * 8;
                    return true;
                }
        }
        return false;
    }

    /// <summary>前に読んだ時より後に出た行。</summary>
    public IEnumerable<string> Read()
    {
        if (_at == 0 || Bytes(_at, 16) is not { } list || BitConverter.ToInt64(list, 8) is var count && count is <= 0 or > MaxLines) { _last = 0; return []; }
        if (Lines((nint)BitConverter.ToInt64(list), (int)count) is not { } lines || lines[^1].At == _last) return [];
        var known = Array.FindIndex(lines, l => l.At == _last);
        _last = lines[^1].At;
        return lines[(known + 1)..].Select(Text).OfType<string>();
    }

    private (long At, long Size)[]? Lines(nint at, int count) => Bytes(at, count * 16) is { } data ? [.. Enumerable.Range(0, count).Select(i => (BitConverter.ToInt64(data, i * 16), BitConverter.ToInt64(data, i * 16 + 8)))] : null;
    private string? Text((long At, long Size) line) => line.Size is > 0 and <= MaxText && Bytes((nint)line.At, (int)line.Size) is { } data ? Encoding.UTF8.GetString(data) : null;

    private byte[]? Bytes(nint at, int size)
    {
        var data = new byte[size];
        return ReadProcessMemory(process.Handle, at, data, size, out var read) && read == size ? data : null;
    }

    [DllImport("kernel32")] private static extern bool ReadProcessMemory(nint process, nint address, byte[] buffer, nint size, out nint read);
}
