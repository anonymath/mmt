using System.ComponentModel;
using System.IO;
using System.Windows.Threading;
using Workbench.Debug;

namespace Workbench.App;

public enum MatchState { Idle, Starting, Running }

/// <summary>
/// MUGENを1つだけ起動して見張る。MUGENは固まることがあるため、MUGENへの問い合わせはすべて専用のスレッドで行う。
/// 値の変化は画面のスレッドで Changed として知らせる。
/// </summary>
public sealed class MatchHost(Dispatcher ui)
{
    private EngineProcess? _engine;
    private Thread? _thread;
    private volatile bool _stopping;
    private volatile MugenControl? _control;
    private volatile EngineWatcher? _watcher;
    private volatile StopCondition[] _conditions = [];
    private volatile bool _findErrors = true;
    private int _selected, _runs;
    private GameSnapshot? _live, _livePrevious;

    public event Action? Changed;

    /// <summary>使うMUGENが、値の位置のわかっている版か。</summary>
    public bool CanReadValues { get; private set; }
    /// <summary>選んでいるMUGENで、再現式の記録ができるか。</summary>
    public bool CanRebuild { get; set; } = true;
    /// <summary>設定の方式が使えないMUGENでは、代わりに使う方式。設定は変えない。</summary>
    public RecordingMode Usable(RecordingMode mode) => mode == RecordingMode.Values && !CanRebuild ? RecordingMode.Full : mode;

    /// <summary>MUGENが登録されていて、起動できるか。</summary>
    public bool CanStart { get; private set; }

    /// <summary>「もう一度」で始められる試合があるか。</summary>
    public bool CanRepeat { get; private set; }

    public MatchState State { get; private set; }
    public nint Window { get; private set; }
    public bool HasFocus { get; private set; }
    /// <summary>実行中のMUGENの値と、その1つ前。</summary>
    public GameSnapshot? Live => _live;
    public GameSnapshot? LivePrevious => _livePrevious;

    /// <summary>コードの画面が追う値。記録を開いている間は、再生しているフレームのもの。</summary>
    public GameSnapshot? Snapshot => Replay is { } r ? r.Snapshot : _live;

    /// <summary>再生している記録。null なら実行中のMUGENを見ている。</summary>
    public ReplayPlayer? Replay { get; private set; }

    /// <summary>再生を始めた。リプレイの画面へ移る。</summary>
    public event Action? ReplayOpened;

    /// <summary>最後に記録した、または記録している試合。</summary>
    public string? LastRecording { get; private set; }

    /// <summary>今の試合を記録しているか。</summary>
    public bool IsRecording { get; private set; }

    /// <summary>今動いているMUGENの試合を記録するか。</summary>
    public bool WillRecord { get; private set; }

    /// <summary>記録を途中でやめた理由。</summary>
    public Message? RecordingProblem { get; private set; }

    /// <summary>設定で選ばれている、記録のしかた。null なら記録しない。</summary>
    public RecordingOptions? Recording { get; set; }

    /// <summary>記録のしかたが選び直された。動いているMUGENでも、その場で始める、やめる、切り替える。</summary>
    public void SwitchRecording(RecordingOptions? options)
    {
        Recording = options;
        // 同じ残し方で記録している最中なら、ファイルを分けない。
        (_nextRecording, _skipsNext) = (null, false);
        if (State != MatchState.Idle && !(options is not null && (options.Screen, options.Whole) == (_recording?.Screen, _recording?.Whole) && RecordingProblem is null)) (_recording, WillRecord) = (options, options is not null);
        Changed?.Invoke();
    }

    /// <summary>今のMUGENの記録のしかた。途中でも変わる。</summary>
    private volatile RecordingOptions? _recording;

    /// <summary>次の起動だけ、設定と違う記録のしかたにする。</summary>
    private RecordingOptions? _nextRecording;
    private bool _skipsNext;

    /// <summary>記録しているか、試合が始まるのを待っている。動いていなければ、次の起動で記録するか。</summary>
    public bool RecordingOn => State == MatchState.Idle ? !_skipsNext && (_nextRecording ?? Recording) is not null : WillRecord && RecordingProblem is null;

    /// <summary>今のMUGENの試合を、途中からでも記録する。動いていなければ、次に起動した時に記録する。</summary>
    public void StartRecording(RecordingOptions options)
    {
        if (RecordingOn) return;
        if (State == MatchState.Idle) (_nextRecording, _skipsNext) = (options, false);
        else (_recording, WillRecord, RecordingProblem) = (options, true, null);
        Changed?.Invoke();
    }

