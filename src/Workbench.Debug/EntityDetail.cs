using static Workbench.Debug.Mugen11View;
using static Workbench.Debug.WinMugenLayout;

namespace Workbench.Debug;

/// <summary>
/// トリガーの値のうち、見る時にだけ計算するもの。式はMUGENが条件を計算する処理 (0x47AA60) と同じにしてある。
/// 毎フレーム変わる場所は先に写し取ってあり、あとから読むのは試合中に変わらない表だけ。
/// </summary>
internal sealed class EntityDetail(MemoryView memory, Block raw, Block game, Block? anim, Block? tail, int? power, int? powerMax, int? rootId, int? p2Id, int[] targetHitIds)
{
    public Block Raw => raw;

    /// <summary>エンジンが自分で答えたトリガーの値。IKEMENだけ。</summary>
    public List<(string Name, string Value)>? Reported => _reported ??= memory.IsScripted ? IkemenView.Reported(memory, raw) : null;
    private List<(string, string)>? _reported;

    /// <summary>map変数。IKEMENだけ。</summary>
    public List<(string Name, string Value)> Maps => _maps ??= memory.IsScripted ? IkemenView.Maps(memory, raw) : [];
    private List<(string, string)>? _maps;
    public int? Power => power;
    public int? PowerMax => powerMax;
    public int? RootId => rootId;
    /// <summary>MUGENが p2 として見ている相手。</summary>
    public int? P2Id => p2Id;

    /// <summary>target ごとの、当てた攻撃の id。もう消えた相手も、MUGENは数に入れる。</summary>
    public int[] TargetHitIds => targetHitIds;
    public int? RoundsExisted => tail?.I32(Tail.RoundsExisted);

    public int TeamCount => game.I32(Game.TeamWins + (Side - 1) * Game.TeamStride + Game.TeamCount);
    private int Side => Math.Clamp(raw.I32(Entity.Side), 1, 2);

    // ---- アニメ

    private Block? AnimDef()
    {
        if (anim is not { } a || memory.Read(memory.Pointer(a.U32(Anim.Table)), Pool.Size) is not { } table) return null;
        return Item(table, a.I32(Anim.Index), Anim.DefSize);
    }

    private Block? Item(Block pool, int index, int size)
        => index < 0 || index >= pool.I32(Pool.Capacity) ? null : memory.Read(pool.U32(Pool.Items) + (uint)(index * pool.I32(Pool.Stride)), size);

    private int? Elapsed => anim is { } a && a.Data.Length > Anim.Elapsed ? a.I32(Anim.Elapsed) : null;

    public int? AnimTime => Elapsed is { } now && AnimDef() is { } def ? now - def.I32(Anim.Total) : null;

    /// <summary>コマごとの始まる時間。</summary>
    private int[]? ElementStarts()
    {
        if (AnimDef() is not { } def || memory.Read(def.U32(Anim.Elements), Pool.Size) is not { } pool) return null;
        int count = def.I32(Anim.ElementCount), stride = pool.I32(Pool.Stride);
        if (count is <= 0 or > 10_000 || count > pool.I32(Pool.Capacity) || stride is < 4 or > 0x1000 || memory.Read(pool.U32(Pool.Items), (count - 1) * stride + 4) is not { } items) return null;
        var starts = new int[count];
        for (var i = 0; i < count; i++) starts[i] = items.I32(i * stride);
        return starts;
    }

    /// <summary>コマ n になってからの時間。まだなら負。そのコマがなければ null。</summary>
    public int? AnimElemTime(int n) => Elapsed is { } now && ElementStarts() is { } starts && n >= 1 && n <= starts.Length ? now - starts[n - 1] : null;

    /// <summary>今から t 後のコマの番号。</summary>
    public int? AnimElemNo(int t)
    {
        if (Elapsed is not { } now || AnimDef() is not { } def || ElementStarts() is not { } starts) return null;
        int total = def.I32(Anim.Total), loop = def.I32(Anim.LoopStart), length = total - loop, at = now + t;
        if (at < 0)
        {
            if (now < total) return null;
            at = now - t + length;
        }
        if (at >= total && total != -1 && length > 0) at = loop + (at - loop) % length;
        var number = 0;
        while (number < starts.Length && starts[number] <= at) number++;
        return number;
    }

    /// <param name="self">ステートを奪われていても、自分のアニメから探す。</param>
    public bool? HasAnim(int number, bool self)
    {
        if (AnimIndex(self) is not { } index) return null;
        for (var at = 0; at < index.Data.Length; at += Pool.EntrySize)
            if (index.I32(at + Pool.EntryUsed) != 0 && index.I32(at + Pool.EntryKey) == number) return true;
        return false;
    }

    private uint AnimTable(bool self) => self ? memory.Pointer(Character + WinMugenLayout.Character.Anims) : anim?.U32(Anim.Table) ?? 0;

    private Block? AnimIndex(bool self)
        => memory.Read(memory.Pointer(AnimTable(self)), Pool.Size) is { } table && table.I32(Pool.Capacity) is > 0 and < 100_000 and var n
            ? memory.Read(table.U32(Pool.Index), n * Pool.EntrySize) : null;

