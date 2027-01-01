using System.Diagnostics;
using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Workbench.Debug;

namespace Workbench.App;

public enum FindKind { Hit, State, Helper, Problem, Condition, Variable }

/// <summary>グラフに出す1つの変数。</summary>
public sealed record WatchedValue(int PlayerId, string Name);

/// <summary>
/// 記録を1つ再生する。読み出しは専用のスレッドで行い、間に合わない時はコマを飛ばして時間を合わせる。
/// 公開している値は画面のスレッドだけで使う。
/// </summary>
public sealed class ReplayPlayer : IDisposable
{
    private readonly record struct Fact(int PlayerId, int State, bool IsHelper, int Damage, int Life);
    private readonly record struct Request(int Frame, double Rate, int Version);

    private readonly Recording _recording;
    private readonly SceneFiles _files;
    private readonly Dispatcher _ui;
    private readonly Thread _loader;
    private readonly AutoResetEvent _wake = new(false);
    private readonly CancellationTokenSource _stop = new();
    private readonly Lock _lock = new();
    private readonly Fact[]?[] _facts;
    private Request _request;
    private volatile bool _posted;
    private int _searches;
    private readonly ReplaySound _sound = new();

    public event Action? Changed;

    public string Path => _recording.Path;
    public int Count => _recording.Frames.Count;
    public bool HasScreens => _recording.HasScreens;
    /// <summary>描き直すのに見つからなかったファイル。</summary>
    public IReadOnlyCollection<string> Missing => HasScreens ? [] : _files.Missing;
    public int Frame { get; private set; } = -1;
    public GameSnapshot? Snapshot { get; private set; }
    public GameSnapshot? Previous { get; private set; }
    public BitmapSource? Screen { get; private set; }
    public bool IsPlaying { get; private set; }
    public double Rate { get; private set; } = 1;
    public double Volume { get => _sound.Volume; set => _sound.Volume = value; }

    /// <summary>落ちた時などの、処理の途中の値を見ている。</summary>
    public bool IsProblemFrame => Frame >= 0 && _recording.Frames[Frame].IsProblem;

    /// <summary>目印を調べ終わったか。長い記録では数秒かかる。</summary>
    public bool IsAnalyzed { get; private set; }

    public List<int> Hits { get; } = [];
    public List<int> Helpers { get; } = [];
    public List<int> Rounds { get; } = [];
    public List<int> Problems { get; }

    /// <summary>記録に出てきたキャラ。目印を調べ終わると入る。</summary>
    public List<ReplayTarget> Targets { get; private set; } = [];

    /// <summary>条件で探した結果。まだ探していなければ null。</summary>
    public List<FoundFrames>? Found { get; private set; }

    /// <summary>グラフに出している変数と、フレームごとの値。いなかったフレームは null。</summary>
    public WatchedValue? Watched { get; private set; }
    public EntityValue?[]? Series { get; private set; }

    /// <param name="frame">最初に見せるフレーム。null なら最後。</param>
    /// <exception cref="InvalidDataException">記録として読めない。</exception>
    public ReplayPlayer(string path, int? frame, Func<string, SceneFiles> files, Dispatcher ui)
    {
        _recording = new Recording(path);
        _files = files(_recording.EngineFolder);
        _ui = ui;
        _facts = new Fact[Count][];
        Problems = [.. _recording.Events.Where(e => e.Event.Kind is EventKind.Fault or EventKind.ErrorDialog or EventKind.Freeze).Select(e => Math.Min(Count - 1, e.Frame + 1)).Distinct()];
        _request = new(Math.Clamp(frame ?? Count - 1, 0, Count - 1), 0, 0);
        _loader = new Thread(Load) { IsBackground = true, Name = "Replay" };
        _loader.Start();
        _ = Analyze();
    }

    /// <summary>書き出すために選んだ区間 (両端を含む)。</summary>
    public (int From, int To)? Range { get; private set; }

    public void SelectRange(int from, int to)
    {
        (from, to) = (Math.Clamp(Math.Min(from, to), 0, Count - 1), Math.Clamp(Math.Max(from, to), 0, Count - 1));
        Range = (from, to);
        Changed?.Invoke();
    }

