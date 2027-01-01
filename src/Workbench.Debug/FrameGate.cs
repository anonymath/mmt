using System.ComponentModel;
using System.Runtime.InteropServices;
using static Workbench.Debug.WinMugenLayout;

namespace Workbench.Debug;

/// <summary>MUGENの中で起きた例外。</summary>
/// <param name="Target">不正なメモリ参照の時、読み書きしようとした場所。</param>
/// <param name="Final">MUGEN自身が処理できず、このあと終了する。</param>
public sealed record FaultInfo(uint Code, uint Address, uint? Target, bool IsWrite, bool Final);

/// <summary>1コマごとに見張りを呼び、戻るまでエンジンを待たせるもの。</summary>
internal interface IFrameGate
{
    bool WatchesScreen { get; set; }
    uint MainThread { get; }
    int CurrentTime { get; }
    void Restart();
    uint? Run(CancellationToken stop);
}

/// <summary>
/// フレームが切り替わるたびにMUGENを止め、処理が済むまで待たせる。
/// 試合時間が書き換わる瞬間をCPUのデータブレークポイントで捕まえる。この時点で前のフレームの処理はすべて終わっている。
/// MUGENのコードやデータは書き換えない。
/// </summary>
internal sealed class FrameGate(int pid, MemoryView memory) : IFrameGate
{
    /// <summary>引数は処理が終わったフレームの試合時間。戻るまでMUGENは止まっている。</summary>
    public required Action<int> FrameFinished { get; init; }

    /// <summary>不正なメモリ参照などの例外と、起きたスレッド。戻るまでMUGENは落ちた瞬間のまま止まっている。</summary>
    public required Action<FaultInfo, uint> Faulted { get; init; }

    /// <summary>一定時間フレームが進んでいない。引数はその長さ (ミリ秒)。MUGENは止めていない。</summary>
    public required Action<long> Idle { get; init; }

    /// <summary>MUGENが終わる直前。引数は終了コードとスレッド。</summary>
    public Action<uint, uint>? Exiting { get; init; }

    /// <summary>画面のデバッグ表示へ書く処理の先頭。</summary>
    public Action<uint>? Printing { get; init; }

    /// <summary>コントローラーを実行する処理の先頭。1フレームに何百回も止まる。</summary>
    public Action<uint>? Executing { get; init; }

    /// <summary>MUGENが次の1枚を窓に出すところ。窓にはまだ、前の1枚が出ている。WatchesScreen の間だけ呼ぶ。</summary>
    public Action? Presenting { get; init; }

    public bool WatchesScreen { get => _watchesScreen; set => _watchesScreen = value; }
    private volatile bool _watchesScreen;

    public uint MainThread { get; private set; }

    public int CurrentTime { get; private set; }

    /// <summary>外から時間を0に戻す時に呼ぶ。呼ばないと、次の試合の最初のフレームが、前の試合の時間で届く。MUGENが待っている間だけ使える。</summary>
    public void Restart() => CurrentTime = 0;

    private const uint Continue = 0x00010002, NotHandled = 0x80010001;
    private const int IdleMs = 500;
    private const uint ThreadAccess = 0x005A; // 停止、読取、設定、照会
    private readonly HashSet<uint> _threads = [];
    private uint _game, _armedThird;
    /// <summary>試合が進んでいない。</summary>
    private bool _isIdle = true;

    /// <summary>MUGENが終了するか stop まで続ける。戻り値は終了コード。切り離した場合は null。</summary>
    public uint? Run(CancellationToken stop)
    {
        if (!DebugActiveProcess(pid)) throw new Win32Exception();
        DebugSetProcessKillOnExit(false);
        var lastFrame = Environment.TickCount64;
        var lastIdle = 0L;
        try
        {
            var e = new DebugEvent();
            while (!stop.IsCancellationRequested)
            {
                if (_armedThird != Third) foreach (var t in _threads) Arm(t);
                var arrived = WaitForDebugEvent(ref e, 100);
                // 同じ処理をくり返して固まると合図が途切れないため、合図の有無によらず調べる。
                if (!arrived)
                {
                    CheckIdle();
                    continue;
                }
                var status = Continue;
                try
                {
                    switch (e.Code)
                    {
                        case 1:
                            status = OnException(e, ref lastFrame);
                            break;
                        case 2 or 3: // スレッド、プロセスの開始
                            _threads.Add(e.ThreadId);
                            if (e.Code == 3) { CloseHandle(e.Handle); MainThread = e.ThreadId; Retarget(); }
                            Arm(e.ThreadId);
                            break;
                        case 4:
                            _threads.Remove(e.ThreadId);
                            break;
                        case 5:
                            Exiting?.Invoke((uint)e.Handle, e.ThreadId);
                            return (uint)e.Handle;
                        case 6: // DLL読み込み
                            CloseHandle(e.Handle);
                            break;
                    }
                }
                finally
                {
                    ContinueDebugEvent(e.ProcessId, e.ThreadId, status);
                }
                CheckIdle();
            }
        }
        finally
        {
            Detach();
        }
        return null;

        void CheckIdle()
        {
            var now = Environment.TickCount64;
            if (now - lastFrame <= IdleMs || now - lastIdle < 100) return;
            _isIdle = true;
            Rearm();
            Idle(now - lastFrame);
            lastIdle = Environment.TickCount64;
        }
    }

