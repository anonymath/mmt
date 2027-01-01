using Workbench.Formats;
using static Workbench.Debug.WinMugenLayout;

namespace Workbench.Debug;

/// <summary>コマンドの名前。MUGENは読み込んだあと名前を捨てて番号だけを残すので、CMDから同じ順に引く。</summary>
internal sealed class CommandNames(MemoryView memory, string engineFolder)
{
    // shortcut: 読み直した時に住所も数も同じなら前の名前を使う。名前だけを書き換えて同じ場所に読み直された時は、試合を始め直すまで古い名前になる。
    private readonly Dictionary<(uint Character, uint Items, int Count), string[]> _known = [];

    /// <summary>CMDに書かれた順の名前。数が合わない (起動後に書き換えた) 時は空。</summary>
    public string[] Of(uint character, uint items, int count)
    {
        lock (_known)
        {
            if (_known.TryGetValue((character, items, count), out var names)) return names;
            return _known[(character, items, count)] = Load(character) is { } read && read.Length == count ? read : [];
        }
    }

    private string[]? Load(uint character) => new CharacterList(memory).DefOf(character) is { } def ? Load(engineFolder, def) : null;

    public static string[]? Load(string engineFolder, string def) => From(engineFolder, def, files => files.Named("cmd") is { } cmd ? [.. new CommandFile(files.Lines(cmd)).Commands.Select(c => c.Name)] : null);

    public static string[] Maps(string engineFolder, string def) => From(engineFolder, def, files => [.. files.MapNames()]) ?? [];

    private static string[]? From(string engineFolder, string def, Func<CharacterFiles, string[]?> names)
    {
        try { return names(new CharacterFiles(Path.GetFullPath(Path.Combine(engineFolder, def.Replace('/', '\\'))), Path.Combine(engineFolder, "data"))); }
        catch (Exception e) when (e is ArgumentException or IOException or UnauthorizedAccessException) { return null; }
    }
}
