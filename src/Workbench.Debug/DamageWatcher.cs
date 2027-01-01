using System.Runtime.InteropServices;
using static Workbench.Debug.WinMugenLayout;

namespace Workbench.Debug;

/// <summary>
/// 受けたダメージを1回ずつ拾う。
/// damageはフレーム終わりの命中処理で加算され、次のフレームで本人が処理されるとライフに反映されて消える。
/// 残っているのは約1フレームなので、それより十分短い間隔で読む。
/// </summary>
internal sealed class DamageWatcher : IDamageWatch
{
    private const int IntervalMs = 2;

    private readonly MemoryView _memory;
    private readonly Action<DamageEvent> _onDamage;
    private readonly Thread _thread;
    private volatile bool _stop;
    private int _missedFrames;
    private readonly ManualResetEventSlim _alone = new(true);
    private readonly Lock _lock = new();
    private int? _lastTime;

    /// <summary>まだ確定していないダメージ。同じフレームの同時ヒットで増えることがある。</summary>
    private readonly Dictionary<int, (int OwnTime, bool IsSettled, DamageEvent Event)> _pending = [];

    public int MissedFrames => Volatile.Read(ref _missedFrames);

    /// <summary>フレームごとに Poll を呼ぶ側がいる間は真。見落としがないので、時間を空けて読むのは休む。</summary>
    internal bool IsPolledByFrame { set { if (value) _alone.Reset(); else _alone.Set(); } }

    public DamageWatcher(MemoryView memory, Action<DamageEvent> onDamage)
    {
        (_memory, _onDamage) = (memory, onDamage);
        _thread = new Thread(Loop) { IsBackground = true, Name = "DamageWatcher" };
        _thread.Start();
    }

    private void Loop()
    {
        timeBeginPeriod(1);
        try
        {
            while (!_stop)
            {
                if (!_alone.IsSet)
                {
                    timeEndPeriod(1);
                    _alone.Wait();
                    timeBeginPeriod(1);
                    continue;
                }
                Poll(atFrameEnd: false);
                Thread.Sleep(IntervalMs);
            }
            foreach (var p in _pending.Values) _onDamage(p.Event);
        }
        finally
        {
            timeEndPeriod(1);
        }
    }

    /// <summary>
    /// 高速の時は、この間隔でも1フレームを見落とす。フレームごとに止めて調べる側 (FrameWatcher) からも呼ぶ。
    /// 本人の時間で見分けるので、同じフレームを何度読んでも1回の命中は1回だけ知らせる。
    /// </summary>
    /// <param name="atFrameEnd">時計が進んだところで止めて読んでいる。命中した時刻をここで確定できる。</param>
    internal void Poll(bool atFrameEnd)
    {
        lock (_lock) _lastTime = Poll(_lastTime, atFrameEnd);
    }

    private int? Poll(int? lastTime, bool atFrameEnd)
    {
        var game = _memory.Pointer(GamePointer);
        if (_memory.Read(game + Game.EntityTable, Game.EntitySlots * 4) is not { } table
            || _memory.Read(game + Game.Time, 4)?.I32(0) is not { } time) return null;
        // 1フレーム以上飛んだら、その間のダメージを見落とした可能性がある (高速モードなど)。
        if (lastTime is { } last && time > last + 1) Interlocked.Add(ref _missedFrames, time - last - 1);

        for (var slot = 0; slot < Game.EntitySlots; slot++)
        {
            var address = table.U32(slot * 4);
            var pending = _pending.TryGetValue(slot, out var p);
            if (!pending && (_memory.Read(address + Entity.Damage, 4)?.I32(0) ?? 0) == 0) continue;

            var block = _memory.Read(address, Entity.Size);
            if (block is { } r && (r.I32(Entity.Exists) == 0 || r.I32(Entity.Damage) == 0)) block = null;
            var ownTime = block?.I32(Entity.OwnTime);
            // 本人の時間が進んだら、前のダメージは消費済み。値が同じでも別のヒットになる。
            if (pending && p.OwnTime != ownTime)
            {
                _pending.Remove(slot);
                _onDamage(p.Event);
            }
            if (block is not { } b) continue;
            // ポーズなどで本人が止まっている間は残り続ける。時刻は命中した時のままにする。
            var (hitTime, isSettled) = (time, atFrameEnd);
            if (pending && p.OwnTime == ownTime && p.Event.Damage == b.I32(Entity.Damage))
            {
                if (p.IsSettled) continue;
                // 命中の処理と時計が進む間に読むと、1つ前の時刻になっている。
                if (!atFrameEnd && time > p.Event.GameTime) (hitTime, isSettled) = (p.Event.GameTime + 1, true);
            }
            var attacker = _memory.Read(b.U32(Entity.Attacker) + Entity.PlayerId, 4)?.I32(0);
            _pending[slot] = (b.I32(Entity.OwnTime), isSettled, new DamageEvent(hitTime, b.I32(Entity.PlayerId), attacker, b.I32(Entity.Damage), b.I32(Entity.Life) + (_memory.IsScripted ? b.I32(Entity.Damage) : 0))); // IKEMENでは、もう引かれている
        }
        return time;
    }

    public void Dispose()
    {
        _stop = true;
        _alone.Set();
        if (Thread.CurrentThread != _thread) _thread.Join();
    }

    [DllImport("winmm")]
    internal static extern uint timeBeginPeriod(uint ms);

    [DllImport("winmm")]
    internal static extern uint timeEndPeriod(uint ms);
}