    public void ClearRange()
    {
        Range = null;
        Changed?.Invoke();
    }

    public void Seek(int frame)
    {
        IsPlaying = false;
        Ask(Math.Clamp(frame, 0, Count - 1), 0);
    }

    /// <summary>連打しても数が合うよう、表示中ではなく頼んだフレームから数える。</summary>
    public void Step(int by)
    {
        int from;
        lock (_lock) from = IsPlaying ? Frame : _request.Frame;
        Seek(from + by);
    }

    public void Play()
    {
        IsPlaying = true;
        // 最後まで見たあとは、最初から。
        Ask(Frame >= Count - 1 ? 0 : Math.Max(0, Frame), Rate);
        Changed?.Invoke();
    }

    public void Pause()
    {
        Seek(Frame);
        Changed?.Invoke();
    }

    public void SetRate(double rate)
    {
        Rate = rate;
        if (IsPlaying) Ask(Frame, rate);
    }

    private void Ask(int frame, double rate)
    {
        lock (_lock) _request = new(frame, rate, _request.Version + 1);
        _wake.Set();
    }

    private void Load()
    {
        var clock = Stopwatch.StartNew();
        var (active, shown, heard) = (new Request(-1, 0, -1), -1, -1);
        while (!_stop.IsCancellationRequested)
        {
            Request request;
            lock (_lock) request = _request;
            if (request.Version != active.Version)
            {
                active = request;
                heard = active.Frame - 1;
                _sound.Silence();
                clock.Restart();
            }
            var frame = Math.Min(Count - 1, active.Frame + (int)(clock.Elapsed.TotalSeconds * 60 * active.Rate));
            if (frame == shown && active.Rate == 0) { _wake.WaitOne(); continue; }
            // 画面側が前の1枚を出し終えるまで、次を渡さない。
            if (frame == shown || _posted) { _wake.WaitOne(4); continue; }
            shown = frame;
            // コマを飛ばしても、音は飛ばさない。
            while (active.Rate > 0 && heard < frame) Hear(++heard, heard == active.Frame, active.Rate);
            var (snapshot, previous, screen) = (_recording.ReadSnapshot(frame), frame > 0 ? _recording.ReadSnapshot(frame - 1) : null, ToBitmap(_recording.HasScreens ? _recording.ReadScreen(frame) : _recording.ReadScene(frame, _files)));
            _posted = true;
            var version = active.Version;
            _ui.BeginInvoke(() =>
            {
                _posted = false;
                if (_stop.IsCancellationRequested) return;
                (Frame, Snapshot, Previous, Screen) = (frame, snapshot, previous, screen);
                bool isLatest;
                lock (_lock) isLatest = version == _request.Version;
                if (IsPlaying && isLatest && frame == Count - 1) Seek(frame);
                Changed?.Invoke();
            });
        }
        _sound.Dispose();
        _recording.Dispose();
    }

    private void Hear(int frame, bool isFirst, double rate)
    {
        // 続きが途切れないよう、少し先の音も渡しておく。
        if (_recording.HasSound) _sound.Follow(_recording.ReadSound(frame), _recording.ReadSound(Math.Min(Count - 1, frame + 30)), frame, rate, isFirst);
        else _sound.Advance(frame, _recording.ReadSounds(frame, _files), isFirst);
    }

    private static BitmapSource? ToBitmap(ScreenImage? image)
    {
        if (image is null) return null;
        var bitmap = BitmapSource.Create(image.Width, image.Height, 96, 96, PixelFormats.Bgr565, null, image.Pixels, (image.Width * 2 + 3) / 4 * 4);
        bitmap.Freeze();
        return bitmap;
    }

    // ---- 目印と検索 ----

    /// <summary>全フレームを裏で読む。閉じられたら途中でやめ、偽を返す。</summary>
    private async Task<bool> Visit(Action<int, GameSnapshot> visit)
    {
        // 再生中にファイルを閉じないよう、別に開く。
        try
        {
            return await Task.Run(() =>
            {
                using var recording = new Recording(Path);
                recording.VisitAll((i, game) => { if (i < Count) visit(i, game); }, _stop.Token);
                return true;
            });
        }
        catch (Exception e) when (e is OperationCanceledException or IOException or InvalidDataException) { return false; }
    }