    /// <summary>
    /// 監視が外れていたら設定し直す。起動した直後に接続すると、32ビット側の準備が終わる時に
    /// レジスタが初期値へ戻され、その後のフレームをすべて見落とす。
    /// </summary>
    private void Rearm()
    {
        if (memory.Pointer(GamePointer) != _game) Retarget();
        foreach (var t in _threads)
        {
            var isArmed = true;
            WithContext(t, DebugRegisters, context =>
            {
                isArmed = BitConverter.ToUInt32(context, 4) == TimeAddress && BitConverter.ToUInt32(context, 8) == memory.Physical(GamePointer) && BitConverter.ToUInt32(context, 16) == Third && (BitConverter.ToUInt32(context, 24) & 0xFFFF00FF) == Wanted;
                return false;
            });
            if (!isArmed) Arm(t);
        }
    }

    private uint OnException(in DebugEvent e, ref long lastFrame)
    {
        switch (e.ExceptionCode)
        {
            case 0x80000004 or 0x4000001E when (uint)e.ExceptionAddress == memory.Code.Print || (uint)e.ExceptionAddress == memory.Code.Execute:
                ((uint)e.ExceptionAddress == memory.Code.Print ? Printing : Executing)?.Invoke(e.ThreadId);
                Skip(e.ThreadId);
                return Continue;
            case 0x80000004 or 0x4000001E when (uint)e.ExceptionAddress == memory.Code.Present:
                Presenting?.Invoke();
                Skip(e.ThreadId);
                return Continue;
            case 0x80000004 or 0x4000001E: // 監視している場所への書き込み
                if (memory.Pointer(GamePointer) != _game)
                {
                    Retarget();
                    foreach (var t in _threads) Arm(t);
                    return Continue;
                }
                var now = ReadTime();
                if (now == CurrentTime) return Continue;
                var finished = CurrentTime;
                CurrentTime = now;
                lastFrame = Environment.TickCount64;
                _isIdle = false;
                FrameFinished(finished);
                return Continue;
            case 0x80000003 or 0x4000001F: // 接続時と、32ビット側の準備が終わった時の合図
                Rearm();
                return Continue;
            case 0x406D1388 or 0xE06D7363 or 0x40010006 or 0x4001000A: // スレッド名、C++例外、デバッグ文字列
                return NotHandled;
            default:
                Faulted(new FaultInfo(e.ExceptionCode, (uint)e.ExceptionAddress, e.ExceptionCode == 0xC0000005 ? (uint)e.Info1 : null, e.Info0 == 1, e.FirstChance == 0), e.ThreadId);
                return NotHandled;
        }
    }

    private void Retarget()
    {
        _game = memory.Pointer(GamePointer);
        CurrentTime = ReadTime();
    }

    private int ReadTime() => _game == 0 ? 0 : (int)memory.Pointer(_game + Game.Time);

    /// <summary>
    /// DR0に試合時間、DR1に試合データの場所を設定する。どちらも4バイトの書き込みを監視。
    /// 使う時だけ、DR2とDR3で処理の先頭の実行を監視する。
    /// </summary>
    private void Arm(uint thread) => SetRegisters(thread, TimeAddress, memory.Physical(GamePointer), _armedThird = Third, Wanted);

    /// <summary>DR3は1つしかない。両方を頼まれた時は、試合中だけコントローラーの方を見る。使わない時は0。</summary>
    private uint Third => WatchesScreen && (Executing is null || _isIdle) ? memory.Code.Present : Executing is null ? 0 : memory.Code.Execute;

    private const uint DebugRegisters = 0x00010010;
    private uint TimeAddress => _game == 0 ? 0 : memory.Physical(_game + Game.Time);
    private uint Wanted => (_game == 0 ? 0x00D00004u : 0x00DD0005u) | (Printing is null ? 0 : 0x10u) | (Third == 0 ? 0 : 0x40u);