    /// <summary>記録を終える。設定は変えないので、次の起動からはまた設定の通りになる。</summary>
    public void StopRecording()
    {
        if (State == MatchState.Idle) (_nextRecording, _skipsNext) = (null, Recording is not null);
        else (_recording, WillRecord) = (null, false);
        Changed?.Invoke();
    }

    /// <summary>記録を切り替える間、試合を止める。</summary>
    /// <returns>ここで止めたら true、利用者が止めていたら false、試合中でなければ null。</returns>
    public bool? Hold()
    {
        if (Control is null || _control is not { } control) return null;
        var fromGame = HasFocus;
        bool wasPaused;
        try
        {
            // 画面に出している値は少し古いので、今の値を読む。ただMUGENの窓で押された時は、そのキーでもう動き出していることがあるので、
            // 少し前の値も見る。前の切り替えでここが止めた時のものは除く。
            lock (_switch)
            {
                // すぐ続けて押された時は、前の切り替えで止めたまま、まだ進めていないことがある。
                wasPaused = !_releases && (control.IsPaused() || fromGame && IsPaused && Environment.TickCount64 - _releasedAt > 300);
                _releases = false;
                control.Pause();
            }
        }
        catch (Win32Exception) { return null; }
        if (fromGame) KeepPaused();
        Changed?.Invoke();
        return !wasPaused;
    }

    /// <summary>
    /// 止まっているMUGENは、どのキーでも動き出す (0x4216C2)。記録のキーは止めたあとに届き、窓を前に出しただけで動き出すこともある (実測)。
    /// 少しの間、止まっているかを見直す。
    /// </summary>
    public void KeepPaused()
    {
        for (var i = 0; i < 8; i++)
        {
            Thread.Sleep(15);
            try { if (_control is { } control && !control.IsPaused()) control.Pause(); }
            catch (Win32Exception) { return; }
        }
    }

    /// <summary>止めた試合を進める。記録の切り替えが伝わってから進め、境目のフレームをはっきりさせる。</summary>
    public void Release() { lock (_switch) _releases = true; }

    /// <summary>止める側と進める側が、同じ時に動かないようにする。</summary>
    private readonly Lock _switch = new();
    private bool _releases;
    private long _releasedAt;

    public StopCondition[] Conditions => _conditions;

    /// <summary>最後の起動でMUGENが読み込んだキャラ。</summary>
    public List<LoadedCharacter> Characters { get; private set; } = [];

    /// <summary>そのプレイヤーが使っているDEF。MUGENのフォルダーから見た場所。前に録った記録では分からないので null。</summary>
    public string? DefOf(EntitySnapshot entity) =>
        Replay is { } replay && replay.Path != LastRecording ? null : Characters.Find(c => c.Name == entity.Name && c.PlayerIds.Contains(entity.PlayerId))?.Def;

    /// <summary>試合中でなければ null。</summary>
    public ControlState? Control { get; private set; }

    /// <summary>変数とMUGENのデバッグ表示の相手。いなくなったら先頭のプレイヤーになる。</summary>
    public EntitySnapshot? Selected => SelectedIn(Snapshot);
    public EntitySnapshot? SelectedIn(GameSnapshot? game) => Find(game, _selected) ?? game?.Entities.FirstOrDefault();

    public MatchLog Log { get; } = new();

    public ErrorLog Errors { get; } = new(action => ui.BeginInvoke(action));

    /// <summary>この起動で、警告以外の異常が起きたか。</summary>
    public bool HasNewError { get; private set; }

    /// <summary>最後の起動で、すぐに始めた対戦。普通に起動したなら null。</summary>
    public MatchSetup? LastSetup { get; private set; }

    /// <summary>起動するたびに1つ増える。どの起動で起きたエラーかを見分ける。</summary>
    public int Run => _runs;

    /// <summary>こちらから終わらせたか。</summary>
    public bool WasStopped => _stopping;

    /// <summary>MUGENが終わり、後始末も済んだ。</summary>
    public event Action? Ended;

    /// <summary>1つの記録が終わった。MUGENはまだ動いていることもある。</summary>
    public event Action? Recorded;
    private string? _writing;

    /// <summary>動いている間に変えても、すぐに切り替わる。</summary>
    public bool FindErrors { get => _findErrors; set => _findErrors = value; }

