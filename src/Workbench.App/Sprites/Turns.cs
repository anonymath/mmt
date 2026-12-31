namespace Workbench.App.Sprites;

/// <summary>変更の順番を持つもの (SFFとACT)。</summary>
public interface ITurned
{
    /// <summary>次に元へ戻る変更の順番。なければ null。</summary>
    long? UndoTurn { get; }
    long? RedoTurn { get; }
    bool WillUndo(long turn);
    bool WillRedo(long turn);
    void Undo();
    void Redo();
}

/// <summary>いくつものファイルにまたがる「元に戻す」。新しいものから戻し、一度に変えたものは一度に戻す。</summary>
public static class Turns
{
    private static readonly Dictionary<long, int> Groups = [];
    private static long _last;
    private static long? _together;

    public static long Next() => _together ?? ++_last;

    /// <summary>色の場所の入れ替えのように、片方だけ戻ると色が狂う変更に使う。</summary>
    public static void Together(IReadOnlyCollection<ITurned> all, Action change)
    {
        var turn = _together = ++_last;
        try { change(); }
        finally { _together = null; }
        Groups[turn.Value] = all.Count(d => d.WillUndo(turn.Value));
    }

    /// <param name="near">今の画面で変えられるもの。</param>
    /// <param name="all">一度に変わったかもしれないもの。</param>
    public static void Undo(IEnumerable<ITurned> near, IReadOnlyCollection<ITurned> all)
    {
        if (near.Where(d => d.UndoTurn is not null).MaxBy(d => d.UndoTurn) is not { UndoTurn: { } turn } last) return;
        if (!Groups.ContainsKey(turn)) { last.Undo(); return; }
        // あとからの変更を残したまま戻すと色が狂うので、それも先に戻す。
        foreach (var d in all.Where(d => d.WillUndo(turn)).ToList()) while (d.UndoTurn >= turn) d.Undo();
    }

    public static void Redo(IEnumerable<ITurned> near, IReadOnlyCollection<ITurned> all)
    {
        if (near.Where(d => d.RedoTurn is not null).MinBy(d => d.RedoTurn) is not { RedoTurn: { } turn } first) return;
        if (!Groups.TryGetValue(turn, out var count)) { first.Redo(); return; }
        var members = all.Where(d => d.WillRedo(turn)).ToList();
        // どれかがもう別の変更に進んでいたら、残りだけをやり直さない。
        if (members.Count == count) foreach (var d in members) while (d.RedoTurn <= turn) d.Redo();
    }
}