    // ---- コマンド

    public bool IsWide => memory.IsWide;

    public uint Character => raw.U32(Entity.Character);

    /// <summary>コマンドの名前と、今入力が成り立っているか。cmdに書かれた順。名前がわからなければ番号。</summary>
    public IEnumerable<(string Name, bool Active)> Commands()
    {
        // shortcut: 自分のcmdの名前だけを引く。奪われたステートにいる間、MUGENは同じ番号を奪った側の名前で見る。
        if (CommandTable() is not var (items, address, count)) yield break;
        var names = memory.CommandNames(Character, address, count);
        var seen = new HashSet<int>();
        for (var i = 0; i < count; i++)
            if (items.I32(i * WinMugenLayout.Character.CommandSize + WinMugenLayout.Character.CommandNumber) is >= 0 and < Entity.CommandLimit and var at && seen.Add(at))
                yield return (i < names.Length ? names[i] : $"#{at}", raw.U8(Entity.Commands + at) != 0);
    }

    public string[] CommandNames() => CommandTable() is var (_, address, count) ? memory.CommandNames(Character, address, count) : [];

    private (Block Items, uint Address, int Count)? CommandTable()
        => memory.Read(Character + WinMugenLayout.Character.CommandItems, 12) is { } head && head.I32(8) is > 0 and <= 1000 and var n
            && memory.Read(head.U32(0), n * WinMugenLayout.Character.CommandSize) is { } items ? (items, head.U32(0), n) : null;

    private string? Text(uint address)
    {
        // MUGENの名前は最大でも64バイト。領域の終わりにある短い名前は、少なく読み直す。
        for (var size = 64; size >= 8; size /= 2)
            if (memory.Read(address, size) is { } b) return EngineText.Ansi.GetString(b.Bytes(0, size) is var s && s.IndexOf((byte)0) is >= 0 and var end ? s[..end] : s);
        return null;
    }

    public string? Author => Text(Character + WinMugenLayout.Character.Author);

    // ---- 位置

    public float WorldX => raw.F32(Entity.PosX);
    private int Facing => raw.I32(Entity.Facing);

    // 1.1b1 は小数のまま、自分の座標に直して返す。WinMUGENは整数。
    private float WideX => raw.F32(Wide.X);
    private float Scale => raw.F32(Wide.Scale);
    private float WideHalf(bool front) => Half(front) * raw.F32(Wide.OwnScale);

    public float DistX(EntityDetail to) => memory.IsWide ? (to.WideX - WideX) * Facing / Scale : (int)((double)to.WorldX - WorldX) * Facing;
    public float DistY(EntityDetail to) => memory.IsWide ? (to.Raw.F32(Wide.Y) - raw.F32(Wide.Y)) / Scale : to.Raw.F32(Entity.PosY) - raw.F32(Entity.PosY);

    /// <summary>自分の前の端から、相手の近い方の端まで。</summary>
    public float BodyDistX(EntityDetail to)
    {
        if (memory.IsWide)
        {
            var isAhead = (WideX - to.WideX) * to.Facing > 0;
            return (to.WideX + (isAhead ? 1 : -1) * to.WideHalf(isAhead) * to.Facing - (WideX + WideHalf(true) * Facing)) * Facing / Scale;
        }
        var from = (double)Half(true) * Facing + WorldX;
        // 相手が自分の方を向いていれば相手の前の端、背を向けていれば後ろの端。
        var ahead = (int)((double)WorldX - to.WorldX) * to.Facing > 0;
        return (int)(to.WorldX + (ahead ? 1.0 : -1.0) * to.Half(ahead) * to.Facing - from) * Facing;
    }

    private bool InAir => raw.I32(Entity.StateType) == 3;
    private int Half(bool front) => raw.I32(Entity.Const + 4 * ((InAir ? 15 : 13) + (front ? 1 : 0)));

    /// <summary>向いている側 (front) か後ろ側の、画面の端までの距離。</summary>
    public int EdgeDist(bool front, bool body)
    {
        if (memory.IsWide)
        {
            var edge = game.F32((Facing == 1) == front ? Game.EdgeRight : Game.EdgeLeft);
            if (!body) return (int)((front ? 1 : -1) * Facing * (edge - WideX) / Scale);
            var kind = raw.I32(Entity.StateType);
            var half = (float)Math.Floor(raw.I32(front ? Entity.WidthFront : Entity.WidthBack) * raw.F32(Wide.OwnScale) + 0.5) + (kind == 3 ? 1 : 0) + (kind == 4 ? 2 : 0);
            return (int)(((front ? 1 : -1) * Facing * ((int)edge - WideX) - half) / Scale);
        }
        var scale = raw.F32(Entity.EdgeScale);
        double Edge(bool right) => (int)((right ? Entity.ScreenCenterX - game.I32(Game.EdgeRight) : game.I32(Game.EdgeLeft) - Entity.ScreenCenterX) / (double)scale
            + game.I32(Game.CameraWhole) + Entity.ScreenCenterX);
        var state = raw.I32(Entity.StateType);
        var width = body ? raw.I32(front ? Entity.WidthFront : Entity.WidthBack) + (state == 3 ? 1 : 0) + (state == 4 ? 2 : 0) : 0;
        return front ? (int)(-Facing * (WorldX + Facing * width - Edge(Facing == 1)))
            : (int)(Facing * (WorldX - Facing * width - Edge(Facing != 1)));
    }