    /// <summary>MUGENが、自分の窓が前面になるのを待って止まっている。</summary>
    public bool NeedsFront { get; private set; }

    /// <summary>最後に起きたこと。終わり方やエラーの文面。</summary>
    public Message? Message { get; private set; }

    public void Configure(bool canStart, bool canReadValues, bool canRepeat)
    {
        (CanStart, CanReadValues, CanRepeat) = (canStart, canReadValues, canRepeat);
        Changed?.Invoke();
    }

    /// <param name="setup">すぐに始める対戦。null なら普通に起動し、タイトル画面からモードを選んでもらう。</param>
    /// <param name="precise">どんな落ち方でも場所がわかるようにする。動きは遅くなる。</param>
    /// <param name="log">勝敗を書いてもらうファイル。</param>
    /// <param name="fast">ラウンドが始まるたびに高速にする。</param>
    /// <param name="chain">試合が終わってもMUGENを終わらせず、Continue を待たせる。</param>
    public void Start(MugenInstall install, MatchSetup? setup, bool precise = false, string? log = null, bool fast = false, bool chain = false)
    {
        CloseReplay();
        End();
        _stopping = false;
        Log.Add(new Message("Log_Launched"));
        (State, Window, _live, Message, RecordingProblem, IsRecording) = (MatchState.Starting, 0, null, null, null, false);
        (HasNewError, LastSetup, LastRecording, CanContinue, _next) = (false, setup, null, false, null);
        _runs++;
        string? score = null;
        try
        {
            // 1.1b1 の -log は働かず、ファイル名をキャラとして読んで止まる。代わりに、こちらで勝敗を書く。
            if (log is not null && MugenSession.SupportedName(install.ExePath) is { } name && !MugenSession.IsComplete(name)) (score, log) = (log, null);
            _engine = EngineProcess.Start(install, setup is null ? [] : MugenInstall.Arguments(setup, log, install.IsIkemen));
        }
        catch (Exception e) when (e is Win32Exception or InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            (State, Message) = (MatchState.Idle, new Message("Match_StartFailed", e.Message));
            Changed?.Invoke();
            return;
        }
        var engine = _engine;
        (_recording, _nextRecording, _skipsNext, _releases) = (_skipsNext ? null : _nextRecording ?? Recording, null, false, false);
        WillRecord = _recording is not null;
        Expect(install, setup);
        var events = Events(engine);
        _thread = new Thread(() => Watch(engine, precise, events, setup, fast, chain, score)) { IsBackground = true, Name = "MUGEN watch" };
        _thread.Start();
        Changed?.Invoke();
    }

    /// <summary>試合が終わり、MUGENが次の Continue を待っている。</summary>
    public event Action? Finished;

    /// <summary>同じMUGENで、次の試合を続けられるか。</summary>
    public bool CanContinue { get; private set; }
    private volatile MatchSetup? _next;

    /// <summary>Finished のあとに、同じMUGENで次の試合をする。</summary>
    public void Continue(MugenInstall install, MatchSetup setup)
    {
        _runs++;
        Expect(install, setup);
        (Message, HasNewError, LastSetup, LastRecording, CanContinue) = (null, false, setup, null, false);
        _next = setup;
        Changed?.Invoke();
    }

    /// <summary>エラーの原因を調べる相手と、それが何回目の試合か。</summary>
    private volatile Tuple<Diagnoser, int>? _expected;
    private void Expect(MugenInstall install, MatchSetup? setup) => _expected = new(new Diagnoser(install.Folder, setup?.Players().Select(p => "chars/" + p.Player.Character)), _runs);

    /// <summary>1フレームごとの間隔 (ミリ秒)。0なら等速。止まっている間に変えても、動き出すまでは止まったまま。</summary>
    public int Interval { get; private set; }

    /// <summary>等速より遅く、1フレームずつ進めている間。</summary>
    public bool IsPacing => _control is { IsPacing: true };

    public bool IsPaused => Control is { Paused: true } && !IsPacing;

    public void Pause() => Send(c => c.Pause());
    public void Resume() => Send(c => c.Run(Interval));
    public void Step() => Send(c => c.Step());

    public void SetSpeed(int interval)
    {
        var paused = IsPaused;
        Interval = interval;
        if (!paused && Control is not null) Resume();
    }

