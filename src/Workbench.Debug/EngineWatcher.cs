using System.ComponentModel;
using System.Text;
using System.Text.RegularExpressions;
using static Workbench.Debug.WinMugenLayout;

namespace Workbench.Debug;

/// <summary>見張りから知らせる先。どれも見張り用のスレッドから呼ぶ。</summary>
public sealed class WatchEvents
{
    /// <summary>止めた条件と、止まった画面に出ている試合時間。</summary>
    public required Action<StopCondition, int> Stopped { get; init; }

    public required Action<ErrorCapture> Failed { get; init; }

    /// <summary>新しい警告。2回目からは回数だけが増える。</summary>
    public required Action<ErrorCapture, WarningCount> Warned { get; init; }
}

/// <summary>
/// MUGENをデバッガーとして見張る。全フレームの値を控え、条件での停止と、落ちる・固まる・エラー画面・警告の場所の特定を行う。
/// 1フレームも見落とさないよう、調べる間だけMUGENを待たせる (FrameGate)。破棄すると監視をやめる。
/// </summary>
public sealed partial class EngineWatcher : IDisposable
{
    private const int HistoryFrames = 120, FreezeMs = 3000, LoadFreezeMs = 30000, Samples = 15, MaxFaults = 20, WarningStack = 0x8000;
    private readonly int _pid;
    private readonly MemoryView _memory;
    private readonly MugenControl _control;
    private readonly DamageWatcher? _damage;
    private readonly WatchEvents _events;
    private readonly IFrameGate _gate;
    private readonly CancellationTokenSource _stop = new();
    private readonly Thread _thread;
    private readonly Queue<GameSnapshot> _history = [];
    private readonly WarningText _warnings;
    private readonly Dictionary<(uint Format, uint Detail, StackTrail.Step Step), WarningCount> _seen = [];
    private readonly Dictionary<(string Text, string? Def, int State, int Index), WarningCount> _warned = [];
    private volatile StopCondition[] _conditions = [];
    private StopCondition[] _checking = [];
    private bool[] _met = [];
    private StackTrail? _trail;
    private ErrorCapture? _fault;
    private uint[]? _lastExecute;
    private string? _dialog;
    private int _faults;
    private bool _frozen, _crashed;
    private volatile RecordingOptions? _recording;
    private RecordingOptions? _asked, _used;
    private volatile MatchRecorder? _recorder;
    private volatile Task _closing = Task.CompletedTask;
    private const long LowDisk = 1L << 30;

    /// <summary>監視を続けられなくなった理由。x32dbg などが先に接続している時に起こる。</summary>
    public Exception? Error { get; private set; }

    /// <summary>記録を途中でやめた理由。見張りは続いている。</summary>
    public Exception? RecordingError { get; private set; }

    /// <summary>空き容量が1GBを切ったため、記録をやめた。</summary>
    public bool IsDiskLow { get; private set; }

    /// <summary>記録中のファイル。</summary>
    public string? CurrentRecording => _recorder?.Path;

    /// <summary>最後に閉じた記録の結果。</summary>
    internal RecordingSummary? LastSummary { get; private set; }

    /// <summary>MUGENを止めたあと、それまでのフレームがファイルに入るのを待つ。</summary>
    public void WaitForRecording(int timeoutMs)
    {
        _recorder?.Flush();
        SpinWait.SpinUntil(() => _recorder is not { Pending: > 0 } && _closing.IsCompleted, timeoutMs);
    }

    /// <summary>MUGENが終わるまで待つ。</summary>
    public void WaitForEnd(CancellationToken stop) { while (!stop.IsCancellationRequested && !_thread.Join(50)) { } }

    /// <summary>こちらからMUGENを終わらせる前に立てる。突然の終了として知らせない。</summary>
    public bool ExitExpected { get => _exitExpected; set => _exitExpected = value; }
    private volatile bool _exitExpected;

