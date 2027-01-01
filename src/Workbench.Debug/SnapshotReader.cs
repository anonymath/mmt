using System.Text;
using static Workbench.Debug.WinMugenLayout;

namespace Workbench.Debug;

/// <summary>メモリの内容をトリガーと同じ意味の値に直す。実行中のMUGENにも記録にも使う。</summary>
/// <param name="keep">あとからしか読まない表も、今読んでおく (記録に含めるため)。</param>
internal sealed class SnapshotReader(MemoryView memory, bool keep = false)
{
    private readonly HashSet<uint> _kept = [];

    public GameSnapshot? Read()
    {
        if (memory.Read(memory.Pointer(GamePointer), Game.Size) is not { } g) return null;

        var raw = new List<(int Slot, uint Address, Block Data)>();
        for (var slot = 0; slot < Game.EntitySlots; slot++)
        {
            var address = g.U32(Game.EntityTable + slot * 4);
            // 消えたヘルパーも名前やidが残るので、存在の印だけで判断する。
            if (memory.Read(address, Entity.Size) is { } b && b.I32(Entity.Exists) != 0) raw.Add((slot, address, b));
        }
        if (raw.Count == 0) return null;

        var idByAddress = raw.ToDictionary(e => e.Address, e => e.Data.I32(Entity.PlayerId));
        var idByNumber = new Dictionary<int, int>();
        foreach (var e in raw) idByNumber.TryAdd(e.Data.I32(Entity.Number), e.Data.I32(Entity.PlayerId));

        return new GameSnapshot(
            g.I32(Game.RoundState), g.I32(Game.RoundNo), g.I32(Game.Time), g.I32(Game.RoundTimeLeft),
            g.I32(Game.PauseTime), g.I32(Game.SuperPauseTime), Flags(g, Game.Flags, Game.FlagNames),
            raw.ConvertAll(e => ParseEntity(e.Slot, e.Data, g, idByAddress, idByNumber, ReadDetail(e.Address, e.Data, g, idByAddress))),
            ReadExplods(g),
            raw.SelectMany(e => ReadProjectiles(e.Data, g.F32(Game.CameraX))).ToList());
    }

    private EntitySnapshot ParseEntity(int slot, Block b, Block g, Dictionary<uint, int> idByAddress, Dictionary<int, int> idByNumber, EntityDetail detail)
    {
        var name = b.Bytes(Entity.Name, Entity.NameLength);
        var end = name.IndexOf((byte)0);
        var isHelper = b.I32(Entity.IsHelper) != 0;
        var owner = b.I32(Entity.StateOwner);
        var facing = b.I32(Entity.Facing);
        int pauseMove = b.I32(Entity.PauseMoveTime), superMove = b.I32(Entity.SuperMoveTime);
        return new EntitySnapshot
        {
            Slot = slot,
            PlayerId = b.I32(Entity.PlayerId),
            Name = EngineText.Ansi.GetString(end < 0 ? name : name[..end]),
            Side = b.I32(Entity.Side),
            IsHelper = isHelper,
            HelperId = isHelper ? b.I32(Entity.HelperId) : null,
            ParentId = isHelper ? b.I32(Entity.ParentId) : null,
            Life = b.I32(Entity.Life),
            Power = detail.Power ?? b.I32(Entity.Power),
            Alive = b.I32(Entity.Alive) != 0,
            Ctrl = b.I32(Entity.Ctrl) != 0,
            StateNo = b.I32(Entity.StateNo),
            PrevStateNo = b.I32(Entity.PrevStateNo),
            StateOwnerId = owner >= 0 && idByNumber.TryGetValue(owner, out var id) ? id : null,
            StateType = Label(b.I32(Entity.StateType), (1, "S"), (2, "C"), (3, "A"), (4, "L")),
            MoveType = Label(b.I32(Entity.MoveType), (0, "I"), (1, "A"), (2, "H")),
            Physics = Label(b.I32(Entity.Physics), (0, "N"), (1, "S"), (2, "C"), (3, "A")),
            AnimNo = ReadAnimNo(b.U32(Entity.Anim)),
            PosX = b.F32(Entity.PosX) - Entity.ScreenCenterX - g.F32(Game.CameraX),
            PosY = b.F32(Entity.PosY),
            VelX = b.F32(Entity.VelX) * facing,
            VelY = b.F32(Entity.VelY),
            Facing = facing,
            AttackMul = b.F32(Entity.AttackMul),
            HitPauseTime = b.I32(Entity.HitPauseTime),
            Contact = (ContactKind)b.I32(Entity.ContactKind),
            ContactTime = b.I32(Entity.ContactTime),
            HitShakeTime = b.I32(Entity.HitShakeTime),
            HitTime = b.I32(Entity.HitTime),
            FallDamage = b.I32(Entity.FallDamage),
            Damage = b.I32(Entity.Damage),
            HitBy = [.. Enumerable.Range(0, 2).Select(i => new HitBySlot(b.I32(Entity.HitByAttr + i * 4), b.I32(Entity.HitByTime + i * 4)))],
            HitOverride = [.. Enumerable.Range(0, 3).Select(i => Entity.HitOverride + i * Entity.HitOverrideStride)
                .Select(at => new HitOverrideSlot(b.I32(at + 4), b.I32(at + 8), b.I32(at + 12)))],
            PauseMoveTime = pauseMove,
            SuperMoveTime = superMove,
            IsFrozen = (g.I32(Game.PauseTime) > 0 && pauseMove <= 0) || (g.I32(Game.SuperPauseTime) > 0 && superMove <= 0),
            AssertFlags = Flags(b, Entity.Flags, Entity.FlagNames),
            TargetIds = [.. PoolItems(b.U32(Entity.TargetPool), 4).Select(t => idByAddress.GetValueOrDefault(t.U32(0), -1)).Where(id => id >= 0)],
            Var = b.Array<int>(Entity.Var, 60),
            FVar = b.Array<float>(Entity.FVar, 40),
            SysVar = b.Array<int>(Entity.SysVar, 5),
            SysFVar = b.Array<float>(Entity.SysFVar, 5),
            Detail = detail,
        };
    }

