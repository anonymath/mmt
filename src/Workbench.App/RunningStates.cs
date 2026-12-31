using Workbench.Debug;

namespace Workbench.App;

/// <summary>試合中の値、または再生中の記録から、開いているキャラのどのステートが動いているかを調べる。</summary>
internal static class RunningStates
{
    /// <returns>動いているステートと、そのうち選んでいるキャラのもの。</returns>
    public static (HashSet<int> All, int? Selected) Of(MatchHost match, CodeWorkspace code, OpenCharacter? character)
    {
        if (character is not { Map: not null } || match.Snapshot is not { } game) return ([], null);
        var mine = game.Entities.Where(e => Owner(game, e) is { } owner && IsOf(match, code, owner, character)).ToList();
        // 選んでいるのがほかのキャラなら、このキャラの先頭のもの。
        var selected = mine.Find(e => e.PlayerId == match.Selected?.PlayerId) ?? mine.FirstOrDefault();
        return ([.. mine.Select(e => e.StateNo)], selected?.StateNo);
    }

    /// <summary>プレイヤーが、開いているキャラのものか。DEFが分からない古い記録では、名前で見分ける。</summary>
    public static bool IsOf(MatchHost match, CodeWorkspace code, EntitySnapshot player, OpenCharacter character) =>
        match.DefOf(player) is { } def && code.PathOfDef(def) is { } path ? CodeWorkspace.Same(path, character.DefPath) : character.Map?.Name == player.Name;

    /// <summary>今のステートが書かれているキャラ。奪われている間は奪った側、ヘルパーなら出した本人。</summary>
    public static EntitySnapshot? Owner(GameSnapshot game, EntitySnapshot entity)
    {
        var owner = entity.StateOwnerId is { } id ? MatchHost.Find(game, id) ?? entity : entity;
        for (var i = 0; i < 60 && owner is { IsHelper: true }; i++)
            owner = owner.ParentId is { } parent ? MatchHost.Find(game, parent) ?? game.Entities.FirstOrDefault(e => !e.IsHelper && e.Side == entity.Side) : null;
        return owner;
    }
}