    private async Task Analyze()
    {
        var rounds = new int[Count];
        var targets = new System.Collections.Concurrent.ConcurrentDictionary<ReplayTarget, bool>();
        if (!await Visit((i, game) =>
        {
            _facts[i] = [.. game.Entities.Select(e => new Fact(e.PlayerId, e.StateNo, e.IsHelper, e.Damage, e.Life))];
            rounds[i] = game.RoundNo;
            foreach (var e in game.Entities) targets.TryAdd(ReplayTarget.Of(e), true);
        })) return;
        for (var i = 1; i < Count; i++)
        {
            if (_facts[i] is not { } now || _facts[i - 1] is not { } before) continue;
            if (rounds[i] != rounds[i - 1]) Rounds.Add(i);
            var (hit, helper) = (false, false);
            foreach (var e in now)
            {
                var at = Array.FindIndex(before, b => b.PlayerId == e.PlayerId);
                // ヒットポーズの間はダメージが残り続けるので、入った瞬間だけを数える。
                hit |= e.Damage != 0 && (at < 0 || before[at].Damage != e.Damage || before[at].Life != e.Life);
                helper |= e.IsHelper && at < 0;
            }
            if (hit) Hits.Add(i);
            if (helper) Helpers.Add(i);
        }
        Targets = [.. targets.Keys.OrderBy(t => t.IsHelper).ThenBy(t => t.IsHelper ? t.Side : 0).ThenBy(t => t.Number).ThenBy(t => t.Name, StringComparer.Ordinal)];
        IsAnalyzed = true;
        Changed?.Invoke();
    }

    /// <summary>1キャラのステートの移り変わり。始まりのフレームと番号。いない間は null。</summary>
    public List<(int Start, int? State)> StatesOf(int playerId)
    {
        var list = new List<(int, int?)>();
        if (!IsAnalyzed) return list;
        for (var i = 0; i < Count; i++)
        {
            int? state = null;
            foreach (var e in _facts[i] ?? []) if (e.PlayerId == playerId) state = e.State;
            if (list.Count == 0 || list[^1].Item2 != state) list.Add((i, state));
        }
        return list;
    }

    /// <summary>同じ変数を選び直すと、グラフを消す。</summary>
    public async Task Watch(WatchedValue value)
    {
        Series = null;
        Watched = Watched == value ? null : value;
        Changed?.Invoke();
        if (Watched is null) return;
        var series = new EntityValue?[Count];
        if (!await Visit((i, game) =>
        {
            if (MatchHost.Find(game, value.PlayerId) is not { } entity) return;
            series[i] = EntityValue.Find(value.Name, entity, game);
        }) || Watched != value) return;
        Series = series;
        Changed?.Invoke();
    }

    /// <summary>条件が成り立つフレームを全部探し、Found に入れる。</summary>
    public async Task Search(ReplayTarget target, StopCondition condition)
    {
        var turn = ++_searches;
        var search = new ReplaySearch(target, condition, Count);
        if (await Visit(search.Visit) && turn == _searches) Found = search.Found();
    }

    /// <summary>次 (direction が1) か前 (-1) の、探しているフレーム。なければ null。</summary>
    public int? Find(FindKind kind, int direction, int playerId)
    {
        IEnumerable<int> found = kind switch
        {
            FindKind.Hit => Hits,
            FindKind.Helper => Helpers,
            FindKind.Problem => Problems,
            FindKind.State => StatesOf(playerId).Skip(1).Select(s => s.Start),
            FindKind.Condition => (Found ?? []).Select(f => f.Start),
            _ => Series is { } s ? Enumerable.Range(1, Count - 1).Where(i => s[i] != s[i - 1]) : [],
        };
        return direction > 0 ? found.Where(i => i > Frame).Cast<int?>().FirstOrDefault() : found.Where(i => i < Frame).Cast<int?>().LastOrDefault();
    }

    public void Dispose()
    {
        _stop.Cancel();
        _wake.Set();
    }
}