    /// <param name="precise">コントローラーを実行するたびに場所を控える。スタックが壊れる落ち方でも場所がわかるが、遅くなる。</param>
    internal EngineWatcher(int pid, MemoryView memory, MugenControl control, DamageWatcher? damage, bool precise, WatchEvents events, RecordingOptions? recording)
    {
        _recording = _asked = recording;
        (_pid, _memory, _control, _damage, _events, _warnings) = (pid, memory, control, damage, events, new WarningText(memory));
        _gate = memory is IkemenView ikemen ? new IkemenGate(ikemen, OnFrame, OnPresent, OnIdle, code => OnExit(code, 0)) { WatchesScreen = recording is { Whole: true } } : new FrameGate(pid, memory)
        {
            FrameFinished = OnFrame,
            Faulted = OnFault,
            Idle = OnIdle,
            Exiting = OnExit,
            Printing = OnPrint,
            Presenting = OnPresent,
            WatchesScreen = recording is { Whole: true },
            Executing = precise ? thread => _lastExecute = Trail.Words(FrameGate.StackPointer(thread), 256) : null,
        };
        _thread = new Thread(() =>
        {
            EngineProcess.UseEnginePixels(); // 画面を撮る大きさを、MUGENの窓に合わせる
            // 止めている間の短い休みが、時計の刻み (約15ミリ秒) まで延びないようにする。
            DamageWatcher.timeBeginPeriod(1);
            try
            {
                _damage?.IsPolledByFrame = true;
                var exit = _gate.Run(_stop.Token);
                if (_recorder is { } last)
                {
                    TryRecord(r => r.AddEvent(_gate.CurrentTime, exit is { } code ? new RecordedEvent(EventKind.EngineExited, ExitCode: code) : new RecordedEvent(EventKind.RecordingStopped)));
                    LastSummary = last.Summary(exit);
                }
            }
            catch (Win32Exception e) { Error = e; }
            finally
            {
                _damage?.IsPolledByFrame = false;
                DamageWatcher.timeEndPeriod(1);
                CloseRecording();
                _closing.Wait();
            }
        }) { IsBackground = true, Name = "EngineWatcher", Priority = ThreadPriority.Highest }; // MUGENを止めている間に、ほかの処理へ順番を譲らない
        _thread.Start();
    }

    /// <summary>使う条件だけを渡す。すぐに切り替わる。</summary>
    public void SetConditions(StopCondition[] conditions) => _conditions = conditions;

    /// <summary>試合の途中からでも記録を始める。null ならやめる。同じものを渡し直しても、やめた記録は始め直さない。</summary>
    public void Record(RecordingOptions? recording)
    {
        if (ReferenceEquals(recording, _asked)) return;
        (RecordingError, IsDiskLow, _asked) = (null, false, recording);
        _recording = recording;
        _gate.WatchesScreen = recording is { Whole: true };
    }

    /// <summary>同じMUGENで次の試合を始める直前に呼ぶ。</summary>
    public void ExpectNext() => _gate.Restart();

    private StackTrail Trail => _trail ??= new StackTrail(_memory);

    private void OnFrame(int time)
    {
        _frozen = false;
        _damage?.Poll(atFrameEnd: true);
        if (_conditions != _checking) (_checking, _met) = (_conditions, new bool[_conditions.Length]);
        if (ReadFrame(time) is not { } game)
        {
            _history.Clear();
            Array.Clear(_met);
            return;
        }
        if (_memory is IkemenView { Console: { } console }) foreach (var line in console.Read()) OnConsole(line, game);
        // 次の試合が始まったら、前の試合の分は捨てる。
        if (_history.Count > 0 && _history.Last().GameTime > game.GameTime) _history.Clear();
        _history.Enqueue(game.WithoutDetail());
        if (_history.Count > HistoryFrames) _history.Dequeue();

        StopCondition? found = null;
        for (var i = 0; i < _met.Length; i++)
        {
            var now = _checking[i].IsMet(game);
            if (now && !_met[i]) found ??= _checking[i];
            _met[i] = now;
        }
        if (found is null) return;
        _control.Pause();
        _events.Stopped(found, time + 1);
    }

    /// <summary>試合のフレームを残してから、まだ窓に出していない。</summary>
    private bool _isFramed;

