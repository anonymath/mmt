using static Workbench.Debug.WinMugenLayout;

namespace Workbench.Debug;

/// <summary>
/// M.U.G.E.N 1.1b1 のメモリを、WinMUGENと同じ並びに直して見せる。読む側は版の違いを知らなくてよい。
/// 位置は、exeの逆アセンブルと検証キャラで確かめた (PLAN.md の第10節、m0/m11)。位置のわからない場所は0か、読めない場所になる。
/// </summary>
internal sealed class Mugen11View : MemoryView
{
    public const string Name = "M.U.G.E.N 1.1b1";
    public const string Hash = "D5508F77F2A86F12358E669F91C64BA5E4A789D4B71262E8A758814384303A4E";

    private const uint Game11 = 0x5040E8, Ticks11 = 0x504B30, BaseWidth = 0x5040A0, ImageEnd = 0x506000;
    /// <summary>1フレームごとに1増える数。時計より進んでいると、追い付くまでMUGENは待つ。</summary>
    public const uint PaceFrames = 0x504718;
    private const int Paused11 = 0x11EB0, StepOnce11 = 0x11EAC, CameraX11 = 0x11F00, LeftEdge = 0x11F10, RightEdge = 0x11F14, StageWidth = 0x1D78, MarginLeft = 0x1E58, MarginRight = 0x1E54;
    private const int OwnerAddress = 0xCBC, X = 0x1F8, Y = 0x200, VelocityX = 0x248, VelocityY = 0x250, ScreenX = 0x1434, ScreenY = 0x1438, ScreenScale = 0x1428, ScreenOffX = 0x14F0, ScreenOffY = 0x14F8;
    private const int CharacterWidth = 0x90, RecordSize11 = 0xE64, ExplodSize11 = 0x270, ProjectileSize11 = 0x3E4, EntitySize11 = 0x2608, EntitySpan = Tail.At + Tail.Size;

    /// <summary>WinMUGENでの位置、1.1b1での位置、続く長さ。</summary>
    private static readonly int[] GameMap = Map(Game.Fast + 4,
        (Game.CharacterCache, 0x20A0, 12), (Game.HomeTeam, 0x508C, 4), (Game.TeamWins, 0x6B70, 0x14), (Game.TeamWins + Game.TeamStride, 0x864C, 0x14), (Game.TeamMode, 0x8658, 4 * Game.TeamModeStride),
        (Game.OverWait, 0xFCE4, 4), (Game.ExplodPool, 0x10C20, 4), (Game.Time, 0x11E98, 4), (Game.NoP2, 0x11F78, 4), (Game.EntityTable, 0x12278, Game.EntitySlots * 4), (Game.Flags, 0x1269C, 12),
        (Game.PauseTime, 0x126F8, 4), (Game.SuperPauseTime, 0x1271C, 4), (Game.RoundNo, 0x12728, 0x14), (Game.RoundState, 0x12754, 0x10), (Game.RoundTimeLeft, 0x12768, 4), (Game.MatchNo, 0x12820, 4),
        (Game.DebugTarget, 0x130C4, 4), (Game.DebugText, 0x130CC, 4), (Game.DebugAllowed, 0x130D4, 4), (Game.Boxes, 0x130DC, 4), (Game.Fast, 0x130F0, 4));

    /// <summary>gethitvar のうち、長さや速さ。xoff、yoff、xvel、yvel、yaccel、fall.xvel、fall.yvel、fall.envshake.ampl。</summary>
    private static readonly int[] HitLengths = [0x104C, 0x1050, 0x1058, 0x105C, 0x1060, 0x1078, 0x107C, 0x10A0];

