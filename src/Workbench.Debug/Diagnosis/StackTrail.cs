using System.Buffers.Binary;
using System.Text;
using System.Text.RegularExpressions;
using static Workbench.Debug.WinMugenLayout;

namespace Workbench.Debug;

/// <summary>MUGENが実行していたコントローラー。</summary>
/// <param name="State">書かれているステートの番号。-1 -2 -3 もある。</param>
/// <param name="Index">そのステートの中で、書かれた順に何番目か (0から)。</param>
/// <param name="IsBorrowed">相手のステートを実行していた。書かれているのは相手のファイル。</param>
/// <param name="IsCondition">トリガーを調べている途中だった。</param>
public sealed record TrailSite(uint Entity, int State, int Index, bool IsBorrowed, bool IsCondition);

/// <summary>
/// スタックに残った関数の戻り先から、実行中のコントローラーを割り出す。
/// ステートを実行する関数と、その中で条件の判定・実行へ進む関数は、戻り先どうしの間隔が決まっている。
/// 両方がその間隔で並ぶ場所だけを使うので、古い残りかすを取り違えない。
/// </summary>
internal sealed class StackTrail
{
    private const int MaxStack = 0x40000;
    private readonly MemoryView _memory, _raw;
    private readonly EngineCode _code;
    private readonly HashSet<uint> _toRunState = [], _toTest = [], _toExecute = [];

    public StackTrail(MemoryView memory)
    {
        (_memory, _raw, _code) = (memory, memory.Raw, memory.Code);
        if (_raw.Read(_code.Start, _code.Size) is not { } code) return;
        for (var i = 0; i < _code.Size - 5; i++)
        {
            if (code.U8(i) != 0xE8) continue; // 関数の呼び出し
            var next = _code.Start + (uint)i + 5;
            var to = next + code.U32(i + 1);
            if (to == _code.RunSpecialStates) _toRunState.Add(next);
            else if (to == _code.TestTriggers) _toTest.Add(next);
            else if (to == _code.Execute) _toExecute.Add(next);
        }
    }

    public uint[] Words(uint esp, int limit = MaxStack)
    {
        var words = new List<uint>();
        for (var a = esp; words.Count * 4 < limit;)
        {
            var n = (int)(0x1000 - (a & 0xFFF));
            if (_raw.Read(a, n) is not { } b) break;
            for (var i = 0; i + 4 <= n; i += 4) words.Add(b.U32(i));
            a += (uint)n;
        }
        return [.. words];
    }

    /// <summary>足跡の1か所。同じ場所で起きた2回目からを見分ける印にも使う。</summary>
    internal readonly record struct Step(uint Return, uint Entity, int State, uint Argument);

    public IEnumerable<(Step Step, int At, int Outer)> Steps(uint[] w)
    {
        for (var i = 0; i < w.Length - 18; i++)
        {
            var test = _toTest.Contains(w[i]);
            if (!test && !_toExecute.Contains(w[i])) continue;
            for (var o = i + 12; o <= i + 14; o++) // 積まれたままの引数の数で、間隔が変わる
            {
                var special = w[i] >= _code.RunSpecialStates && w[i] < _code.RunSpecialStatesEnd && _toRunState.Contains(w[o]);
                if (!special && !_code.AfterRunCurrentState.Contains(w[o])) continue;
                var entity = w[o + 1];
                // 1.1 は、今のステートを実行する間、ここを「実行済みの印」の位置 (実体の中、コントローラーごとに1バイト) に書き換える。
                if (!special && _code.DoneMarks != 0) entity = Array.Find(w[Math.Max(0, i - 80)..o], a => w[o + 1] - a - _code.DoneMarks < 512);
                if (_memory.Read(entity + Entity.StateNo, 4) is not { } state) continue;
                yield return (new Step(w[i], entity, special ? (int)w[o + 2] : state.I32(0), w[i + 2]), i, o);
            }
        }
    }

    public TrailSite? Find(uint[] w)
    {
        foreach (var (step, at, outer) in Steps(w))
            if (Resolve(step, w, at, outer) is { } site) return site;
        return null;
    }

    /// <summary>引数の場所は上書きされることがあるため、近くに保存されたレジスタも見る。</summary>
    public TrailSite? Resolve(Step step, uint[] w, int at, int outer) => Controller(step.Entity, step.State, w[Math.Max(0, at - 80)..outer].Prepend(step.Argument), _toTest.Contains(step.Return));

    /// <summary>引数の場所が上書きされずに残っていて、Step だけで場所を見分けられるか。</summary>
    public bool IsExact(Step step) => Controller(step.Entity, step.State, [step.Argument], _toTest.Contains(step.Return)) is not null;

    /// <summary>精密モードで控えた、実行の直前のスタックから。先頭が戻り先、次が実体、その次がコントローラー。</summary>
    public TrailSite? FromExecute(uint[] w)
    {
        if (w.Length < 8 || _memory.Read(w[1] + Entity.StateNo, 4) is not { } current) return null;
        var state = current.I32(0);
        if (w[0] >= _code.RunSpecialStates && w[0] < _code.RunSpecialStatesEnd)
            for (var i = 0; i < w.Length - 2; i++)
                if (_toRunState.Contains(w[i]) && w[i + 1] == w[1]) { state = (int)w[i + 2]; break; }
        return Controller(w[1], state, [w[2]], false);
    }