    /// <summary>試合の外でも、窓に出す1枚ごとに残す。試合中は、OnFrame がもう残している。</summary>
    private void OnPresent()
    {
        var isFramed = _isFramed && !_memory.IsScripted; // IKEMENの1枚は、OnFrame が残したものの次
        _isFramed = false;
        if (isFramed || _recording is not { Whole: true }) return;
        // 止めている間は、同じ画面が出続けるだけ。
        if (_memory.Read(Paused, 1) is { } paused && paused.U8(0) != 0 && new SnapshotReader(_memory).Read() is not null) return;
        ReadFrame(_gate.CurrentTime);
        _isFramed = false;
    }

    /// <summary>記録する時は、記録したものと同じ値を使う。</summary>
    private GameSnapshot? ReadFrame(int time)
    {
        var wanted = _recording;
        if (_recorder is { } old && (!old.IsWhole && time <= old.LastTime || !ReferenceEquals(wanted, _used))) CloseRecording();
        if (_recorder is null)
        {
            var first = new SnapshotReader(_memory).Read();
            if (wanted is null || first is null && !wanted.Whole) return first;
            try
            {
                var path = wanted.NextPath();
                if (IsLow(path)) return first;
                (_recorder, _used) = (new MatchRecorder(path, _pid, wanted.Screen, wanted.Scene && _memory.EngineName is null, first, _memory.EngineName) { IsWhole = wanted.Whole }, wanted);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                (RecordingError, _recording) = (e, null);
                return first;
            }
        }
        // 空き容量を調べるのは、10秒に1回で足りる。眠っているディスクやネットワークの先では時間がかかるので、MUGENを待たせずに調べる。足りなければ、次のフレームで閉じる。
        if (_recorder.Frames % 600 == 599) { var path = _recorder.Path; Task.Run(() => IsLow(path)); }
        GameSnapshot? game = null;
        TryRecord(r => game = r.AddFrame(_memory, time));
        _isFramed = true;
        if (_used is { Whole: true }) return game;
        return game ?? new SnapshotReader(_memory).Read();
    }

    private bool IsLow(string path)
    {
        try
        {
            if (new DriveInfo(Path.GetFullPath(path)).AvailableFreeSpace > LowDisk) return false;
        }
        // ネットワーク上のフォルダーなど、調べられない場所ではそのまま書く。
        catch (Exception e) when (e is ArgumentException or IOException or UnauthorizedAccessException) { return false; }
        (IsDiskLow, _recording) = (true, null);
        return true;
    }

    /// <summary>記録に失敗しても、見張りは続ける。</summary>
    private void TryRecord(Action<MatchRecorder> action)
    {
        if (_recorder is not { } recorder) return;
        try { action(recorder); }
        catch (RecordingWriteException e)
        {
            (RecordingError, _recording) = (e, null);
            CloseRecording();
        }
    }

    /// <summary>残りの書き込みは裏で済ませ、次の試合を待たせない。</summary>
    private void CloseRecording()
    {
        if (_recorder is not { } recorder) return;
        _recorder = null;
        recorder.StopCapture();
        _closing = _closing.ContinueWith(_ =>
        {
            try { recorder.Dispose(); }
            catch (RecordingWriteException e) { RecordingError = e; }
        }, TaskScheduler.Default);
    }

    private void Fail(ErrorCapture capture)
    {
        _recorder?.Mark(capture.Kind);
        _events.Failed(capture);
    }

    private void OnFault(FaultInfo fault, uint thread)
    {
        if (fault.Final)
        {
            Report();
            return;
        }
        // 0で割る、スタックあふれ、不正な命令も落ちる原因になる。
        if (fault.Code is not (0xC0000005 or 0xC0000094 or 0xC00000FD or 0xC000001D) || _faults++ >= MaxFaults) return;
        TryRecord(r => r.AddProblem(_memory, _gate.CurrentTime, new RecordedEvent(EventKind.Fault, Fault: fault)));
        var words = Trail.Words(FrameGate.StackPointer(thread));
        // MUGENが自分で処理して続くこともあるので、終わるまでは知らせない。
        _fault = Capture(ProblemKind.Crash, "", fault, Trail.Find(words) ?? (_lastExecute is { } last ? Trail.FromExecute(last) : null), words);
    }

    private void Report()
    {
        if (_fault is not { } fault || _crashed) return;
        _crashed = true;
        Fail(fault);
    }

