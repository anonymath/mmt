using System.IO;
using Workbench.Debug;
using Workbench.Formats;

namespace Workbench.App;

/// <summary>使っているうちにたまるもの。量を調べ、上限に収め、まとめて消す。</summary>
public sealed class Storage(AppSettings settings, MatchHost match, LeagueRunner league, HistoryStore history)
{
    /// <summary>種類。並びは設定の画面での順。</summary>
    public enum Kind { Recordings, Backups, History, League, Screen }

    /// <summary>記録が減ったので、一覧を作り直す。</summary>
    public event Action? Changed;

    /// <summary>動画にすると、CPUではおよそ12分の1、ハードウェアでは7.5分の1になる (実測)。少し大きめに見込む。</summary>
    public RecordingLibrary Recordings => new(settings.RecordingPlace, () => !settings.CompressRecordings ? 1 : settings.HardwareVideo && RecordingConverter.HardwareName is not null ? 7 : 10);
    public BackupLibrary Backups => new(settings.BackupPlace);
    private long RecordingLimit => settings.RecordingLimitMb * 1_000_000L;

    /// <summary>上限を変えた時に、古いものから消える量。画面のログだけは件数。</summary>
    public long Excess(Kind kind, int limitMb) => kind switch
    {
        Kind.Recordings => Recordings.Prune(limitMb * 1_000_000L, dry: true),
        Kind.Backups => Backups.Prune(limitMb * 1_000_000L, dry: true),
        Kind.League => league.Prune(limitMb * 1_000_000L, dry: true),
        Kind.Screen => Math.Max(0, match.Log.Items.Count - limitMb) + Math.Max(0, match.Errors.Items.Count - limitMb),
        _ => history.Prune(limitMb * 1_000_000L, dry: true),
    };

    private string Rescued => Path.Combine(settings.StatePlace, "rescued");
    /// <summary>画面の一覧。画面のスレッドで数える。</summary>
    public int ScreenCount => match.Log.Items.Count + match.Errors.Items.Count;