    /// <summary>0x94 は 1.1b1 でなくなった size.z.width。</summary>
    private static readonly int[] EntityMap = Map(EntitySpan,
        (0, 0, 0x94), (0x98, 0x94, 0xC0), (Entity.Exists, 0x1B0, 4), (Entity.Life, 0x1B8, 8), (Entity.PowerPointer, 0x1C8, 16), (Entity.AttackMul, 0x1E0, 4), (Entity.Facing, 0x1E8, 4),
        (Entity.PauseMoveTime, 0x284, 8), (Entity.WidthFront, 0x29C, 8), (Entity.Flags, 0x2AC, 12), (Entity.ProjectileHitId, 0x2B8, 12), (Entity.ProjectilePool, 0x2C4, 8), (Entity.Commands, 0xA34, Entity.CommandLimit),
        (Entity.StateTable, 0xCB4, 4), (Entity.StateTable + 4, 0xCBC, 4), (Entity.StateOwner, 0xCB8, 4), (Entity.StateNo, 0xCCC, 8), (Entity.Time, 0xED4, 0x14), (Entity.HitPauseTime, 0xEF0, 4), (Entity.Alive, 0xF00, 4), (Entity.OwnTime, 0xF08, 12),
        (Entity.Var, 0xF1C, 0x1B8), (Entity.HitByAttr, 0x10D8, 0x58), (0x1058, 0x1130, 0x50), (Entity.HitOverride, 0x1180, 8 * Entity.HitOverrideStride), (Entity.HitDefAttr, 0x123C, 4), (Entity.GuardDist, 0x13AC, 4),
        (Entity.HitCount, 0x1520, 8), (Entity.Anim, 0x1534, 4), (Entity.PalNo, 0x153C, 4), (Entity.HelperId, 0x1644, 8), (Entity.Links, 0x164C, 8), (Tail.At, 0x2450, 4), (Tail.At + Tail.RoundsExisted, 0x2458, 4));

    private static int[] Map(int size, params (int From, int To, int Length)[] parts)
    {
        var map = new int[size / 4];
        Array.Fill(map, -1);
        foreach (var (from, to, length) in parts) for (var i = 0; i < length; i += 4) map[(from + i) / 4] = to + i;
        return map;
    }

    /// <summary>試合と、実体と、キャラの住所。読む側は必ず先に一覧を読むので、その時に覚える。複数のスレッドから使うので、まとめて取り替える。</summary>
    private sealed record Known(uint Game, uint[] Entities, uint[] Characters, uint Explods);
    private volatile Known _known = new(0, [], [], 0);

    private readonly MemoryView raw;

    /// <param name="engineFolder">コマンドの名前を引くための、MUGENのフォルダー。</param>
    public Mugen11View(MemoryView raw, string? engineFolder = null)
    {
        this.raw = raw;
        if (engineFolder is not null) CommandNames = new CommandNames(this, engineFolder).Of;
    }

    public override bool IsWide => true;
    public override string EngineName => Name;
    public override EngineCode Code { get; } = new(0x401000, 0xDD000, 0x45C2C0, 0x45C3D0, [0x43C6D0, 0x43C706], 0x4561F0, 0x448F50, 4, 0x466320, 0x4B6718, 0xCD4);
    public override MemoryView Raw => raw;
    public override MemoryView Over(MemoryView other) => new Mugen11View(other) { CommandNames = other.CommandNames };
    protected override int RecordSize => RecordSize11;

    public override uint Physical(uint address)
    {
        if (address == GamePointer) return Game11;
        if (address == TicksPerSecond) return Ticks11;
        var game = raw.Pointer(Game11);
        if (game == 0) return 0;
        if (address is Paused or StepOnce) return game + (uint)(address == Paused ? Paused11 : StepOnce11);
        return address >= game && (address - game) / 4 < GameMap.Length && GameMap[(address - game) / 4] is >= 0 and var at ? game + (uint)at : 0;
    }