    private void OnExit(uint code, uint thread)
    {
        if (code == _fault?.Fault?.Code) Report();
        else if (code != 0 && !_exitExpected && _dialog is null && !_frozen && !_stop.IsCancellationRequested) Fail(Capture(ProblemKind.QuietExit, $"{code:X8}", null, null, _memory.IsScripted ? [] : Trail.Words(FrameGate.StackPointer(thread))));
    }

    /// <summary>フレームが進まない間、くり返し呼ばれる。MUGENは動いている。</summary>
    private void OnIdle(long idleMs)
    {
        var text = Windows.ErrorDialogText(_pid);
        if (text is null) _dialog = null;
        else
        {
            if (text == _dialog) return;
            // 文面は少し遅れて埋まるので、変わらなくなるまで待つ。
            for (string? next; (next = Wait()) != text && next is not null;) text = next;
            _dialog = text;
            var (site, words) = Hold();
            TryRecord(r => r.AddProblem(_memory, _gate.CurrentTime, new RecordedEvent(EventKind.ErrorDialog, Text: text)));
            Fail(Capture(ProblemKind.ErrorDialog, text, null, site, words));
            return;
        }
        // 止めたまま記録をやめた。次のフレームを待たずに閉じる。
        if (_recorder is not null && !ReferenceEquals(_recording, _used)) CloseRecording();
        // 試合が終わってタイトルなどに戻った。次の試合を待たずに閉じる。
        if (_recorder is { IsWhole: false } && idleMs > 500 && new SnapshotReader(_memory).Read() is null) CloseRecording();
        // IKEMENは、試合の外のコマを数えていない。固まったかは、窓の応答だけで決める。
        if (_memory.IsScripted && !Windows.IsHung(_pid)) return;
        if (_frozen || idleMs < FreezeMs || _memory.Read(Paused, 1) is not { } paused || paused.U8(0) != 0 || _control.IsPacing) return;
        var time = _gate.CurrentTime;
        if (time == 0 && (idleMs < LoadFreezeMs || _memory.Pointer(ScreenPointer) == 0)) return; // 前面になるのを待っているだけのことがある
        // 何度か見て、いつも同じコントローラーの中にいる時だけ、そこで固まっているとみなす。
        var sites = new List<TrailSite>();
        for (var i = 0; i < Samples; i++)
        {
            if (_memory.IsScripted) break;
            if (Hold().Site is { } site) sites.Add(site);
            else Thread.Sleep(10);
        }
        var most = sites.GroupBy(s => s with { IsCondition = false }).MaxBy(g => g.Count());
        // 足跡がなくても、窓が応答していなければ固まっている。
        if (most is null || sites.Count < Samples / 5 || most.Count() * 2 <= sites.Count) { if (!Windows.IsHung(_pid)) return; }
        _frozen = true;
        TryRecord(r => r.AddProblem(_memory, time, new RecordedEvent(EventKind.Freeze)));
        Fail(Capture(ProblemKind.Freeze, "", null, most?.First() ?? sites.FirstOrDefault(), time == 0 ? Hold().Words : []));

        string? Wait()
        {
            Thread.Sleep(150);
            return Windows.ErrorDialogText(_pid);
        }
    }

    /// <summary>動いているMUGENを一瞬だけ止めて、足跡を読む。</summary>
    private (TrailSite? Site, uint[] Words) Hold()
    {
        if (_memory.IsScripted) return (null, []);
        using var hold = FrameGate.Suspend(_gate.MainThread);
        var words = Trail.Words(FrameGate.StackPointer(_gate.MainThread));
        return (Trail.Find(words), words);
    }

    private void OnPrint(uint thread)
    {
        var words = Trail.Words(FrameGate.StackPointer(thread), WarningStack);
        // 1.1b1 は、表示先をスタックに積まない。
        if (_memory.IsWide && words.Length > 0) words = [words[0], 0, .. words[1..]];
        if (words.Length < 20 || _warnings.Format(words[2]) is not { } format) return;
        var detail = _warnings.Detail(format, words);
        StackTrail.Step step = default;
        foreach (var s in Trail.Steps(words)) { step = s.Step; break; }
        // 毎フレーム出る警告が多いので、2回目からは数えるだけにする。
        if (_seen.TryGetValue((words[2], detail, step), out var known)) { known.Add(); return; }
        var site = Trail.Find(words);
        var text = _warnings.Fill(format, words);
        var capture = Capture(ProblemKind.Warning, text, null, site, words);
        // 値だけが違う警告は、同じものとして数える。
        var key = (Digits().Replace(text, "#"), capture.Def, capture.Site?.State ?? 0, capture.Site?.Index ?? -1);
        var isNew = !_warned.TryGetValue(key, out var count);
        if (isNew) _warned[key] = count = new WarningCount();
        if (Trail.IsExact(step)) _seen[(words[2], detail, step)] = count!;
        count!.Add();
        if (isNew) _events.Warned(capture, count);
    }