    /// <summary>件数と容量。ファイルを数えるので、裏で呼ぶ。</summary>
    public (int Count, long Bytes) Measure(Kind kind)
    {
        try
        {
            switch (kind)
            {
                case Kind.Recordings:
                    var recordings = Recordings.List();
                    return (recordings.Count, recordings.Sum(r => r.Bytes + RecordingConverter.ReadyBytes(r.Path)));
                case Kind.Backups:
                    var (backups, rescued) = (Backups.Measure(), RescuedFiles().ToList());
                    return (backups.Count + rescued.Count, backups.Bytes + rescued.Sum(f => f.Length));
                case Kind.History: return history.Measure();
                default:
                    return (league.League?.Matches.Count(m => m.Outcome != LeagueOutcome.Waiting) ?? 0, league.Bytes);
            }
        }
        // 数えている間に消えたファイル。
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return (0, 0); }
    }

    private IEnumerable<FileInfo> RescuedFiles() => Directory.Exists(Rescued) ? new DirectoryInfo(Rescued).EnumerateFiles("*", SearchOption.AllDirectories) : [];

    /// <param name="withKept">「残す」を付けた記録も消す。</param>
    /// <returns>使用中などで消せなかった数。</returns>
    public int Clear(Kind kind, bool withKept)
    {
        switch (kind)
        {
            case Kind.Recordings:
                var chosen = Recordings.List().Where(r => withKept || !r.Info.Kept).ToList();
                if (match.Replay is { } replay && chosen.Exists(r => r.Path == replay.Path)) match.CloseReplay();
                var left = chosen.Count(r => !RecordingLibrary.Delete(r));
                Changed?.Invoke();
                return left;
            case Kind.Backups:
                var rest = Backups.Clear();
                try { if (Directory.Exists(Rescued)) Directory.Delete(Rescued, recursive: true); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { rest++; }
                return rest;
            case Kind.History: return history.Clear();
            case Kind.League:
                return league.Clear() ? 0 : 1;
            default:
                match.Log.Clear();
                match.Errors.Clear();
                return 0;
        }
    }

    /// <summary>試合が終わった時と、保存した時に、上限に収める。</summary>
    public void PruneRecordings()
    {
        var (library, limit) = (Recordings, RecordingLimit);
        Task.Run(() => library.Prune(limit)).ContinueWith(_ => Changed?.Invoke(), TaskScheduler.FromCurrentSynchronizationContext());
    }

    /// <summary>今の記録を続けると上限を超えそうか。ファイルを数えるので、裏で呼ぶ。</summary>
    public bool IsNearLimit(string recording)
    {
        try
        {
            // 一覧の大きさは、書いている途中のファイルでは古いことがあるので、開き直して調べる。まだ書いていない約10秒分は、余裕で見込む。
            var used = Recordings.List().Sum(r => (r.Path == recording ? r with { Bytes = new FileInfo(recording).Length } : r).Counted);
            return used >= RecordingLimit - Math.Max(RecordingLimit / 20, 3_000_000);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    // ---- 録画式の画面を動画にする ----

    private readonly CancellationTokenSource _closing = new();
    private bool _isConverting;
    private CancellationTokenSource? _current;
    /// <summary>前に動かした時に縮め終えて、置き換えを待っている記録。</summary>
    private HashSet<string>? _fromBefore;
    private string? _working;

    /// <summary>今、動画にしている記録と、終わった割合。</summary>
    public (string Path, double Done)? Converting { get; private set; }
    public event Action? ConvertingChanged;

    public void StopConverting() => _closing.Cancel();

    /// <summary>まだ動画にしていない記録を、古い順に全部、裏で動画にする。前に途中で閉じた時の残りもする。</summary>
    public async void ConvertRecordings()
    {
        // 起動した時に、最初の1回が呼ばれる。
        _fromBefore ??= [.. Recordings.List().Where(r => RecordingConverter.IsReady(r.Path)).Select(r => r.Path)];
        if (!settings.CompressRecordings) { _current?.Cancel(); return; }
        if (_isConverting) return;
        _isConverting = true;
        bool Replaces(string path) => settings.ReplaceRecordings || _fromBefore.Contains(path);
        var failed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        while (!_closing.IsCancellationRequested && settings.CompressRecordings)
        {
            var library = Recordings;
            var waiting = await Task.Run(() => { try { return library.List().Where(r => r.Info.IsRaw && !failed.Contains(r.Path) && (Replaces(r.Path) || !RecordingConverter.IsReady(r.Path))).Select(r => r.Path).Reverse().ToList(); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return []; } });
            if (waiting.Count == 0) break;
            var isDone = false;
            foreach (var path in waiting)
            {
                var progress = new Progress<double>(done => { if (_working == path) Show((path, done)); });
                _working = path;
                using var current = _current = CancellationTokenSource.CreateLinkedTokenSource(_closing.Token);
                try { isDone |= await Task.Run(() => RecordingConverter.Convert(path, ((IProgress<double>)progress).Report, current.Token, settings.HardwareVideo, Replaces(path))); }
                // 元の記録は残っていて、そのまま見られる。次に開いた時に、もう一度する。
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or DllNotFoundException) { failed.Add(path); }
                (_working, _current) = (null, null);
                Show(null);
                if (_closing.IsCancellationRequested) return;
                if (!settings.CompressRecordings) break;
            }
            if (isDone) PruneRecordings();
            // 残りは、記録している途中か、再生中のもの。
            else await Task.Delay(3000);
        }
        _isConverting = false;

        void Show((string, double)? now) { Converting = now; ConvertingChanged?.Invoke(); }
    }

    /// <summary>連続対戦の結果と画面のログを、今の上限に合わせる。画面のスレッドで呼ぶ。</summary>
    public void PruneLists()
    {
        league.Prune(league.Limit = settings.LeagueLimitMb * 1_000_000L);
        (match.Log.Limit, match.Errors.Limit) = (Math.Max(1, settings.ScreenLimit), Math.Max(1, settings.ScreenLimit));
    }

    public void PruneHistory() => Task.Run(() => history.Prune(settings.HistoryLimitMb * 1_000_000L));

    public void PruneBackups()
    {
        var (library, limit) = (Backups, settings.BackupLimitMb * 1_000_000L);
        Task.Run(() => library.Prune(limit));
    }
}
