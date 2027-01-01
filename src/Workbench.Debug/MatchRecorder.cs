using System.Diagnostics;
using System.Text.Json;

namespace Workbench.Debug;

/// <param name="NextPath">新しい試合が始まるたびに呼び、その試合を残すファイルの場所を決める。</param>
public sealed record RecordingOptions(Func<string> NextPath, bool Screen)
{
    /// <summary>あとで画面を描き直すための値も残す。</summary>
    public bool Scene { get; init; } = !Screen;

    /// <summary>頼まれた時から終わるまで、試合の外 (タイトルやキャラセレクトなど) も含めて、1つのファイルに残す。試合の外では、値が空になる。</summary>
    public bool Whole { get; init; }
}

/// <param name="ExitCode">MUGENの終了コード。動いたまま記録を止めた場合は null。</param>
/// <param name="LostScreens">画面だけが取れなかったフレーム数 (最小化など)。データは残っている。</param>
/// <param name="MaxHoldMs">1フレームでMUGENを待たせた最長時間。</param>
public sealed record RecordingSummary(int Frames, int LostScreens, uint? ExitCode, double AverageHoldMs, double MaxHoldMs, int PeakQueue);

/// <summary>1試合の全フレームのデータと画面を、欠けないようにファイルへ残す。見張りのスレッドだけで使う。</summary>
internal sealed class MatchRecorder : IDisposable
{
    private const int KeyInterval = 60, MaxFaults = 20;

    private readonly RecordingWriter _writer;
    private readonly ScreenCapture? _capture;
    private readonly SoundTrack? _sound;
    private readonly bool _scene;
    private FramePages? _lastFrame;
    private readonly HashSet<uint> _named = [];
    private int _frames, _lostScreens, _faults;
    private double _total, _max;
    private bool _closed;

    public string Path { get; }
    /// <summary>試合の外も含めて残す。</summary>
    public bool IsWhole { get; init; }
    public RecordingInfo Info { get; private set; }

    /// <summary>最後に残したフレーム。これより前の時間になったら、別の試合が始まっている。</summary>
    public int LastTime { get; private set; } = -1;

    public MatchRecorder(string path, int pid, bool screen, bool scene, GameSnapshot? first, string? engine = null)
    {
        Path = path;
        _writer = new RecordingWriter(path);
        _scene = scene;
        _capture = screen ? new ScreenCapture(pid) : null;
        // WinMUGENの音は、値と一緒に残る番号から鳴らせる。
        if (engine is not null) _sound = new SoundTrack(pid, clip => _writer.Add(RecordKind.Sound, true, LastTime, () => clip));
        Info = new RecordingInfo(DateTime.Now, Side(first, 1), Side(first, 2), screen, HasScene: scene, IsRaw: screen, Engine: engine);
        // 途中でこのツールが終わっても一覧に出せるよう、先に書いておく。
        Info.Save(path);
    }

    private static string Side(GameSnapshot? game, int side) => string.Join(" + ", game?.Entities.Where(e => e.Side == side && !e.IsHelper).Select(e => e.Name) ?? []);

    /// <summary>残したフレームの数。</summary>
    public int Frames => _frames;

    /// <summary>書き込みが済んでいない件数。</summary>
    public int Pending => _writer.Pending;
    public void Flush() => _writer.Flush();

    public GameSnapshot? AddFrame(MemoryView memory, int time)
    {
        var start = Stopwatch.GetTimestamp();
        var snapshot = AddData(memory, RecordKind.Frame, time);
        if (snapshot is not null)
        {
            // 試合の外から始めた記録では、最初の試合の名前を一覧に出す。
            if ((Info.Side1.Length == 0 || Info.Side2.Length == 0) && (Side(snapshot, 1), Side(snapshot, 2)) is var (one, two) && (one, two) != (Info.Side1, Info.Side2)) (Info = Info with { Side1 = one, Side2 = two }).Save(Path);
            KeepNames(snapshot);
        }
        if (_capture is not null) AddScreen(time);
        _sound?.AddFrame(_frames, start);
        (LastTime, _frames) = (time, _frames + 1);
        var ms = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        _total += ms;
        _max = Math.Max(_max, ms);
        return snapshot;
    }

    /// <summary>CMDはあとから書き換えられるので、今の名前を控えておく。</summary>
    private void KeepNames(GameSnapshot game)
    {
        foreach (var e in game.Entities)
        {
            if (e.Detail is not { } detail || !_named.Add(detail.Character) || detail.CommandNames() is not { Length: > 0 } names) continue;
            Info = Info with { Commands = new(Info.Commands ?? []) { [detail.Character] = names } };
            Info.Save(Path);
        }
    }

    /// <summary>フレームの処理の途中で起きたことと、その時の値。</summary>
    public void AddProblem(MemoryView memory, int time, RecordedEvent item)
    {
        if (_faults++ >= MaxFaults) return;
        AddEvent(time, item);
        AddData(memory, RecordKind.Fault, time);
    }

    /// <summary>この試合で起きた異常。一覧に出す。</summary>
    public void Mark(ProblemKind problem)
    {
        Info = Info with { Problem = problem };
        Info.Save(Path);
    }

    public RecordingSummary Summary(uint? exit) => new(_frames, _lostScreens, exit, _total / Math.Max(1, _frames), _max, _writer.PeakQueue);

    private GameSnapshot? AddData(MemoryView memory, RecordKind kind, int time)
    {
        var frame = new FramePages(memory.Raw, before: _lastFrame) { CommandNames = memory.CommandNames };
        var view = memory.Over(frame);
        var snapshot = new SnapshotReader(view, keep: true).Read(); // 値を読むのに必要な場所がすべて写し取られる
        // 音と絵のための場所がおかしくても、値の記録は続ける。
        try { new SoundReader(view).Read(); if (_scene) new SceneReader(view).Draw(); }
        catch (Exception e) when (e is ArgumentException or IndexOutOfRangeException or OverflowException) { }
        frame.Close();
        var previous = _frames % KeyInterval == 0 ? null : _lastFrame;
        _lastFrame = frame;
        _writer.Add(kind, previous is null, time, () => frame.Encode(previous));
        return snapshot;
    }

    private void AddScreen(int time)
    {
        if (_capture!.Capture() is not { } image)
        {
            _lostScreens++;
            return;
        }
        _writer.AddScreen(time, _frames, image);
    }

    public void AddEvent(int time, RecordedEvent item) => _writer.Add(RecordKind.Event, true, time, () => JsonSerializer.SerializeToUtf8Bytes(item));

    /// <summary>画面の写し取りは、始めたスレッドで片付ける必要がある。</summary>
    public void StopCapture() => _capture?.Dispose();

    /// <summary>残りを書き終えるまで待つ。</summary>
    /// <exception cref="RecordingWriteException">書き込めなかったものがある。</exception>
    public void Dispose()
    {
        if (_closed) return;
        _closed = true;
        StopCapture();
        try
        {
            try { _sound?.Dispose(); }
            finally { _writer.Dispose(); }
        }
        finally { (Info with { Frames = _frames, Kept = RecordingInfo.Load(Path)?.Kept ?? false }).Save(Path); }
    }
}
