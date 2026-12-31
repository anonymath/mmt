using System.IO;
using System.Text.Json;
using System.Windows.Threading;
using Workbench.Debug;

namespace Workbench.App;

/// <summary>連続対戦の始め方。</summary>
public sealed record LeagueOptions
{
    /// <summary>上から順に行う試合。</summary>
    public List<MatchSetup> Matches { get; init; } = [];
    public bool Retry { get; init; } = true;
    /// <summary>1試合の上限 (分)。null なら打ち切らない。</summary>
    public int? Limit { get; init; } = 10;
    public bool Fast { get; init; }
    /// <summary>試合が終わるたびにMUGENを起動し直す。偽なら、同じMUGENのまま続ける。落ちた時などは、どちらでも起動し直す。</summary>
    public bool Restart { get; init; } = true;
}

/// <summary>対戦の設定を、一覧に出すための言葉。</summary>
internal static class MatchSetups
{
    /// <summary>「名前/名前.def」は名前だけにする。</summary>
    public static string Short(string character) => character.Split('/') is [.., var folder, var def] && def.Equals(folder + ".def", StringComparison.OrdinalIgnoreCase) ? folder : character;

    /// <summary>1人なら場所のまま、タッグなら名前を並べる。</summary>
    public static string Side(PlayerSetup player, PlayerSetup? partner) => partner is null ? player.Character : $"{Short(player.Character)} + {Short(partner.Character)}";
}

/// <summary>Unknown は、勝敗が決まる前にMUGENが終わったもの。</summary>
public enum LeagueOutcome { Waiting, Side1, Side2, Draw, Failed, Cut, Unknown }

public sealed class LeagueMatch
{
    public required string A { get; init; }
    public required string B { get; init; }
    /// <summary>β15までの結果では null。その時は、全部の試合で同じだった設定を使う。</summary>
    public MatchSetup? Setup { get; init; }
    public LeagueOutcome Outcome { get; set; }
    public string Score { get; set; } = "";
    /// <summary>落ちた回数。</summary>
    public int Failures { get; set; }
    /// <summary>最後に落ちた時の説明。再試合で勝敗が決まっても残す。</summary>
    public string? Error { get; set; }
    public string? Recording { get; set; }
    /// <summary>このツールの何回目の起動か。エラー解析の一覧と結び付ける。</summary>
    [System.Text.Json.Serialization.JsonIgnore] public List<int> Runs { get; } = [];
}

/// <summary>Stage、Rounds、Time は、β15までの結果を続きから再開する時だけ使う。</summary>
public sealed record League(LeagueOptions Options, string Stage, int Rounds, int? Time, List<LeagueMatch> Matches);

/// <summary>試合を順に行う。落ちた時はMUGENを起動し直すので、どれかが落ちても続けられる。</summary>
public sealed class LeagueRunner
{
    private readonly MatchHost _match;
    private readonly string _path, _log;
    private readonly DispatcherTimer _clock;
    private MugenInstall? _install;
    private int _seconds, _waited, _ending, _restarts;
    private bool _isOurs, _isCut;