    /// <summary>hitvel の値。1.1b1 のトリガーは、自分の座標に直さずに答える。</summary>
    public float HitVel(int at) => raw.F32(at) * (memory.IsWide ? Scale : 1);

    public float ScreenX => memory.IsWide ? raw.F32(Wide.ScreenX) : WorldX - game.F32(Game.CameraX);
    public float ScreenY => memory.IsWide ? raw.F32(Wide.ScreenY) : raw.F32(Entity.PosY) - game.F32(Game.CameraY) + game.I32(Game.GroundY);

    /// <summary>この相手の攻撃が、ガードの構えをとらせる距離にあるか。</summary>
    public bool Threatens(EntityDetail other, IEnumerable<ProjectileSnapshot> projectiles)
    {
        var mine = projectiles.Where(p => p.RootId == raw.I32(Entity.PlayerId)).ToList();
        bool Near(double distance, double limit) => distance >= 0 && distance < limit;
        if (memory.IsWide) return raw.I32(Entity.MoveType) == 1 && Near((other.WideX - WideX) * Facing, raw.I32(Entity.GuardDist) * raw.F32(Wide.OwnScale))
            || mine.Any(p => p.Raw.I32(Projectile.HasHit) != 0 && Near((other.WideX - p.Raw.F32(Wide.ProjectileX)) * p.Raw.I32(Projectile.Facing), p.Raw.I32(Projectile.GuardDist) * raw.F32(Wide.OwnScale)));
        if (mine.Count == 0) return raw.I32(Entity.MoveType) == 1 && Near((int)((double)other.WorldX - WorldX) * Facing, raw.I32(Entity.GuardDist));
        return mine.Any(p => p.Raw.I32(Projectile.HasHit) != 0 && Near((int)((double)other.WorldX - p.Raw.F32(Projectile.X)) * p.Raw.I32(Projectile.Facing), p.Raw.I32(Projectile.GuardDist)));
    }

    // ---- 試合

    private int Winner => game.I32(Game.Winner);
    private int WinKind => game.I32(Game.WinKind);

    /// <param name="kind">1はKO、3は時間切れ、-1はどちらでも。</param>
    public bool Won(int kind) => (kind == -1 || WinKind == kind) && Winner == Side;
    public bool Lost(int kind) => (kind == -1 || WinKind == kind) && Winner != Side && Winner != 0;
    public bool WonPerfectly(GameSnapshot g) => WinKind != 0 && Winner == Side
        && g.Entities.Where(e => !e.IsHelper && e.Side == Side).All(e => e.Detail is not { } d || d.Raw.I32(Entity.Life) == d.Raw.I32(Entity.LifeMax));
    public bool Drawn => Winner == 0 && WinKind != 0;

    public bool IsMatchOver
    {
        get
        {
            if (game.I32(Game.RoundState) is var state && (state < 3 || state == 3 && game.I32(Game.OverTime) < game.I32(Game.OverWait))) return false;
            for (var side = 1; side <= 2; side++)
            {
                var team = Game.TeamWins + (side - 1) * Game.TeamStride;
                var wins = game.I32(Game.Wins + (side - 1) * 4);
                if (game.I32(Game.WinsCounted) == 0 && (Winner == side || Winner == 0 && game.I32(Game.Draws) + 1 > game.I32(team + 4))) wins++;
                if (wins >= game.I32(team)) return true;
            }
            return false;
        }
    }

    // ヘルパーは、チーム戦でも single と答える (WinMUGEN、1.1b1とも実測)。
    public string TeamMode => TeamCount > 1 ? "turns" : raw.I32(Entity.TeamIndex) < 0 ? "single" : raw.I32(Entity.TeamIndex) is not (>= 0 and < 4 and var team) ? "?" : game.I32(Game.TeamMode + team * Game.TeamModeStride) switch { 0 => "single", 1 => "simul", 3 => "turns", var n => $"?{n}" };
    public bool IsHomeTeam => game.I32(Game.HomeTeam) is var home && Side == (home == 0 ? 1 : 3 - home);
    public int MatchNo => game.I32(Game.MatchNo);
    public int? TicksPerSecond => memory.Read(WinMugenLayout.TicksPerSecond, 4)?.I32(0);

    /// <summary>あとから読む表を、記録に含める。同じ表は1フレームに1回だけ。</summary>
    public void Keep(HashSet<uint> kept)
    {
        ElementStarts();
        foreach (var self in (bool[])[false, true]) if (kept.Add(AnimTable(self))) AnimIndex(self);
        _ = Reported;
        _ = Maps;
        if (!kept.Add(Character)) return;
        _ = Author;
        CommandTable();
    }
}
