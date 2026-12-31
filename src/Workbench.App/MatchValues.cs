using Workbench.Debug;

namespace Workbench.App;

/// <summary>一覧と変数の欄が見せる相手。デバッグでは実行中のMUGEN、リプレイでは開いている記録。</summary>
public sealed class MatchValues(MatchHost match, bool isReplay)
{
    public bool IsReplay => isReplay;
    public ReplayPlayer? Replay => isReplay ? match.Replay : null;
    public GameSnapshot? Snapshot => isReplay ? match.Replay?.Snapshot : match.Live;
    public GameSnapshot? Previous => isReplay ? match.Replay?.Previous : match.LivePrevious;
    public EntitySnapshot? Selected => match.SelectedIn(Snapshot);
}