    private TrailSite? Controller(uint entity, int state, IEnumerable<uint> near, bool test)
    {
        var candidates = near.Where(a => a > 0x10000).Distinct().ToArray();
        for (var own = 0; own < 2; own++) // 自分のステート表と、借りている相手のステート表
        {
            var table = _memory.Pointer(entity + Entity.StateTable + (uint)own * 4);
            if (table == 0 || _memory.Read(_memory.Pointer(table), Pool.Size) is not { } pool) continue;
            int step = pool.I32(4), capacity = pool.I32(Pool.Capacity);
            if (capacity is <= 0 or >= 100_000 || step is <= 0 or >= 0x1000 || _memory.Read(pool.U32(Pool.Index), capacity * Pool.EntrySize) is not { } index) continue;
            for (var k = 0; k < capacity; k++)
            {
                if (index.I32(k * Pool.EntrySize) == 0 || index.I32(k * Pool.EntrySize + 8) != state) continue;
                if (_memory.Read(_memory.Pointer(pool.U32(Pool.Items) + (uint)(step * index.I32(k * Pool.EntrySize + 4))), Pool.Size) is not { } list) continue;
                int size = list.I32(4), count = list.I32(Pool.Capacity);
                var first = list.U32(Pool.Items);
                if (size is <= 0 or >= 0x1000 || count is <= 0 or > 100_000) continue;
                var triggers = new Dictionary<uint, int>();
                if (test && _memory.Read(first, size * Math.Min(count, 600)) is { } items)
                    for (var j = Math.Min(count, 600) - 1; j >= 0; j--) triggers[items.U32(j * size + _code.TriggerAt)] = j;
                foreach (var a in candidates)
                {
                    int n;
                    if (a >= first && (a - first) % size == 0 && (a - first) / size < count) n = (int)((a - first) / size);
                    else if (!triggers.TryGetValue(a, out n)) continue;
                    return new TrailSite(entity, state, n, own == 1, test);
                }
            }
        }
        return null;
    }

    /// <summary>読み込み中に落ちた時の手がかり。スタックと、そこから指された場所の文字列を、近い順に返す。</summary>
    public List<string> Strings(uint[] w)
    {
        var raw = new byte[w.Length * 4];
        for (var i = 0; i < w.Length; i++) BinaryPrimitives.WriteUInt32LittleEndian(raw.AsSpan(i * 4), w[i]);
        var found = new List<(int At, string Text)>();
        for (int i = 0, start = 0; i <= raw.Length; i++)
        {
            if (i < raw.Length && IsText(raw[i])) continue;
            if (i - start >= 4) found.Add((start, Encoding.Latin1.GetString(raw, start, i - start)));
            start = i + 1;
        }
        for (var i = 0; i < Math.Min(w.Length, 14000); i++)
        {
            if (w[i] <= 0x10000 || _raw.Read(w[i], 200) is not { } b) continue;
            var n = 0;
            while (n < 200 && IsText(b.U8(n))) n++;
            if (n >= 4) found.Add((i * 4, Encoding.Latin1.GetString(b.Bytes(0, n))));
        }
        var ansi = EngineText.Ansi;
        return [.. found.OrderBy(f => f.At).ThenBy(f => f.Text, StringComparer.Ordinal).Select(f => ansi.GetString(Encoding.Latin1.GetBytes(f.Text))).Distinct()];
    }

    private static bool IsText(byte b) => b is >= 0x20 and <= 0x7E or >= 0x80 and <= 0xFC;
}

/// <summary>MUGENが画面に出す警告を、呼び出しの引数から文にする。</summary>
internal sealed partial class WarningText(MemoryView memory)
{
    private readonly Dictionary<uint, string> _formats = [];

    /// <summary>警告でなければ null。</summary>
    public string? Format(uint address)
    {
        if (!_formats.TryGetValue(address, out var format)) _formats[address] = format = Text(address);
        return format.Contains("arning") ? format : null;
    }

    /// <summary>行番号の付いた警告は、中身の文がいつも同じ場所に作られる。文で見分ける。</summary>
    public uint Detail(string format, uint[] w) => format.Contains("(line") ? (uint)Text(w[8]).GetHashCode() : w[7];

    /// <param name="w">関数の先頭でのスタック。戻り先、表示先、書式、値の順。</param>
    public string Fill(string format, uint[] w)
    {
        var next = 3;
        return Placeholder().Replace(format, m =>
        {
            if (m.Value == "%%") return "%";
            if (next >= w.Length) return "";
            switch (m.Value[^1])
            {
                case 's': return Text(w[next++]);
                case 'f':
                    var value = BitConverter.Int64BitsToDouble((long)w[next] | (long)w[Math.Min(next + 1, w.Length - 1)] << 32);
                    next += 2;
                    return value.ToString("0.######", System.Globalization.CultureInfo.InvariantCulture);
                default: return $"{(int)w[next++]}";
            }
        }).Trim();
    }

    private string Text(uint address)
    {
        for (var size = 512; size >= 32; size /= 2)
        {
            if (memory.Raw.Read(address, size) is not { } b) continue;
            var end = b.Bytes(0, size).IndexOf((byte)0);
            return EngineText.Ansi.GetString(b.Bytes(0, end < 0 ? size : end));
        }
        return "";
    }

    [GeneratedRegex(@"%[-+ #0-9.]*[isfduxc%]")] private static partial Regex Placeholder();
}