    public LeagueRunner(MatchHost match, string path)
    {
        (_match, _path, _log) = (match, path, Path.ChangeExtension(path, ".log"));
        try { if (File.Exists(path)) League = JsonSerializer.Deserialize<League>(File.ReadAllText(path)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { }
        _clock = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _clock.Tick += (_, _) => Watch();
        match.Ended += OnEnded;
        match.Finished += OnEnded;
        match.Errors.Failed += entry =>
        {
            if (League?.Matches.Find(m => m.Runs.Contains(entry.Run)) is not { } failed) return;
            failed.Error = entry.ToText();
            Save();
        };
    }

    public League? League { get; private set; }
    public LeagueMatch? Current { get; private set; }
    public bool IsRunning => _install is not null;
    public bool CanResume => !IsRunning && League is { } l && l.Matches.Exists(m => m.Outcome == LeagueOutcome.Waiting);

    /// <summary>始められなかった、または結果を残せなかった理由。</summary>
    public string? Problem { get; private set; }
    public event Action? Changed;
    /// <summary>最後の試合まで終わった。途中でやめた時や、始められなかった時は起きない。</summary>
    public event Action? Completed;

    public void Start(MugenInstall install, League league)
    {
        Stop();
        League = league;
        Resume(install);
    }

    public void Resume(MugenInstall install)
    {
        if (!CanResume) return;
        _install = install;
        _clock.Start();
        Next();
    }

    public long Bytes => File.Exists(_path) ? new FileInfo(_path).Length : 0;

    /// <summary>結果のファイルの大きさの上限。</summary>
    public long Limit { get; set; } = 100_000_000;

    /// <summary>上限を超えていたら、古い試合の結果から消す。まだの試合は消さない。</summary>
    /// <param name="dry">消さずに、消える量だけを調べる。</param>
    /// <returns>消した量。</returns>
    public long Prune(long maxBytes, bool dry = false)
    {
        if (League is null) return 0;
        var (over, gone, count) = (JsonSerializer.SerializeToUtf8Bytes(League).Length - maxBytes, 0L, 0);
        var done = League.Matches.Where(m => m.Outcome != LeagueOutcome.Waiting).ToList();
        while (gone < over && count < done.Count) gone += JsonSerializer.SerializeToUtf8Bytes(done[count++]).Length + 1;
        if (dry || count == 0) return gone;
        foreach (var match in done.Take(count)) League.Matches.Remove(match);
        Save();
        return gone;
    }

    /// <summary>結果を消す。</summary>
    /// <returns>対戦の途中で消せなければ偽。</returns>
    public bool Clear()
    {
        if (IsRunning) return false;
        try { File.Delete(_path); File.Delete(_log); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
        (League, Problem) = (null, null);
        Changed?.Invoke();
        return true;
    }

    /// <summary>今の試合をやめて、次へ進まない。やめた試合は、再開した時に始めからやり直す。</summary>
    public void Stop()
    {
        if (!IsRunning) return;
        Finish();
        _match.Stop();
    }

    private void Finish()
    {
        _clock.Stop();
        (_install, Current) = (null, null);
        Save();
    }

    private void Next()
    {
        (_seconds, _waited, _ending, _isOurs, _isCut) = (0, 0, 0, false, false);
        Current = League!.Matches.Find(m => m.Outcome == LeagueOutcome.Waiting);
        if (Current is null)
        {
            Finish();
            if (_match.State != MatchState.Idle) _match.Stop();
            Completed?.Invoke();
            return;
        }
        // 前の試合の勝敗を、今の試合のものと取り違えない。
        try { Directory.CreateDirectory(Path.GetDirectoryName(_log)!); File.Delete(_log); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Fail(e.Message); return; }
        var setup = SetupOf(Current);
        if (_match.CanContinue && !League.Options.Restart) _match.Continue(_install!, setup);
        else _match.Start(_install!, setup, log: _log, fast: League.Options.Fast, chain: !League.Options.Restart);
        Current.Runs.Add(_match.Run);
        if (_match.State == MatchState.Idle) { Fail(_match.Message?.ToString()); return; }
        Save();
    }

    /// <summary>先取する数を決めていない試合は終わらないので、1にする。</summary>
    private MatchSetup SetupOf(LeagueMatch match)
        => match.Setup is { } setup ? setup with { Rounds = setup.Rounds ?? 1 } : new(new(match.A, 1, IsAi: true), new(match.B, 2, IsAi: true), League!.Stage, League.Rounds, Time: League.Time);

    private void Fail(string? problem)
    {
        Finish();
        Problem = problem;
        Changed?.Invoke();
    }

    /// <summary>1秒ごと。エラー画面や固まったままのもの、長すぎるものを終わらせる。</summary>
    private void Watch()
    {
        if (Current is null || _match.State == MatchState.Idle) return;
        // MUGENが前面になるのを待っている。起動し直せば、裏のままでも始まる。
        if (_match.NeedsFront) { if (++_waited >= 10 && _restarts++ < 3) End(); return; }
        if (_match.HasNewError || _match.Message?.Key == "Match_Dialog")
        {
            Current.Error ??= _match.Message?.ToString();
            // エラー解析が場所を調べ終えるのを待つ。
            if (++_ending >= 2) End();
            return;
        }
        if (_match.IsPaused || ++_seconds < League!.Options.Limit * 60 || League.Options.Limit is null) return;
        _isCut = true;
        End();

        void End() { _isOurs = true; _match.Stop(); }
    }

    private void OnEnded()
    {
        if (Current is not { } match) return;
        var said = _match.Message?.Key;
        // 試合の欄で終わらせた。
        if (_match.WasStopped && !_isOurs) { Finish(); return; }
        if (_match.HasNewError || _ending > 0 || said is "Match_Crashed" or "Match_Dialog")
        {
            match.Failures++;
            if (said != "Match_Ended") match.Error ??= _match.Message?.ToString();
            match.Recording = _match.LastRecording;
            if (!League!.Options.Retry || match.Failures > 1) match.Outcome = LeagueOutcome.Failed;
        }
        else if (!_isOurs || _isCut)
        {
            var result = MatchResult.Read(_log);
            match.Score = result.Rounds.Length > 0 ? result.Score : "";
            match.Outcome = _isCut ? LeagueOutcome.Cut : result.Winner(SetupOf(match).Rounds!.Value) switch { 1 => LeagueOutcome.Side1, 2 => LeagueOutcome.Side2, 0 => LeagueOutcome.Draw, _ => LeagueOutcome.Unknown };
            // 落ちた時の記録を、再試合の記録で置き換えない。
            if (match.Failures == 0) match.Recording = _match.LastRecording;
            _restarts = 0;
        }
        Next();
    }

    private void Save()
    {
        if (Prune(Limit) > 0) return; // 消したあとの中身が、もう書かれている
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            File.WriteAllText(_path + ".tmp", JsonSerializer.Serialize(League));
            File.Move(_path + ".tmp", _path, overwrite: true);
            Problem = null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Problem = e.Message; }
        Changed?.Invoke();
    }
}