    public override Block? Read(uint address, int size)
    {
        if (address == ScreenPointer) return new Block(BitConverter.GetBytes(1)); // 前面にならなくても、読み込みは進む
        if (address is GamePointer or TicksPerSecond or Paused) return raw.Read(Physical(address), size);
        if (address < ImageEnd) return null;
        var known = _known;
        if (raw.Pointer(Game11) is var game && game != known.Game || known.Entities.Length == 0 || address == game + Game.EntityTable || address == game) _known = known = Learn(game);

        if (address >= game && address - game < GameMap.Length * 4)
        {
            if (Mapped(game, GameMap, (int)(address - game), size) is not { } g) return null;
            if (address == game && size >= Game.Size) AddEdges(game, g);
            return g;
        }
        // 1.1b1 の実体は WinMUGEN より小さく、すぐ隣に次の実体が並ぶ。後ろの2つは、隣の中と取り違えないよう大きさも見る。
        foreach (var e in known.Entities)
            if (address - e is Tail.At && size == Tail.Size || address - e is Entity.Links && size == 8) return Mapped(e, EntityMap, (int)(address - e), size);
        var entity = known.Entities.Where(e => address >= e && address - e < EntitySize11).DefaultIfEmpty().Max();
        if (entity != 0)
        {
            if (Mapped(entity, EntityMap, (int)(address - entity), size) is not { } b) return null;
            if (address == entity && size == Entity.Size) AddPositions(known, entity, b);
            if (address == entity + Entity.PowerPointer && size == 8)
                for (var at = 0; at < 8; at += 4) if (known.Entities.Any(e => b.U32(at) - e is 0x1D0 or 0x1D4)) BitConverter.TryWriteBytes(b.Data.AsSpan(at), b.U32(at) - 0x1D0 + Entity.Power);
            return b;
        }
        foreach (var c in known.Characters)
        {
            if (address == c + Character.Anims) return raw.Read(c + 0x434, size);
            if (address == c + Character.CommandItems) return raw.Read(c + 0x41C, size);
            if (address >= c && address - c < 0x100) return raw.Read(address, size);
        }
        if (known.Explods != 0 && address >= known.Explods && size % Explod.Size == 0 && (address - known.Explods) % Explod.Size == 0) return Explods(known, (int)((address - known.Explods) / Explod.Size), size / Explod.Size);
        return size switch
        {
            // 一覧とアニメの管理欄は、途中に4バイト増えている。
            Pool.Size => Moved(address, size, Pool.Items),
            Anim.Size => Moved(address, size, Anim.Elapsed),
            Projectile.Size => ReadProjectile(known, address),
            _ => raw.Read(address, size),
        };
    }

    private Known Learn(uint game)
    {
        if (game == 0 || raw.Read(game + 0x12278, Game.EntitySlots * 4) is not { } table) return new(game, [], [], 0);
        uint[] entities = [.. table.Array<uint>(0, Game.EntitySlots).Where(a => a != 0)];
        return new(game, entities, [.. entities.Select(raw.Pointer).Where(c => c != 0).Distinct()], raw.Pointer(raw.Pointer(game + 0x10C20)));
    }

    private Block? Mapped(uint start, int[] map, int at, int size)
    {
        var parts = map.AsSpan(at / 4, Math.Min((size + 3) / 4, map.Length - at / 4));
        var (low, high) = (int.MaxValue, 0);
        foreach (var to in parts) if (to >= 0) (low, high) = (Math.Min(low, to), Math.Max(high, to + 4));
        var data = new byte[size];
        if (high == 0) return new Block(data);
        if (raw.Read(start + (uint)low, high - low) is not { } source) return null;
        for (var i = 0; i < parts.Length; i++) if (parts[i] >= 0) source.Bytes(parts[i] - low, Math.Min(4, size - i * 4)).CopyTo(data.AsSpan(i * 4));
        return new Block(data);
    }

    private Block? Moved(uint address, int size, int from)
    {
        if (raw.Read(address, size + 4) is not { } b) return raw.Read(address, size);
        return new Block([.. b.Data[..from], .. b.Data[(from + 4)..]]);
    }

    private double Real(uint address) => raw.Read(address, 8) is { } b ? BitConverter.ToDouble(b.Data) : 0;
    private static double Real(Block b, int at) => BitConverter.ToDouble(b.Data, at);
    private static void Put(Block b, int at, double value) => BitConverter.TryWriteBytes(b.Data.AsSpan(at), (float)value);

    /// <summary>キャラの1ドットが、MUGENの中の座標でいくつになるか。localcoord が 320 なら 4。</summary>
    private double Scale(uint character) => character != 0 && Real(character + CharacterWidth) is > 0 and var width && Real(BaseWidth) is > 0 and var all ? all / width : 1;

    private float Camera(Known known) => raw.Read(known.Game + CameraX11, 4)?.F32(0) ?? 0;

    private void AddEdges(uint game, Block g)
    {
        if (raw.Read(game + LeftEdge, 8) is not { } edges || raw.Read(game + MarginRight, 8) is not { } margins) return;
        var scale = Real(game + StageWidth) is > 0 and var width ? Real(BaseWidth) / width : 1;
        Put(g, Game.EdgeLeft, edges.F32(0) + scale * margins.I32(MarginLeft - MarginRight));
        Put(g, Game.EdgeRight, edges.F32(RightEdge - LeftEdge) - scale * margins.I32(0));
    }

