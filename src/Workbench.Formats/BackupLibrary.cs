using System.Text.RegularExpressions;

namespace Workbench.Formats;

/// <summary>全部のキャラのバックアップ。β3までの、ファイルのまま写した控えも扱う。</summary>
public sealed partial class BackupLibrary(string root)
{
    /// <summary>キャラごとのバックアップのファイル。</summary>
    public List<CharacterBackup> Packs() => Directory.Exists(root) ? [.. Directory.EnumerateFiles(root, "*" + CharacterBackup.Extension).Select(f => new CharacterBackup(f))] : [];

    /// <summary>件数と容量。</summary>
    public (int Count, long Bytes) Measure()
    {
        var (old, packs) = (List(), Packs());
        return (old.Count + packs.Sum(p => p.Entries().Count), old.Sum(f => f.Length) + packs.Concat(Damaged()).Sum(p => new FileInfo(p.Path).Length));
    }

    /// <summary>途中が壊れていたので、よけておいたもの。</summary>
    private List<CharacterBackup> Damaged() => Directory.Exists(root) ? [.. Directory.EnumerateFiles(root, "*" + CharacterBackup.Extension + ".damaged").Select(f => new CharacterBackup(f))] : [];

    /// <summary>β3までの控え。古い順。</summary>
    private List<FileInfo> List()
    {
        if (!Directory.Exists(root)) return [];
        var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true };
        return [.. new DirectoryInfo(root).EnumerateFiles("*", options).Where(f => Stamp().IsMatch(f.Name)).OrderBy(f => Stamp().Match(f.Name).Groups[1].Value, StringComparer.Ordinal)];
    }

    /// <summary>合計が上限を超えていたら、古いものから消す。キャラ全体の最新と、どのファイルも最後の1つは残す。</summary>
    /// <param name="dry">消さずに、消える量だけを見積もる。</param>
    /// <returns>消した量。</returns>
    public long Prune(long maxBytes, bool dry = false)
    {
        var (old, packs) = (List(), Packs());
        var total = old.Sum(f => f.Length) + packs.Sum(p => new FileInfo(p.Path).Length);
        if (total <= maxBytes) return 0;
        // 保存のたびに書き直さなくて済むように、少し余分に減らす。
        var goal = total - maxBytes / 10 * 9;
        var trims = packs.ConvertAll(p => (Folder: p.Path[..^CharacterBackup.Extension.Length], Trim: new CharacterBackup.Trimmer(p)));
        // Files は、その控えが最後の1つになるかもしれないファイル。
        List<(DateTime Time, List<string> Files, bool IsKept, Func<long> Drop)> all = [];
        foreach (var file in old)
            all.Add((file.LastWriteTime, [Original(file)], false, () => file.Length is var size && (dry || Delete(file)) ? size : 0));
        foreach (var (folder, trim) in trims)
        {
            var entries = trim.Entries;
            var last = entries.FindLast(e => e.Kind == BackupKind.Character);
            foreach (var entry in entries)
                all.Add((entry.Time, entry.Kind == BackupKind.Character ? [] : entry.Files.ConvertAll(f => FileBackup.OldPlace(folder, f.Name)), entry == last, () => trim.Drop(entry)));
            // 最新のキャラ全体に入っているファイルは、それが最後の1つになる。
            if (last is not null) all.Add((last.Time, last.Files.ConvertAll(f => FileBackup.OldPlace(folder, f.Name)), true, () => 0));
        }
        all.Sort((a, b) => a.Time.CompareTo(b.Time));
        Dictionary<string, int> latest = new(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < all.Count; i++) foreach (var name in all[i].Files) latest[name] = i;
        var gone = 0L;
        for (var i = 0; i < all.Count && gone < goal; i++)
            if (!all[i].IsKept && !all[i].Files.Exists(f => latest[f] == i)) gone += all[i].Drop();
        if (!dry)
            foreach (var (_, trim) in trims)
                try { trim.Apply(); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException) { } // 使用中か、壊れている。次の時に減らす
        return gone;
    }

    /// <returns>使用中などで消せなかった数。</returns>
    public int Clear()
    {
        var left = List().Concat(Packs().Concat(Damaged()).Select(p => new FileInfo(p.Path))).Count(f => !Delete(f));
        if (!Directory.Exists(root)) return left;
        // 空になったフォルダーだけを、奥から消す。
        foreach (var folder in Directory.GetDirectories(root, "*", SearchOption.AllDirectories).OrderByDescending(d => d.Length))
        {
            try { if (!Directory.EnumerateFileSystemEntries(folder).Any()) Directory.Delete(folder); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        return left;
    }

    private static string Original(FileInfo file) => Path.Combine(file.DirectoryName!, Stamp().Replace(file.Name, "$2"));

    private static bool Delete(FileInfo file)
    {
        try { file.Delete(); return true; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    [GeneratedRegex(@"\.(\d{8}-\d{6}-\d{3})(\.[^.]*)?$")] private static partial Regex Stamp();
}
