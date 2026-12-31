namespace Workbench.Debug;

public enum ContactKind { None = 0, Guarded = 1, Hit = 2, Reversed = 4 }

/// <summary>hitby / nothitby の1スロット。Time が0なら無効。</summary>
public sealed record HitBySlot(int Attr, int Time);

/// <summary>hitoverride の1スロット。Time が0なら無効。</summary>
public sealed record HitOverrideSlot(int Attr, int StateNo, int Time);

/// <summary>ある瞬間のプレイヤーまたはヘルパーの状態。値の意味は同名のトリガーに合わせる。</summary>
/// <remarks>Power はチームで共通なので、ヘルパーや味方では本体のものになる。</remarks>
public sealed record EntitySnapshot
{
    public required int Slot { get; init; }
    public required int PlayerId { get; init; }
    public required string Name { get; init; }
    public required int Side { get; init; }
    public required bool IsHelper { get; init; }
    public int? HelperId { get; init; }
    public int? ParentId { get; init; }
    public required int Life { get; init; }
    public required int Power { get; init; }
    public required bool Alive { get; init; }
    public required bool Ctrl { get; init; }
    public required int StateNo { get; init; }
    public required int PrevStateNo { get; init; }
    /// <summary>ステートを奪われている時、奪った側の playerid。</summary>
    public int? StateOwnerId { get; init; }
    public required string StateType { get; init; }
    public required string MoveType { get; init; }
    public required string Physics { get; init; }
    public int? AnimNo { get; init; }
    public required float PosX { get; init; }
    public required float PosY { get; init; }
    public required float VelX { get; init; }
    public required float VelY { get; init; }
    public required int Facing { get; init; }
    public required float AttackMul { get; init; }
    public required int HitPauseTime { get; init; }
    public required ContactKind Contact { get; init; }
    public required int ContactTime { get; init; }
    public required int HitShakeTime { get; init; }
    public required int HitTime { get; init; }
    public required int FallDamage { get; init; }
    /// <summary>まだライフに反映されていないダメージ。命中したフレームの終わりに入り、次に本人が処理されると消える。</summary>
    public int Damage { get; init; }
    public required HitBySlot[] HitBy { get; init; }
    public required HitOverrideSlot[] HitOverride { get; init; }
    public required int PauseMoveTime { get; init; }
    public required int SuperMoveTime { get; init; }
    public required bool IsFrozen { get; init; }
    public required string[] AssertFlags { get; init; }
    public required int[] TargetIds { get; init; }
    public required int[] Var { get; init; }
    public required float[] FVar { get; init; }
    public required int[] SysVar { get; init; }
    public required float[] SysFVar { get; init; }

    /// <summary>見る時にだけ計算する値。</summary>
    internal EntityDetail? Detail { get; init; }
}

public sealed record ExplodSnapshot(int Id, int OwnerId, int? AnimNo, float ScreenX, float ScreenY, int Age, int RemoveTime);

/// <param name="RootId">projectileを管理する本体の playerid。ヘルパーが出したものも本体に属する。</param>
public sealed record ProjectileSnapshot(int ProjId, int RootId, int AnimNo, float ScreenX, float Y)
{
    internal Block Raw { get; init; }
}

/// <summary>1回分のダメージ。同じフレームの同時ヒットは合計になる。</summary>
/// <param name="AttackerId">攻撃した側の playerid。同時ヒットでは最後の1体。</param>
/// <param name="LifeBefore">このダメージが引かれる前のライフ。</param>
public sealed record DamageEvent(int GameTime, int VictimId, int? AttackerId, int Damage, int LifeBefore);

/// <summary>ダメージの監視。破棄すると止まる。</summary>
public interface IDamageWatch : IDisposable
{
    /// <summary>確認できなかったフレーム数。0でなければ見落としの可能性がある。</summary>
    int MissedFrames { get; }
}

public sealed record GameSnapshot(
    int RoundState, int RoundNo, int GameTime, int RoundTimeLeft, int PauseTime, int SuperPauseTime, string[] AssertFlags,
    IReadOnlyList<EntitySnapshot> Entities, IReadOnlyList<ExplodSnapshot> Explods, IReadOnlyList<ProjectileSnapshot> Projectiles)
{
    /// <summary>長く残す時の形。Detail は1フレームで数MBのメモリの写しを抱えている。</summary>
    internal GameSnapshot WithoutDetail() => this with { Entities = [.. Entities.Select(e => e with { Detail = null })], Projectiles = [.. Projectiles.Select(p => p with { Raw = default })] };
}

/// <summary>画面側が使うデバッグの共通窓口。MUGENとIKEMENはこれを別々に実装する。</summary>
public interface IEngineSession : IDisposable
{
    bool IsAlive { get; }

    /// <summary>試合中でなければ null を返す。</summary>
    GameSnapshot? Read();

    /// <summary>ダメージが確定するたびに <paramref name="onDamage"/> を監視用スレッドから呼ぶ。</summary>
    IDamageWatch WatchDamage(Action<DamageEvent> onDamage);
}
