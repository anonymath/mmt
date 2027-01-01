using System.ComponentModel;
using System.Runtime.InteropServices;
using static Workbench.Debug.WinMugenLayout;

namespace Workbench.Debug;

/// <summary>試合の進み方と、MUGENに重ねて出す表示の状態。</summary>
/// <param name="DebugAllowed">mugen.cfg でデバッグ表示が許されているか。</param>
public sealed record ControlState(bool Paused, bool Fast, bool DebugText, bool DebugAllowed, bool Boxes);

/// <summary>
/// MUGENの Pause、ScrollLock、Ctrl+D、Ctrl+C、Ctrl+S と同じことを、キーを使わずに行う。
/// 書き換えるのは、それらのキーでMUGEN自身が切り替える値、制限時間だけ。書き込みの権限は、最初に使う時まで求めない。
/// </summary>
public class MugenControl : IDisposable
{
    private readonly int _pid;
    private readonly Lock _lock = new();
    private nint _handle;
    private bool _disposed;
    private Timer? _pace;

    private protected readonly MemoryView _memory;

    internal MugenControl(int pid, MemoryView memory) => (_pid, _memory) = (pid, memory);

    /// <summary>一定の間隔で1フレームずつ進めている間。MUGENから見ると止まっている。</summary>
    public bool IsPacing { get { lock (_lock) return _pace is not null; } }

    public void Pause()
    {
        // 止めた後に、間隔で送った1フレームが遅れて届かないよう、同じロックの中で両方を行う。
        lock (_lock) { StopPace(); Use(_ => { WriteByte(StepOnce, 0); WriteByte(Paused, 1); }); }
    }

    /// <summary>今まさに止まっているか。遅い速度で進めている間は、止まっていない。</summary>
    public virtual bool IsPaused()
    {
        lock (_lock)
        {
            var paused = new byte[1];
            if (_pace is null) Use(_ => ReadProcessMemory(_handle, (nint)_memory.Physical(Paused), paused, 1, out var _));
            return paused[0] != 0;
        }
    }

    /// <param name="interval">1フレームごとの間隔 (ミリ秒)。0なら等速。</param>
    public void Run(int interval)
    {
        lock (_lock)
        {
            StopPace();
            if (interval == 0) { Use(_ => { WriteByte(StepOnce, 0); WriteByte(Paused, 0); }); return; }
            StepNow(); // 書き込めない時は、ここで呼び出し元に知らせる。
            if (!_disposed) _pace = new Timer(_ => { lock (_lock) if (_pace is not null) StepNow(); }, null, interval, interval);
        }
    }

    /// <summary>1フレームだけ進めて止める。止まっていなければ、次のフレームの終わりで止まる。</summary>
    public void Step()
    {
        lock (_lock) { StopPace(); StepNow(); }
    }

    private void StopPace()
    {
        _pace?.Dispose();
        _pace = null;
    }

    protected virtual void StepNow() => Use(_ =>
    {
        // 2つの値を同時に変えないと、止まらずに走り続けることがある。
        NtSuspendProcess(_handle);
        try { WriteByte(StepOnce, 1); WriteByte(Paused, 0); }
        finally { NtResumeProcess(_handle); }
    });

    /// <summary>今のラウンドの残り時間。クイックVSの引数では決められないので、始まった時に書く。</summary>
    public void SetRoundTime(MatchSetup setup) { if (setup.Ticks is { } ticks) Use(game => WriteInt(game + Game.RoundTimeLeft, ticks)); }

    /// <summary>引数で始めると、いつもVS MODEになる。全員がAIなら、WATCHを選んだ時と同じにする。</summary>
    public void SetKind(MatchSetup setup) => Use(game => { WriteInt(game + Game.Kind, setup.IsWatch ? 2 : 0); WriteInt(game + Game.MenuItem, setup.IsWatch ? 8 : 1); });

    /// <summary>引数で始めたMUGENを、試合が終わっても終わらせずに待たせる。</summary>
    public virtual MatchChain? Chain()
    {
        if (_memory.EngineName is not null) return null;
        MatchChain? chain = null;
        Use(_ => chain = MatchChain.Place(_handle));
        return chain;
    }

    public void SetFast(bool on) => Use(game =>
    {
        WriteInt(game + Game.Fast, on ? 1 : 0);
        // 1.1b1 は、進みすぎた分だけ止まって待つ。数を0にすると、時計に合わせ直す。
        if (!on && _memory.IsWide) Write(Mugen11View.PaceFrames, new byte[8]);
    });

    /// <summary>1.1b1 の 1 は細い枠だけで、縮めた窓では見えない。2 の塗りを使う。</summary>
    public void SetBoxes(bool on) => Use(game => WriteInt(game + Game.Boxes, !on ? 0 : _memory.IsWide ? 2 : 1));

    /// <param name="slot">文字を出す相手の Slot。</param>
    public void SetDebugText(bool on, int slot) => Use(game =>
    {
        // 相手の番号は1から数える。0は「出していない」。
        WriteInt(game + Game.DebugTarget, on ? slot + 1 : 0);
        WriteInt(game + Game.DebugText, on ? 1 : 0);
    });

    /// <summary>試合中でなければ何もしない。</summary>
    protected virtual void Use(Action<uint> action)
    {
        lock (_lock)
        {
            if (_disposed) return;
            if (_handle == 0)
            {
                _handle = OpenProcess(0x0008 | 0x0010 | 0x0020 | 0x0800 /* 操作、読取、書込、停止 */, false, _pid);
                if (_handle == 0) throw new Win32Exception();
            }
            var pointer = new byte[4];
            if (!ReadProcessMemory(_handle, (nint)_memory.Physical(GamePointer), pointer, 4, out _) || BitConverter.ToUInt32(pointer) is not (> 0 and var game)) return;
            action(game);
        }
    }

    private void WriteByte(uint address, byte value) => Write(_memory.Physical(address), [value]);
    private void WriteInt(uint address, int value) => Write(_memory.Physical(address), BitConverter.GetBytes(value));

    /// <summary>MUGENが終わる途中では失敗するが、もう書く意味がないので構わない。</summary>
    protected virtual void Write(uint address, byte[] data) { if (address != 0) WriteProcessMemory(_handle, (nint)address, data, data.Length, out _); }

    public void Dispose()
    {
        lock (_lock)
        {
            StopPace();
            if (_handle != 0) CloseHandle(_handle);
            _disposed = true;
        }
    }

    [DllImport("kernel32", SetLastError = true)] private static extern nint OpenProcess(uint access, bool inherit, int pid);
    [DllImport("kernel32")] private static extern bool ReadProcessMemory(nint process, nint address, byte[] buffer, nint size, out nint read);
    [DllImport("kernel32")] private static extern bool WriteProcessMemory(nint process, nint address, byte[] buffer, nint size, out nint written);
    [DllImport("kernel32")] private static extern bool CloseHandle(nint handle);
    [DllImport("ntdll")] private static extern int NtSuspendProcess(nint process);
    [DllImport("ntdll")] private static extern int NtResumeProcess(nint process);
}