    private EntityDetail ReadDetail(uint address, Block b, Block g, Dictionary<uint, int> idByAddress)
    {
        int? Id(uint at) => idByAddress.TryGetValue(at, out var id) ? id : null;
        // パワーはチームの先頭の1体が持つ。
        var side = b.I32(Entity.Side);
        var leader = side is 1 or 2 ? memory.Read(g.U32(Game.EntityTable + (side - 1) * 4) + Entity.PowerPointer, 8) : null;
        int? Shared(int at) => leader is { } l ? memory.Read(l.U32(at), 4)?.I32(0) : null;
        var anim = b.U32(Entity.Anim);
        var tail = memory.Read(address + Tail.At, Tail.Size);
        var detail = new EntityDetail(memory, b, g, memory.Read(anim, Anim.Size) ?? memory.Read(anim, 16), tail, Shared(0), Shared(4),
            memory.Read(address + Entity.Links, 8) is { } links ? Id(links.U32(4)) : null,
            tail is { } t && g.I32(Game.NoP2) == 0 ? Id(t.U32(Tail.P2)) : null,
            [.. PoolItems(b.U32(Entity.TargetPool), 4).Select(t => memory.Read(t.U32(0) + Entity.HitId, 4)?.I32(0) ?? 0)]);
        if (keep) detail.Keep(_kept);
        return detail;
    }

    /// <summary>使用中の要素の位置を順に返す。途中に空きがあるため、件数に達するまで進む。</summary>
    private IEnumerable<Block> PoolItems(uint pool, int itemSize)
    {
        if (memory.Read(pool, Pool.Size) is not { } p) yield break;
        int count = p.I32(Pool.Count), capacity = p.I32(Pool.Capacity), stride = p.I32(Pool.Stride);
        if (stride < itemSize || count <= 0 || count > capacity || capacity > 1_000_000) yield break;
        const int step = 256;
        for (int start = 0, found = 0; start < capacity && found < count; start += step)
        {
            var n = Math.Min(step, capacity - start);
            if (memory.Read(p.U32(Pool.Index) + (uint)(start * Pool.EntrySize), n * Pool.EntrySize) is not { } index) yield break;
            for (var i = 0; i < n && found < count; i++)
            {
                if (index.I32(i * Pool.EntrySize + Pool.EntryUsed) == 0) continue;
                found++;
                if (memory.Read(p.U32(Pool.Items) + (uint)((start + i) * stride), itemSize) is { } item) yield return item;
            }
        }
    }

    private IEnumerable<ProjectileSnapshot> ReadProjectiles(Block owner, float cameraX)
    {
        var scale = memory.IsWide ? owner.F32(Mugen11View.Wide.OwnScale) : 1;
        return PoolItems(memory.Pointer(owner.U32(Entity.ProjectilePool)), Projectile.Size).Select(p => new ProjectileSnapshot(
            p.I32(Projectile.Id), owner.I32(Entity.PlayerId), p.I32(Projectile.AnimNo),
            (p.F32(Projectile.X) - cameraX) / scale, p.F32(Projectile.Y) / scale) { Raw = p });
    }

    private List<ExplodSnapshot> ReadExplods(Block g)
    {
        var result = new List<ExplodSnapshot>();
        if (memory.Read(g.U32(Game.ExplodPool), 12) is not { } pool) return result;
        int count = pool.I32(Explod.PoolCount), capacity = pool.I32(Explod.PoolCapacity);
        if (count <= 0 || count > capacity || capacity > 1_000_000) return result;
        const int step = 64;
        for (var start = 0; start < capacity && result.Count < count; start += step)
        {
            var n = Math.Min(step, capacity - start);
            if (memory.Read(pool.U32(Explod.PoolItems) + (uint)(start * Explod.Size), n * Explod.Size) is not { } items) break;
            for (var at = 0; at < n * Explod.Size; at += Explod.Size)
            {
                if (items.I32(at + Explod.Active) == 0) continue;
                result.Add(new ExplodSnapshot(items.I32(at + Explod.Id), items.I32(at + Explod.OwnerId), ReadAnimNo(items.U32(at + Explod.Anim)),
                    items.F32(at + Explod.X), items.F32(at + Explod.Y), items.I32(at + Explod.Age), items.I32(at + Explod.RemoveTime)));
            }
        }
        return result;
    }

    private int? ReadAnimNo(uint anim)
    {
        if (memory.Read(anim, 16) is not { } a) return null;
        var pool = memory.Read(memory.Pointer(a.U32(Anim.Table)), Pool.Size);
        var index = a.I32(Anim.Index);
        if (pool is not { } p || index < 0 || index >= p.I32(Pool.Capacity)) return null;
        return memory.Read(p.U32(Pool.Index) + (uint)(index * Pool.EntrySize + Pool.EntryKey), 4)?.I32(0);
    }

    private static string[] Flags(Block b, int at, string?[] names)
        => [.. names.Where((n, i) => n is not null && b.U8(at + i) != 0).Select(n => n!)];

    private static string Label(int value, params (int Value, string Text)[] known)
    {
        foreach (var k in known) if (k.Value == value) return k.Text;
        return $"?{value}";
    }
}
