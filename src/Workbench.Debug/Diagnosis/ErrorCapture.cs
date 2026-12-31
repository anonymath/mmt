namespace Workbench.Debug;

public enum ProblemKind { Crash, ErrorDialog, Freeze, QuietExit, Warning }

/// <summary>読み込まれているキャラ。Def は chars から始まる、MUGENのフォルダーからの相対パス。</summary>
public sealed record LoadedCharacter(string Def, string Name)
{
    /// <summary>このキャラを使っている player と helper の playerid。同じ名前の別のキャラと見分ける。</summary>
    public List<int> PlayerIds { get; init; } = [];
}

/// <summary>異常が起きた瞬間に、MUGENから取り出したもの。</summary>
/// <param name="GameTime">試合が始まる前なら null。</param>
/// <param name="Text">MUGENが出した文面。</param>
/// <param name="Def">Site が書かれているキャラのDEF。</param>
/// <param name="Actor">実行していたキャラ。もう消えているヘルパーなら null。</param>
/// <param name="Strings">読み込み中のスタックに残っていた文字列。</param>
/// <param name="History">直前のフレーム。古い順。</param>
public sealed record ErrorCapture(ProblemKind Kind, int? GameTime, string Text, FaultInfo? Fault, TrailSite? Site, string? Def, EntitySnapshot? Actor,
    List<string> Strings, List<LoadedCharacter> Characters, List<GameSnapshot> History)
{
    /// <summary>その試合の記録。記録していなければ null。</summary>
    public string? Recording { get; init; }

    /// <summary>その記録の、何番目のフレームか。</summary>
    public int RecordingFrame { get; init; }
}

/// <summary>同じ場所から出た同じ警告。くり返し出るので、回数だけを増やす。</summary>
public sealed class WarningCount
{
    private int _count;
    public int Count => Volatile.Read(ref _count);
    internal void Add() => Interlocked.Increment(ref _count);
}