    private void AddPositions(Known known, uint entity, Block b)
    {
        if (raw.Read(entity + X, VelocityY + 8 - X) is not { } p || raw.Read(entity + ScreenScale, ScreenOffY + 8 - ScreenScale) is not { } screen) return;
        var own = Scale(b.U32(0));
        // ステートを奪われている間は、奪った側のキャラの座標で数える。
        var scale = b.I32(Entity.StateOwner) is >= 1 and <= Game.EntitySlots and var owner ? Scale(raw.Pointer(raw.Pointer(known.Game + 0x12278 + (uint)(owner - 1) * 4))) : own;
        double x = Real(p, 0), y = Real(p, Y - X);
        Put(b, Wide.X, x);
        Put(b, Wide.Y, y);
        Put(b, Wide.Scale, scale);
        Put(b, Wide.OwnScale, own);
        var zoom = screen.F32(0) is not 0 and var z ? z : 1; // まだ1回も描かれていない間は0
        Put(b, Wide.ScreenX, (screen.F32(ScreenX - ScreenScale) / zoom - Real(screen, ScreenOffX - ScreenScale)) / scale);
        Put(b, Wide.ScreenY, (screen.F32(ScreenY - ScreenScale) / zoom - Real(screen, ScreenOffY - ScreenScale)) / scale);
        Put(b, Entity.PosX, (x - Camera(known)) / scale + Entity.ScreenCenterX);
        Put(b, Entity.PosY, y / scale);
        Put(b, Entity.VelX, Real(p, VelocityX - X) / scale);
        Put(b, Entity.VelY, Real(p, VelocityY - X) / scale);
        foreach (var at in HitLengths) Put(b, at, b.F32(at) / scale);
    }

    /// <summary>画面の左端から数えた位置。</summary>
    private double OnScreen(Known known, double x, double scale) => (x - Camera(known) + Real(BaseWidth) / 2) / scale;

    private Block? Explods(Known known, int first, int count)
    {
        if (raw.Read(known.Explods + (uint)(first * ExplodSize11), count * ExplodSize11) is not { } from) return null;
        var to = new Block(new byte[count * Explod.Size]);
        Dictionary<int, double>? scales = null;
        for (var i = 0; i < count; i++)
        {
            var (f, t) = (i * ExplodSize11, i * Explod.Size);
            if (from.I32(f) == 0) continue;
            from.Bytes(f, 0x14).CopyTo(to.Data.AsSpan(t));
            scales ??= known.Entities.Select(e => raw.Read(e, 8)).OfType<Block>().GroupBy(e => e.I32(4)).ToDictionary(e => e.Key, e => Scale(e.First().U32(0)));
            var scale = scales.GetValueOrDefault(from.I32(f + Explod.OwnerId), 1);
            Put(to, t + Explod.X, OnScreen(known, Real(from, f + 0x18), scale));
            Put(to, t + Explod.Y, Real(from, f + 0x20) / scale);
            from.Bytes(f + 0xA0, 8).CopyTo(to.Data.AsSpan(t + Explod.Age));
            from.Bytes(f + 0x1E4, 4).CopyTo(to.Data.AsSpan(t + Explod.Anim));
        }
        return to;
    }

    private Block? ReadProjectile(Known known, uint address)
    {
        if (raw.Read(address, ProjectileSize11) is not { } from) return null;
        var to = new Block(new byte[Projectile.Size]);
        from.Bytes(0, 0x38).CopyTo(to.Data);
        from.Bytes(0x264, 4).CopyTo(to.Data.AsSpan(Projectile.HasHit));
        from.Bytes(0x3E0, 4).CopyTo(to.Data.AsSpan(Projectile.GuardDist));
        Put(to, Wide.ProjectileX, Real(from, 0x48));
        Put(to, Projectile.X, OnScreen(known, Real(from, 0x48), 1)); // 倍率は、出した人を知っている側で掛ける
        Put(to, Projectile.Y, Real(from, 0x50));
        return to;
    }

    /// <summary>1.1b1 の値だけを入れる場所。WinMUGENの並びの、どこからも読まない所を使う。X と Y は、MUGENの中の座標のまま。</summary>
    internal static class Wide
    {
        public const int X = 0xA00, Y = 0xA04, Scale = 0xA08, OwnScale = 0xA0C, ScreenX = 0xA10, ScreenY = 0xA14, ProjectileX = 0x100;
    }
}