    private void SetRegisters(uint thread, uint dr0, uint dr1, uint dr3, uint dr7) => WithContext(thread, DebugRegisters, context =>
    {
        BitConverter.TryWriteBytes(context.AsSpan(4), dr0);
        BitConverter.TryWriteBytes(context.AsSpan(8), dr1);
        BitConverter.TryWriteBytes(context.AsSpan(12), memory.Code.Print);
        BitConverter.TryWriteBytes(context.AsSpan(16), dr3);
        BitConverter.TryWriteBytes(context.AsSpan(20), 0u);
        BitConverter.TryWriteBytes(context.AsSpan(24), dr7);
        return true;
    });

    /// <summary>同じ命令で止まり続けないよう、次の1命令だけ実行の監視を無視させる。</summary>
    private static void Skip(uint thread) => WithContext(thread, 0x00010001, context =>
    {
        BitConverter.TryWriteBytes(context.AsSpan(192), BitConverter.ToUInt32(context, 192) | 0x10000);
        return true;
    });

    public static uint StackPointer(uint thread)
    {
        uint esp = 0;
        WithContext(thread, 0x00010001, context =>
        {
            esp = BitConverter.ToUInt32(context, 196);
            return false;
        });
        return esp;
    }

    /// <summary>破棄するまでスレッドを止めておく。</summary>
    public static IDisposable Suspend(uint thread) => new Suspension(thread);

    /// <param name="edit">真を返すと、書き換えた内容を戻す。</param>
    private static void WithContext(uint thread, uint parts, Func<byte[], bool> edit)
    {
        var handle = OpenThread(ThreadAccess, false, thread);
        if (handle == 0) return;
        SuspendThread(handle);
        var context = new byte[716]; // 32ビット側の状態
        BitConverter.TryWriteBytes(context, parts);
        if (Wow64GetThreadContext(handle, context) && edit(context)) Wow64SetThreadContext(handle, context);
        ResumeThread(handle);
        CloseHandle(handle);
    }

    private sealed class Suspension : IDisposable
    {
        private readonly nint _handle;

        public Suspension(uint thread)
        {
            _handle = OpenThread(ThreadAccess, false, thread);
            if (_handle != 0) SuspendThread(_handle);
        }

        public void Dispose()
        {
            if (_handle == 0) return;
            ResumeThread(_handle);
            CloseHandle(_handle);
        }
    }

    /// <summary>監視を残したまま離れるとMUGENが落ちるため、先に全スレッドから消し、届いていた合図も片付ける。</summary>
    private void Detach()
    {
        foreach (var t in _threads) SetRegisters(t, 0, 0, 0, 0);
        var e = new DebugEvent();
        while (WaitForDebugEvent(ref e, 20))
        {
            if (e.Code is 3 or 6) CloseHandle(e.Handle);
            if (e.Code == 2) SetRegisters(e.ThreadId, 0, 0, 0, 0);
            var ours = e.Code != 1 || e.ExceptionCode is 0x80000003 or 0x80000004 or 0x4000001E or 0x4000001F;
            ContinueDebugEvent(e.ProcessId, e.ThreadId, ours ? Continue : NotHandled);
        }
        DebugActiveProcessStop(pid);
    }

    [StructLayout(LayoutKind.Explicit, Size = 176)]
    private struct DebugEvent
    {
        [FieldOffset(0)] public uint Code;
        [FieldOffset(4)] public uint ProcessId;
        [FieldOffset(8)] public uint ThreadId;
        [FieldOffset(16)] public nint Handle;
        [FieldOffset(16)] public uint ExceptionCode;
        [FieldOffset(32)] public ulong ExceptionAddress;
        [FieldOffset(48)] public ulong Info0;
        [FieldOffset(56)] public ulong Info1;
        [FieldOffset(168)] public uint FirstChance;
    }

    [DllImport("kernel32", SetLastError = true)] private static extern bool DebugActiveProcess(int pid);
    [DllImport("kernel32")] private static extern bool DebugActiveProcessStop(int pid);
    [DllImport("kernel32")] private static extern bool DebugSetProcessKillOnExit(bool kill);
    [DllImport("kernel32")] private static extern bool WaitForDebugEvent(ref DebugEvent e, uint ms);
    [DllImport("kernel32")] private static extern bool ContinueDebugEvent(uint pid, uint thread, uint status);
    [DllImport("kernel32")] private static extern nint OpenThread(uint access, bool inherit, uint thread);
    [DllImport("kernel32")] private static extern uint SuspendThread(nint thread);
    [DllImport("kernel32")] private static extern uint ResumeThread(nint thread);
    [DllImport("kernel32")] private static extern bool Wow64GetThreadContext(nint thread, byte[] context);
    [DllImport("kernel32")] private static extern bool Wow64SetThreadContext(nint thread, byte[] context);
    [DllImport("kernel32")] private static extern bool CloseHandle(nint handle);
}