    public void SetFast(bool on) => Send(c => c.SetFast(on));
    public void SetBoxes(bool on) => Send(c => c.SetBoxes(on));
    public void SetDebugText(bool on) => Send(c => c.SetDebugText(on, SelectedIn(_live)?.Slot ?? 0));

    public void Select(int playerId)
    {
        _selected = playerId;
        if (Control is { DebugText: true }) SetDebugText(true);
        Changed?.Invoke();
    }

    /// <summary>使う条件だけを渡す。試合中でもすぐに切り替わる。</summary>
    public void SetConditions(IEnumerable<StopCondition> conditions)
    {
        _conditions = [.. conditions];
        ConditionsChanged?.Invoke();
    }

    /// <summary>条件か、止めずに見張る値の一覧が変わった。</summary>
    public event Action? ConditionsChanged;

    public static EntitySnapshot? Find(GameSnapshot? game, int playerId) => game?.Entities.FirstOrDefault(e => e.PlayerId == playerId);

    private void Send(Action<MugenControl> action)
    {
        if (_control is not { } control) return;
        try { action(control); }
        catch (Win32Exception e) { Message = new Message("Match_ControlFailed", e.Message); }
        Changed?.Invoke();
    }

    /// <summary>記録した時のMUGENのフォルダーから、描き直しに使う絵を用意する。</summary>
    public Func<string, SceneFiles> SceneFiles { get; init; } = folder => new(folder, []);

    private double _volume = .5;

    /// <summary>リプレイの音の大きさ (0〜1)。</summary>
    public double Volume
    {
        get => _volume;
        set { _volume = double.IsFinite(value) ? Math.Clamp(value, 0, 1) : .5; if (Replay is { } replay) replay.Volume = _volume; }
    }

