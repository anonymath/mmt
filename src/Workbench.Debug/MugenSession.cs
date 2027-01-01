using System.Diagnostics;
using System.Security.Cryptography;
using static Workbench.Debug.WinMugenLayout;

namespace Workbench.Debug;

/// <summary>実行中のWinMUGENを読み取り専用で監視する。</summary>
public sealed class MugenSession : IEngineSession
{
    private readonly Process _process;
    private readonly MemoryView _memory;
    private readonly List<IDamageWatch> _watches = [];

    private MugenSession(Process process, MemoryView memory) => (_process, _memory, Control) = (process, memory, memory is IkemenView v ? new IkemenControl(v) : new MugenControl(process.Id, memory));

    public string EngineName => _memory.EngineName ?? WinMugenLayout.EngineName;
    public bool IsAlive => !_process.HasExited;

    /// <summary>値の位置がわかっている版の名前。未知の版なら null。</summary>
    public static string? SupportedName(string path)
    {
        if (Workbench.Formats.Words.KindOf(path) == Workbench.Formats.EngineKind.Ikemen) return IkemenView.Name;
        using var file = File.OpenRead(path);
        var hash = Convert.ToHexString(SHA256.HashData(file));
        return Supports(hash) ? WinMugenLayout.EngineName : hash == Mugen11View.Hash ? Mugen11View.Name : null;
    }

    /// <summary>値の表示と操作だけでなく、記録やエラーの場所の特定までできる版か。</summary>
    public static bool IsComplete(string? name) => name == WinMugenLayout.EngineName;

    /// <exception cref="UnsupportedEngineException">未知の版。誤った値を見せないよう接続しない。</exception>
    public static MugenSession Attach(int pid)
    {
        var process = Process.GetProcessById(pid);
        try
        {
            var path = process.MainModule!.FileName;
            return Attach(process, path);
        }
        catch
        {
            process.Dispose();
            throw;
        }
    }

    /// <summary>起動した直後のMUGENに接続する。読み込み中の異常も調べられる。</summary>
    /// <exception cref="UnsupportedEngineException">未知の版。</exception>
    public static MugenSession Attach(EngineProcess engine) => engine.Ikemen is { } view ? new(Process.GetProcessById(engine.Id), view) : Attach(Process.GetProcessById(engine.Id), engine.Path);

    private static MugenSession Attach(Process process, string path)
    {
        // IKEMENは、ツールが起動した時しか値を送ってこない。
        var name = SupportedName(path) is { } known && known != IkemenView.Name ? known : throw new UnsupportedEngineException(path);
        var folder = Path.GetDirectoryName(path);
        return new MugenSession(process, name == Mugen11View.Name ? new Mugen11View(new ProcessMemory(process.Id), folder) : new ProcessMemory(process.Id, folder));
    }

    /// <summary>画面を用意している。普通は約0.3秒で終わるが、MUGENの窓が前面になるまで終わらない。</summary>
    public bool IsPreparingScreen => !_memory.IsScripted && _memory.Pointer(GamePointer) != 0 && _memory.Pointer(ScreenPointer) == 0;

    /// <summary>MUGENが読み込んでいるキャラ。</summary>
    public List<LoadedCharacter> Characters() => new CharacterList(_memory).Read();

    public GameSnapshot? Read() => new SnapshotReader(_memory).Read();

    /// <summary>MUGENを1フレームごとに待たせながら、全フレームを記録する。終わるまで戻らない。</summary>
    public RecordingSummary? Record(string path, bool screen, CancellationToken stop, bool scene = false, bool whole = false)
    {
        var matches = 0;
        var options = new RecordingOptions(() => matches++ == 0 ? path : $"{path}-{matches}", screen) { Scene = scene || !screen, Whole = whole };
        var watcher = WatchEngine(null, false, new WatchEvents { Stopped = (_, _) => { }, Failed = _ => { }, Warned = (_, _) => { } }, options);
        watcher.WaitForEnd(stop);
        watcher.Dispose();
        if ((watcher.Error ?? watcher.RecordingError) is { } error) throw error;
        return watcher.LastSummary;
    }

    /// <summary>今のラウンドを取った側。0は引き分け、決まるまでは null。</summary>
    public int? RoundWinner() => _memory.Pointer(GamePointer) is var game && game != 0 && _memory.Read(game + Game.RoundState, 8) is { } g && g.I32(0) == 4 ? g.I32(Game.Winner - Game.RoundState) : null;

    /// <summary>試合中でなければ null。</summary>
    public ControlState? ReadControl()
    {
        var game = _memory.Pointer(GamePointer);
        if (_memory.Read(game + Game.DebugTarget, Game.Fast + 4 - Game.DebugTarget) is not { } g || _memory.Read(Paused, 1) is not { } paused) return null;
        int At(int offset) => g.I32(offset - Game.DebugTarget);
        return new ControlState(paused.U8(0) != 0, At(Game.Fast) != 0, At(Game.DebugText) != 0, At(Game.DebugAllowed) != 0, At(Game.Boxes) != 0);
    }

    public MugenControl Control { get; }

    /// <param name="damage">WatchDamage の戻り値。渡すと、高速の時も命中を見落とさなくなる。</param>
    public EngineWatcher WatchEngine(IDamageWatch? damage, bool precise, WatchEvents events, RecordingOptions? recording = null) => new(_process.Id, _memory, Control, damage as DamageWatcher, precise, events, recording);

    public IDamageWatch WatchDamage(Action<DamageEvent> onDamage)
    {
        var watch = new DamageWatcher(_memory, onDamage);
        _watches.Add(watch);
        return watch;
    }

    public void Dispose()
    {
        // 監視スレッドが閉じたハンドルを使わないよう、先に止める。
        foreach (var watch in _watches) watch.Dispose();
        Control.Dispose();
        (_memory.Raw as IDisposable)?.Dispose();
        _process.Dispose();
    }
}
