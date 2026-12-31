using static Workbench.Debug.WinMugenLayout;

namespace Workbench.Debug;

/// <summary>MUGENが読み込んでいるキャラ。</summary>
internal sealed class CharacterList(MemoryView memory)
{
    public List<LoadedCharacter> Read()
    {
        var users = Users();
        return [.. Records().Select(r => new LoadedCharacter(Def(r), Name(r)) { PlayerIds = [.. users[r.U32(CharacterCache.Data)]] }).Where(c => c.Def.Length > 0)];
    }

    /// <summary>キャラの住所ごとの playerid。</summary>
    private ILookup<uint, int> Users()
    {
        var found = new List<(uint Data, int PlayerId)>();
        if (memory.Read(memory.Pointer(GamePointer) + Game.EntityTable, Game.EntitySlots * 4) is { } table)
            for (var i = 0; i < Game.EntitySlots; i++)
                if (memory.Read(table.U32(i * 4), Entity.Size) is { } b && b.I32(Entity.Exists) != 0) found.Add((b.U32(Entity.Character), b.I32(Entity.PlayerId)));
        return found.ToLookup(f => f.Data, f => f.PlayerId);
    }

    /// <summary>キャラの住所と、DEFの場所。</summary>
    public IEnumerable<(uint Data, string Def)> Defs() => Records().Select(r => (r.U32(CharacterCache.Data), Def(r)));

    /// <param name="data">player が指しているキャラの住所。</param>
    public string? DefOf(uint data)
    {
        foreach (var record in Records()) if (record.U32(CharacterCache.Data) == data) return Def(record);
        return null;
    }

    private IEnumerable<Block> Records()
    {
        foreach (var at in memory.CharacterRecords())
            if (memory.Read(at, CharacterCache.Size) is { } record) yield return record;
    }

    private static string Def(Block record) => Text(record.Bytes(CharacterCache.Folder, 256)) + Text(record.Bytes(CharacterCache.DefName, 256));
    private string Name(Block record) => memory.Read(record.U32(CharacterCache.Data), Entity.NameLength) is { } b ? Text(b.Bytes(0, Entity.NameLength)) : "";

    private static string Text(ReadOnlySpan<byte> bytes)
    {
        var end = bytes.IndexOf((byte)0);
        return EngineText.Ansi.GetString(end < 0 ? bytes : bytes[..end]);
    }
}