    /// <summary>IKEMENの警告。文面にあるのは、キャラと、その時にいたステートまで。</summary>
    private void OnConsole(string line, GameSnapshot game)
    {
        if (IkemenWarning().Match(line) is not { Success: true } m) return;
        var (text, why) = (m.Groups["text"].Value, m.Groups["why"].Value);
        // 負の番号のステートの警告は、いるステートを変えながら出続けるので、ステートでは分けない。playerid は出すたびに変わる。
        var key = (why.Contains("player with") ? Digits().Replace(why, "#") : why, (string?)m.Groups["name"].Value, 0, -1);
        if (_warned.TryGetValue(key, out var count)) { count.Add(); return; }
        _warned[key] = count = new WarningCount();
        count.Add();
        var (capture, id) = (Capture(ProblemKind.Warning, text, null, null, []), int.Parse(m.Groups["id"].Value));
        var actor = game.WithoutDetail().Entities.FirstOrDefault(e => e.PlayerId == id);
        _events.Warned(capture with { Actor = actor, Def = capture.Characters.Find(c => c.PlayerIds.Contains(actor?.StateOwnerId ?? id))?.Def }, count);
    }

    [GeneratedRegex(@"^\d+: (?<text>WARNING: (?<name>.*) \((?<id>\d+)\) in state -?\d+: (?<why>.*))$", RegexOptions.Singleline)]
    private static partial Regex IkemenWarning();

    private ErrorCapture Capture(ProblemKind kind, string text, FaultInfo? fault, TrailSite? site, uint[] words)
    {
        var inMatch = _gate.CurrentTime > 0;
        var now = inMatch ? new SnapshotReader(_memory).Read()?.WithoutDetail() : null;
        List<GameSnapshot> history = inMatch ? [.. _history] : [];
        if (now is not null && kind != ProblemKind.Warning)
        {
            // 処理の途中の値を最後に置く。
            if (history.Count > 0 && history[^1].GameTime == now.GameTime) history.RemoveAt(history.Count - 1);
            history.Add(now);
        }
        EntitySnapshot? actor = null;
        string? def = null;
        if (site is not null && _memory.Read(site.Entity, Entity.Size) is { } b)
        {
            actor = now?.Entities.FirstOrDefault(e => e.PlayerId == b.I32(Entity.PlayerId));
            var owner = site.IsBorrowed ? OwnerOf(b.I32(Entity.StateOwner)) : null;
            def = DefOf(owner ?? b);
        }
        // 試合中のスタックに残る文字列は無関係なので、読み込み中だけ使う。
        return new(kind, inMatch ? _gate.CurrentTime : null, text, fault, site, def, actor, inMatch ? [] : Trail.Strings(words), new CharacterList(_memory).Read(), history) { Recording = CurrentRecording, RecordingFrame = _recorder?.Frames ?? 0 };
    }

    private Block? OwnerOf(int number)
    {
        if (_memory.Read(_memory.Pointer(GamePointer) + Game.EntityTable, Game.EntitySlots * 4) is not { } table) return null;
        for (var i = 0; i < Game.EntitySlots; i++)
            if (_memory.Read(table.U32(i * 4), Entity.Size) is { } b && b.I32(Entity.Exists) != 0 && b.I32(Entity.Number) == number) return b;
        return null;
    }

    private string? DefOf(Block entity)
    {
        return new CharacterList(_memory).DefOf(entity.U32(Entity.Character));
    }

    [GeneratedRegex(@"-?\d+(\.\d+)?")] private static partial Regex Digits();

    public void Dispose()
    {
        _stop.Cancel();
        _thread.Join();
        _stop.Dispose();
    }
}
