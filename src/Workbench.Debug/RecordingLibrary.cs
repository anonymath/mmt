using System.Text.Json;

namespace Workbench.Debug;

/// <summary>記録の一覧に出す内容。記録と同じ名前の .json に置く。</summary>
/// <param name="Frames">書き終えていない記録では null。</param>
/// <param name="HasScene">画面を描き直すための値もある。</param>
/// <param name="Problem">その試合で起きた異常。</param>
/// <param name="Kept">自動で消さない。</param>
/// <param name="IsRaw">画面が劣化なしのままで、まだ動画にしていない。</param>
public sealed record RecordingInfo(DateTime Started, string Side1, string Side2, bool HasScreens, int? Frames = null, ProblemKind? Problem = null, bool Kept = false, Dictionary<uint, string[]>? Commands = null, bool HasScene = false, bool IsRaw = false, string? Engine = null)
{
    public static string PathOf(string recording) => System.IO.Path.ChangeExtension(recording, ".json");

    /// <summary>一覧のための控えなので、書けなくても記録は続ける。</summary>
    public void Save(string recording)
    {
        try { File.WriteAllText(PathOf(recording), JsonSerializer.Serialize(this)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    public static RecordingInfo? Load(string recording)
    {
        try { return JsonSerializer.Deserialize<RecordingInfo>(File.ReadAllText(PathOf(recording))); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { return null; }
    }
}

/// <param name="RawShare">動画にする前の大きさが、した後の何倍あるか。</param>
public sealed record StoredRecording(string Path, long Bytes, RecordingInfo Info, int RawShare = 8)
{
    /// <summary>上限と比べる時の大きさ。動画にする前の記録は何倍もあるので、そのまま数えると、ほかの記録が消えてしまう。</summary>
    public long Counted => Info.IsRaw ? Bytes / RawShare : Bytes;
}

/// <summary>記録を置くフォルダー。合計が上限を超えたら、残す印のない古いものから消す。</summary>
/// <param name="rawShare">動画にする前の記録がある時だけ呼ぶ。</param>
public sealed class RecordingLibrary(string folder, Func<int>? rawShare = null)
{
    public const string Extension = ".mwrec";
    public string Folder => folder;

    /// <summary>新しい順。</summary>
    public List<StoredRecording> List()
    {
        if (!Directory.Exists(folder)) return [];
        var list = new List<StoredRecording>();
        foreach (var file in new DirectoryInfo(folder).EnumerateFiles("*" + Extension))
            if (RecordingInfo.Load(file.FullName) is { } info) list.Add(info.IsRaw && rawShare is not null ? new(file.FullName, file.Length, info, rawShare()) : new(file.FullName, file.Length, info));
        return [.. list.OrderByDescending(r => r.Info.Started)];
    }

    public string NextPath(long maxBytes)
    {
        Directory.CreateDirectory(folder);
        Prune(maxBytes);
        var name = DateTime.Now.ToString("yyyyMMdd-HHmmss", System.Globalization.CultureInfo.InvariantCulture);
        for (var i = 1; ; i++)
        {
            var path = Path.Combine(folder, name + (i == 1 ? "" : $"-{i}") + Extension);
            if (!File.Exists(path)) return path;
        }
    }

    /// <summary>何事もなく終わった試合から先に消し、異常が起きた試合はなるべく残す。最後の1つは、上限より大きくても残す。</summary>
    /// <param name="dry">消さずに、消える量だけを調べる。</param>
    /// <returns>消した量。</returns>
    public long Prune(long maxBytes, bool dry = false)
    {
        var all = List();
        var (total, gone) = (all.Sum(r => r.Counted), 0L);
        foreach (var r in all.Skip(1).Where(r => !r.Info.Kept).OrderBy(r => r.Info.Problem is not null).ThenBy(r => r.Info.Started))
        {
            if (total - gone <= maxBytes) break;
            if (dry || Delete(r)) gone += r.Counted;
        }
        return gone;
    }

    /// <summary>使用中で消せなければ偽。</summary>
    public static bool Delete(StoredRecording recording)
    {
        try
        {
            File.Delete(recording.Path);
            File.Delete(RecordingInfo.PathOf(recording.Path));
            File.Delete(recording.Path + RecordingConverter.Ready);
            File.Delete(recording.Path + RecordingConverter.Partial);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    public static void Keep(StoredRecording recording, bool on) => (recording.Info with { Kept = on }).Save(recording.Path);
}
