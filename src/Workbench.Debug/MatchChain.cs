using System.Runtime.InteropServices;
using static Workbench.Debug.WinMugenLayout;

namespace Workbench.Debug;

/// <summary>
/// 引数で始めたMUGENは、試合が終わると自分で終わる。その手前で待たせ、次の試合の引数を渡して、起動し直さずに続けさせる。
/// 引数の読み取りとキャラの登録は、MUGEN自身の処理をもう一度通す (m0/tools/try_again.py)。
/// </summary>
public class MatchChain
{
    /// <summary>こちらの処理を置く場所の中の位置。</summary>
    private const int State = 0, Order = 4, Count = 8, Code = 0x20, Table = 0x100, Text = 0x200, Size = 0x2000;

    /// <summary>この回数 (10ミリ秒ずつ) 待っても次が来なければ、MMTが落ちたとみなして、普通に終わらせる。</summary>
    private const int Patience = 6000;

    private readonly nint _process;
    private readonly uint _at;

    protected MatchChain(nint process, uint at) => (_process, _at) = (process, at);

    /// <returns>見覚えのない中身なら、何も変えずに null。</returns>
    internal static MatchChain? Place(nint process)
    {
        var found = new byte[5];
        if (!ReadProcessMemory(process, (nint)Quick.Leave, found, 5, out _) || !found.AsSpan().SequenceEqual((byte[])[0x68, .. BitConverter.GetBytes(Quick.LeaveText)])) return null;
        if (VirtualAllocEx(process, 0, Size, 0x3000, 0x40) is not (> 0 and <= int.MaxValue and var place)) return null;
        var at = (uint)place;
        var chain = new MatchChain(process, at);
        return chain.Write(at + Code, Build(at)) && chain.Write(Quick.Leave, [0xE9, .. BitConverter.GetBytes(at + Code - Quick.Leave - 5)]) ? chain : null;
    }

    /// <summary>試合が終わって、次を待っている。</summary>
    public virtual bool IsWaiting => Read(_at + State) == 1;

    /// <summary>あと1試合分のキャラを登録できるか。登録は起動してから増え続け、上限はキャラセレクトの升の数で決まる。</summary>
    public virtual bool HasRoom => Read(GamePointer) is > 0 and var game && Read(game + Game.CharacterCount) + 4 <= Read(game + Game.CharacterRoom);

    /// <summary>次の試合を始めさせる。</summary>
    public virtual bool Next(MatchSetup setup)
    {
        // 読み込み中を、前の試合のまま止まっていると見間違えないように。
        if (Read(GamePointer) is > 0 and var game) Write(game + Game.Time, new byte[4]);
        List<string> arguments = ["mugen", .. MugenInstall.Arguments(setup)];
        List<byte> table = [], text = [];
        foreach (var argument in arguments)
        {
            table.AddRange(BitConverter.GetBytes(_at + Text + (uint)text.Count));
            text.AddRange([.. EngineText.Ansi.GetBytes(argument), 0]);
        }
        return table.Count <= Text - Table && text.Count <= Size - Text
            && Write(_at + Table, [.. table]) && Write(_at + Text, [.. text]) && Write(_at + Count, BitConverter.GetBytes(arguments.Count)) && Write(_at + State, new byte[4]) && Write(_at + Order, [1, 0, 0, 0]);
    }

    private static byte[] Build(uint at)
    {
        List<byte> code = [];
        void Add(params byte[] bytes) => code.AddRange(bytes);
        void Value(uint value) => code.AddRange(BitConverter.GetBytes(value));
        void Far(byte kind, uint to) { Add(kind); Value(to - (at + Code + (uint)code.Count + 4)); }

        Add(0xBE); Value(Patience);                                     // mov esi, 待つ回数
        Add(0xC7, 0x05); Value(at + State); Value(1);                   // 状態 = 待っている
        var loop = code.Count;
        Add(0x6A, 10, 0xFF, 0x15); Value(Quick.SleepImport);            // Sleep(10)
        Add(0x83, 0x3D); Value(at + Order); Add(0);                     // cmp [命令], 0
        Add(0x75, 13);                                                  // jne 次へ
        Add(0x4E, 0x75, (byte)(loop - (code.Count + 3)));               // dec esi / jne loop
        Add(0x68); Value(Quick.LeaveText); Far(0xE9, Quick.Leave + 5);  // 元の処理に戻って終わる
        // 次へ:
        Add(0x31, 0xC0, 0xA3); Value(at + Order); Add(0xA3); Value(at + State);
        Add(0x83, 0xC4, 8);                                             // 元の処理が後でまとめて捨てる2つの引数
        Add(0x68); Value(at + Table); Add(0xFF, 0x35); Value(at + Count);
        Add(0x8D, 0x94, 0x24); Value(Quick.Options + 8); Add(0x52);     // lea edx,[esp+...] / push edx
        Far(0xE8, Quick.ReadArguments);
        Add(0x83, 0xC4, 12);
        // 起動の時だけ写される、色・AI・体力・パワーの指定。
        Add(0x8D, 0xB4, 0x24); Value(Quick.Options + Quick.Players);    // lea esi,[esp+...]
        Add(0x8B, 0x3D); Value(GamePointer); Add(0x81, 0xC7); Value(Game.PlayerOptions);
        Add(0xB9); Value(16); Add(0xF3, 0xA5);                          // rep movsd
        Add(0x31, 0xDB, 0xBE); Value(1);                                // ebx = 0、esi = 1
        Far(0xE9, Quick.Begin);
        return [.. code];
    }

    private uint Read(uint address)
    {
        var data = new byte[4];
        return ReadProcessMemory(_process, (nint)address, data, 4, out _) ? BitConverter.ToUInt32(data) : 0;
    }

    private bool Write(uint address, byte[] data) => WriteProcessMemory(_process, (nint)address, data, data.Length, out _);

    [DllImport("kernel32")] private static extern nint VirtualAllocEx(nint process, nint address, nint size, uint kind, uint access);
    [DllImport("kernel32")] private static extern bool ReadProcessMemory(nint process, nint address, byte[] buffer, nint size, out nint read);
    [DllImport("kernel32")] private static extern bool WriteProcessMemory(nint process, nint address, byte[] buffer, nint size, out nint written);
}