    /// <param name="frame">最初に見せるフレーム。null なら最後。</param>
    public void OpenReplay(string path, int? frame)
    {
        // 今の試合の記録なら、見ている間に進まないようにし、直前のフレームまで読めるよう書き込みを待つ。
        if (path == LastRecording)
        {
            if (Control is not null && !IsPaused)
            {
                Pause();
                Thread.Sleep(60);
            }
            _watcher?.WaitForRecording(2000);
        }
        ReplayPlayer player;
        try { player = new ReplayPlayer(path, frame, SceneFiles, ui) { Volume = _volume }; }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            App.ShowProblem(new Message("Replay_OpenFailed", e is InvalidDataException ? path : e.Message));
            return;
        }
        Replay?.Dispose();
        Replay = player;
        player.Changed += () => { if (Replay == player) Changed?.Invoke(); };
        ReplayOpened?.Invoke();
        Changed?.Invoke();
    }

    /// <summary>実行中のMUGENに戻る。止めた試合は止まったまま。</summary>
    public void CloseReplay()
    {
        if (Replay is null) return;
        Replay.Dispose();
        Replay = null;
        Changed?.Invoke();
    }

    public void Stop()
    {
        _stopping = true;
        if (_watcher is { } watcher) watcher.ExitExpected = true;
        _engine?.Kill();
    }

    /// <summary>キーボードの相手をMUGENにする。</summary>
    public void Focus() => _engine?.Focus();

    /// <summary>MUGENを終わらせ、後始末が済むまで待つ。</summary>
    public void End()
    {
        Stop();
        _thread?.Join();
        _engine?.Dispose();
        (_engine, _thread, State, Window, HasFocus, _live, _livePrevious, Control, IsRecording) = (null, null, MatchState.Idle, 0, false, null, null, null, false);
    }

    private WatchEvents Events(EngineProcess engine) => new()
    {
        Stopped = (condition, time) => Post(engine, () => Log.Add(new Message("Log_Stopped", time, condition))),
        Failed = capture =>
        {
            Post(engine, () => HasNewError = true);
            Errors.Add(_expected!.Item1, capture, null, _expected.Item2);
        },
        Warned = (capture, count) => Errors.Add(_expected!.Item1, capture, count, _expected.Item2),
    };

    private void Watch(EngineProcess engine, bool precise, WatchEvents events, MatchSetup? setup, bool fast, bool chained, string? score)
    {
        EngineProcess.UseEnginePixels();
        MugenSession? session = null;
        var readable = true;
        Message? message = null;
        var nextDialogCheck = 0L;
        List<LoadedCharacter> characters = [];
        IDamageWatch? damage = null;
        var isSetUp = false;
        long? preparing = null;
        var round = 0;
        var isScored = false;
        MatchChain? chain = null;
        // 試合が終わって次を待ち始めた時。0は試合中、-1はもう知らせた。
        var restedAt = 0L;
        (nint, bool, int?, ControlState?, Message?, bool, string?, Message?, List<LoadedCharacter>)? told = null;
        var same = 0;
        try
        {
            while (!engine.HasExited)
            {
                engine.Update();
                GameSnapshot? snapshot = null;
                ControlState? control = null;
                if (readable)
                {
                    try
                    {
                        if (session is null)
                        {
                            // 読み込み中のエラーも調べられるよう、窓が開くのを待たない。
                            session = MugenSession.Attach(engine);
                            damage = session.WatchDamage(d => Post(engine, () => Log.AddDamage(d)));
                        }
                        preparing = session.IsPreparingScreen ? preparing ?? Environment.TickCount64 : null;
                        // 起動してすぐ利用者がほかの窓へ移ると、MUGENは前面になるまで読み込みを続けない。戻ってきた時に続けさせる。
                        if (preparing < Environment.TickCount64 - 1000 && EngineProcess.IsToolInFront) engine.Focus();
                        if (!isSetUp && engine.IsReady)
                        {
                            isSetUp = true;
                            _control = session.Control;
                            // 前のMUGENで選んだ遅い速度を引き継ぐ。
                            if (Interval > 0) session.Control.Run(Interval);
                            if (chained) chain = session.Control.Chain();
                        }
                        if (chain is not null && _next is { } next)
                        {
                            _watcher?.ExpectNext();
                            if (!chain.Next(next)) engine.Kill();
                            (setup, _next, round, message, characters, restedAt) = (next, null, 0, null, [], 0);
                        }
                        else if (restedAt == 0 && chain is { IsWaiting: true }) restedAt = Environment.TickCount64;
                        snapshot = session.Read();
                        control = snapshot is null ? null : session.ReadControl();
                        if (score is not null)
                        {
                            var winner = session.RoundWinner();
                            if (winner is not null && !isScored) File.AppendAllText(score, $"winningteam = {winner}\n");
                            isScored = winner is not null;
                        }
                        if (setup is not null && snapshot is { RoundNo: > 0, RoundState: <= 2 } && snapshot.RoundNo != round)
                        {
                            round = snapshot.RoundNo;
                            session.Control.SetRoundTime(setup);
                            session.Control.SetKind(setup);
                            if (fast) session.Control.SetFast(true);
                        }
                        // エラーを調べない設定でも、条件停止と、高速の時に命中を見落とさないために要る。
                        if (_findErrors || precise || _recording is not null || _conditions.Length > 0 || control is { Fast: true }) _watcher ??= session.WatchEngine(damage, precise, events, _recording);
                        else
                        {
                            _watcher?.Dispose();
                            _watcher = null;
                        }
                        _watcher?.SetConditions(_conditions);
                        lock (_switch)
                        {
                            // 次の試合の記録と混ざらないよう、待っている間に閉じる。
                            _watcher?.Record(restedAt == 0 ? _recording : null);
                            if (_releases)
                            {
                                _releases = false;
                                _releasedAt = Environment.TickCount64;
                                session.Control.Run(Interval);
                            }
                        }
                        if (_watcher is { } started && _stopping) started.ExitExpected = true;
                        if (_watcher?.Error is { } error) message = new Message("Match_WatchFailed", error.Message);
                    }
                    catch (UnsupportedEngineException) { readable = false; }
                    catch (Exception e) when (e is Win32Exception or InvalidOperationException or ArgumentException or IOException or UnauthorizedAccessException)
                    {
                        if (engine.HasExited) break;
                        readable = false;
                        message = new Message("Match_ReadFailed", e.Message);
                    }
                }
                if (Environment.TickCount64 >= nextDialogCheck)
                {
                    nextDialogCheck = Environment.TickCount64 + 500;
                    if (engine.ErrorDialog() is { } text) message = new Message("Match_Dialog", text);
                    if (snapshot is not null && session!.Characters() is var read && !Same(read, characters)) characters = read;
                }
                if (restedAt > 0 && (_watcher?.CurrentRecording is null || Environment.TickCount64 - restedAt > 3000))
                {
                    restedAt = -1;
                    var hasRoom = chain!.HasRoom;
                    Post(engine, () => { CanContinue = hasRoom; ui.BeginInvoke(() => { if (_engine == engine) Finished?.Invoke(); }); });
                }
                var (window, focus, said) = (engine.IsReady ? engine.Window : 0, engine.HasFocus, message);
                var waiting = preparing < Environment.TickCount64 - 1000;
                var (file, trouble, loaded) = (_watcher?.CurrentRecording, RecordingTrouble(), characters);
                // 止めている間やタイトル画面では、画面を書き直さない。止める直前は処理の途中の値を読むことがあるので、2回続けて同じになるまでは知らせる。
                var now = (window, focus, snapshot?.GameTime, control, said, waiting, file, trouble, loaded);
                same = now.Equals(told) ? same + 1 : 0;
                told = now;
                if (same < 2) Post(engine, () =>
                {
                    IsRecording = file is not null;
                    NeedsFront = waiting;
                    Characters = loaded;
                    LastRecording = file ?? LastRecording;
                    var isDone = _writing is not null && _writing != file;
                    _writing = file;
                    if (isDone) Recorded?.Invoke();
                    // 始め直した記録が動き出したら、前にやめた理由は消す。
                    if (file is not null && trouble is null) RecordingProblem = null;
                    ShowTrouble(trouble);
                    Update(window, focus, snapshot, control, said);
                });
                Thread.Sleep(50);
            }
        }
        finally
        {
            _control = null;
            var file = _watcher?.CurrentRecording;
            _watcher?.Dispose();
            var trouble = RecordingTrouble();
            Post(engine, () =>
            {
                LastRecording = file ?? LastRecording;
                ShowTrouble(trouble);
            });
            _watcher = null;
            damage?.Dispose();
            session?.Dispose();
        }
        // エラーの文面を見たあとに終わった時は、文面を残す。
        var end = _stopping ? new Message("Match_Ended")
            : message ?? (engine.ExitCode >= 0x80000000 ? new Message("Match_Crashed", engine.ExitCode) : new Message("Match_Ended"));
        Post(engine, () =>
        {
            // 落ちた時の手がかりとして、最後に見えていた状態も残す。
            if (end.Key is "Match_Crashed" or "Match_Dialog" && (_live ?? _livePrevious) is { } last) Log.AddLastStates(last);
            Log.Add(end);
            (State, Window, HasFocus, _live, _livePrevious, Control, Message, IsRecording) = (MatchState.Idle, 0, false, null, null, null, end, false);
            // 次の試合を始められるよう、画面に出し終えてから知らせる。
            ui.BeginInvoke(() => { if (_engine == engine) Ended?.Invoke(); });
        });
    }

    private static bool Same(List<LoadedCharacter> a, List<LoadedCharacter> b) => a.Count == b.Count && a.Zip(b).All(p => p.First.Name == p.Second.Name && p.First.Def == p.Second.Def && p.First.PlayerIds.SequenceEqual(p.Second.PlayerIds));

    /// <summary>隠れていた窓が見えるようになった時に、今の値で書き直させる。</summary>
    public void Refresh() => Changed?.Invoke();

    private Message? RecordingTrouble() => _watcher switch
    {
        { IsDiskLow: true } => new Message("Rec_DiskLow"),
        { RecordingError: { } e } => new Message("Rec_WriteFailed", (e.InnerException ?? e).Message),
        _ => null,
    };

    private void ShowTrouble(Message? trouble)
    {
        if (trouble is null || RecordingProblem is not null) return;
        RecordingProblem = trouble;
        Log.Add(trouble);
    }

    private void Update(nint window, bool focus, GameSnapshot? snapshot, ControlState? control, Message? said)
    {
        if (said is { Key: "Match_Dialog" } && Message?.Key != "Match_Dialog") Log.Add(said);
        // 試合が替わったら、前の試合の値と比べない。
        if (snapshot is null || _live is null || snapshot.GameTime < _live.GameTime) _livePrevious = null;
        else if (snapshot.GameTime != _live.GameTime) _livePrevious = _live;
        if (snapshot is not null) Log.Follow(snapshot);
        (State, Window, HasFocus, _live, Control, Message) = (window == 0 ? MatchState.Starting : MatchState.Running, window, focus, snapshot, control, said);
    }

    /// <summary>次の試合が始まったあとに、前の試合の知らせを反映しない。</summary>
    private void Post(EngineProcess engine, Action update) => ui.BeginInvoke(() =>
    {
        if (_engine != engine) return;
        update();
        Changed?.Invoke();
    });
}
