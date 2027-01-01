using System.Globalization;
using static Workbench.Debug.WinMugenLayout;

namespace Workbench.Debug;

public enum ValueGroup { System, HitVar, Var, FVar, Map, Command, Const }

/// <summary>1つの値。Text がある時は文字の値で、Number は使わない。</summary>
public readonly record struct EntityValue(string Name, ValueGroup Group, double Number, string? Text = null, bool IsInteger = true)
{
    /// <summary>調べられない時の値。相手がいない、古い記録に入っていない、など。</summary>
    public const string None = "-";

    public override string ToString() => Text ?? (IsInteger ? Number.ToString("0", CultureInfo.InvariantCulture) : Number.ToString("0.####", CultureInfo.InvariantCulture));

    /// <summary>引数を自分で決めるトリガー。一覧には並ばず、名前で呼ぶ。</summary>
    public static readonly string[] Functions =
        ["numhelper", "numexplod", "numtarget", "numprojid", "projhittime", "projguardedtime", "projcontacttime", "projcanceltime",
         "animexist", "selfanimexist", "playeridexist", "animelemtime", "animelemno"];

    /// <summary>番号は、MUGENの中の並び。</summary>
    private static readonly string[] HitVars =
        ["xveladd", "yveladd", "type", "animtype", "airtype", "groundtype", "damage", "hitcount", "fallcount", "hitshaketime", "hittime", "slidetime",
         "ctrltime", "recovertime", "xoff", "yoff", "zoff", "xvel", "yvel", "yaccel", "chainid", "guarded", "isbound", "fall", "fall.damage",
         "fall.xvel", "fall.yvel", "fall.recover", "fall.time", "fall.recovertime", "fall.kill", "fall.envshake.time", "fall.envshake.dir",
         "fall.envshake.ampl", "fall.envshake.freq", "fall.envshake.phase"];

    /// <summary>実体の中の位置。小数は負にしてある。</summary>
    private static readonly int[] HitVarAt =
        [0x100C, 0x1010, 0x1018, 0x101C, 0x1020, 0x1024, 0x1028, 0x102C, 0x1030, 0x1034, 0x1038, 0x103C,
         0x1040, 0x1044, -0x104C, -0x1050, -0x1054, -0x1058, -0x105C, -0x1060, 0x1064, 0x1068, 0x106C, 0x1070, 0x1074,
         -0x1078, -0x107C, 0x1080, 0x1084, 0x1088, 0x108C, 0x1094, 0x1098, -0x10A0, -0x109C, -0x10A4];

    /// <summary>実体の Const の位置から、4バイトずつこの順に並ぶ。* は小数。</summary>
    private static readonly string[] Consts =
        ["data.life", "data.power", "data.attack", "size.attack.z.width.front", "size.attack.z.width.back", "data.airjuggle", "size.attack.dist",
         "size.proj.attack.dist", "data.defence", "*data.fall.defence_mul", "data.liedown.time", "*size.xscale", "*size.yscale", "size.ground.back",
         "size.ground.front", "size.air.back", "size.air.front", "size.z.width", "size.height", "size.proj.doscale", "size.head.pos.x", "size.head.pos.y",
         "size.mid.pos.x", "size.mid.pos.y", "size.shadowoffset", "*velocity.walk.fwd.x", "*velocity.walk.back.x", "*velocity.walk.up.x",
         "*velocity.walk.down.x", "*velocity.run.fwd.x", "*velocity.run.fwd.y", "*velocity.run.back.x", "*velocity.run.back.y", "*velocity.run.down.x",
         "*velocity.run.down.y", "*velocity.run.up.x", "*velocity.run.up.y", "*velocity.jump.y", "*velocity.jump.neu.x", "*velocity.jump.fwd.x",
         "*velocity.jump.back.x", "*velocity.jump.up.x", "*velocity.jump.down.x", "*velocity.runjump.y", "*velocity.runjump.fwd.x",
         "*velocity.runjump.back.x", "*velocity.runjump.up.x", "*velocity.runjump.down.x", "movement.airjump.num", "movement.airjump.height",
         "*velocity.airjump.y", "*velocity.airjump.neu.x", "*velocity.airjump.fwd.x", "*velocity.airjump.back.x", "*velocity.airjump.up.x",
         "*velocity.airjump.down.x", "*movement.yaccel", "*movement.stand.friction", "*movement.crouch.friction", "data.sparkno", "data.guard.sparkno",
         "data.ko.echo", "size.draw.offset.x", "size.draw.offset.y", "data.intpersistindex", "data.floatpersistindex"];

    internal static IEnumerable<string> HitVarNames => HitVars;
    internal static IEnumerable<string> ConstNames => Consts.Select(c => c.TrimStart('*'));

    /// <summary>IKEMENが答えた値を、読む側が知っている場所に置く。</summary>
    internal static void PutHitVar(Block b, int i, double value) => b.Put(HitVarAt[i], value);
    internal static void PutConst(Block b, int i, double value) => b.Put((Consts[i][0] == '*' ? -1 : 1) * (Entity.Const + i * 4), value);

    /// <summary>変数一覧に並べる順の、全部の値。名前は同名のトリガーに合わせる。</summary>
    public static List<EntityValue> Of(EntitySnapshot e, GameSnapshot g) => [.. Enum.GetValues<ValueGroup>().SelectMany(group => Of(e, g, group))];

    public static List<EntityValue> Of(EntitySnapshot e, GameSnapshot g, ValueGroup group)
    {
        var raw = e.Detail?.Raw;
        EntityValue At(string name, int at, bool isInteger)
            => raw is not { } b ? new(name, group, 0, None) : isInteger ? new(name, group, b.I32(at)) : new(name, group, b.F32(at), IsInteger: false);
        switch (group)
        {
            case ValueGroup.System: return e.Detail?.Reported is { } told ? Reported(System(e, g), told) : System(e, g);
            case ValueGroup.HitVar: return [.. HitVars.Select((n, i) => At($"gethitvar({n})", Math.Abs(HitVarAt[i]), HitVarAt[i] > 0))];
            case ValueGroup.Const: return [.. Consts.Select((n, i) => e.Detail is { IsWide: true } && n == "size.z.width" ? new($"const({n})", group, 0, None) // 1.1b1 にはない
                : At($"const({n.TrimStart('*')})", Entity.Const + i * 4, n[0] != '*'))];
            case ValueGroup.Command: return [.. e.Detail?.Commands().Select(c => new EntityValue($"command({c.Name})", group, c.Active ? 1 : 0)) ?? []];
            case ValueGroup.Map: return [.. e.Detail?.Maps.Select(m => Told($"map({m.Name})", group, m.Value)) ?? []];
            case ValueGroup.Var: return [.. e.Var.Select((v, i) => new EntityValue($"var({i})", group, v))];
            default: return [.. e.FVar.Select((v, i) => new EntityValue($"fvar({i})", group, v, IsInteger: false))];
        }
    }

    /// <summary>名前で1つだけ引く。引数のあるトリガーも書ける。そういう値がなければ null。</summary>
    public static EntityValue? Find(string name, EntitySnapshot e, GameSnapshot g)
    {
        if (Call(name) is var (function, argument))
        {
            if (Functions.Contains(function)) return int.TryParse(argument, out var n) ? Invoke(name, function, n, e, g) : null;
            ValueGroup? group = function switch
            {
                "var" => ValueGroup.Var, "fvar" => ValueGroup.FVar, "map" => ValueGroup.Map, "gethitvar" => ValueGroup.HitVar, "const" => ValueGroup.Const, "command" => ValueGroup.Command, _ => null,
            };
            if (group is { } inside) return First(Of(e, g, inside), name);
        }
        return First(Of(e, g, ValueGroup.System), name);
    }

    /// <summary>エンジンが自分で答えた値を優先し、そのエンジンにしかない値は後ろに足す。</summary>
    private static List<EntityValue> Reported(List<EntityValue> values, List<(string Name, string Value)> told)
    {
        var at = values.Select((v, i) => (v.Name, i)).ToDictionary(v => v.Name, v => v.i);
        foreach (var (name, text) in told)
        {
            var value = Told(name, ValueGroup.System, text);
            if (at.TryGetValue(name, out var i)) values[i] = value; else values.Add(value);
        }
        return values;
    }

    private static EntityValue Told(string name, ValueGroup group, string text)
        => double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var n) ? new(name, group, n, IsInteger: n == Math.Floor(n)) : new(name, group, 0, text.Length == 0 ? None : text);

    private static EntityValue? First(List<EntityValue> values, string name)
    {
        foreach (var v in values) if (v.Name == name) return v;
        return null;
    }

    private static (string Function, string Argument)? Call(string name)
        => name.IndexOf('(') is > 0 and var open && name.EndsWith(')') ? (name[..open], name[(open + 1)..^1]) : null;

    /// <summary>書かれた名前を、一覧と同じ形にそろえる。監視できない名前なら null。コマンドの名前は大文字と小文字を区別する。</summary>
    public static string? Normalize(string text)
    {
        text = text.Trim();
        if (Call(text) is not var (function, argument)) return SystemNames.Value.FirstOrDefault(n => n.Equals(string.Join(' ', text.Split(' ', StringSplitOptions.RemoveEmptyEntries)), StringComparison.OrdinalIgnoreCase));
        (function, argument) = (function.Trim().ToLowerInvariant(), argument.Trim().Trim('"'));
        if (function == "command") return argument.Length > 0 ? $"command({argument})" : null;
        argument = argument.ToLowerInvariant();
        if (Functions.Contains(function)) return int.TryParse(argument, out var id) ? $"{function}({id})" : null;
        var name = $"{function}({argument})";
        var known = function switch
        {
            "var" => int.TryParse(argument, out var n) && n is >= 0 and < 60 && $"{n}" == argument,
            "fvar" => int.TryParse(argument, out var n) && n is >= 0 and < 40 && $"{n}" == argument,
            "map" => argument.Length > 0,
            "gethitvar" => HitVars.Contains(argument),
            "const" => Consts.Any(c => c.TrimStart('*') == argument),
            _ => SystemNames.Value.Contains(name),
        };
        return known ? name : null;
    }

    /// <summary>選べる名前。引数のあるものは、最後に書き方の見本を並べる。</summary>
    public static IEnumerable<string> Names => [.. Of(Blank, NoGame).Select(v => v.Name).Union(IkemenScript.Items.Select(i => i.Name)), .. Functions.Select(f => $"{f}(0)")];

    private static readonly Lazy<string[]> SystemNames = new(() => [.. System(Blank, NoGame).Select(v => v.Name).Union(IkemenScript.Items.Select(i => i.Name))]);
    private static GameSnapshot NoGame => new(0, 0, 0, 0, 0, 0, [], [], [], []);
    private static EntitySnapshot Blank => new()
    {
        Slot = 0, PlayerId = 0, Name = "", Side = 1, IsHelper = false, Life = 0, Power = 0, Alive = true, Ctrl = false, StateNo = 0, PrevStateNo = 0,
        StateType = "", MoveType = "", Physics = "", PosX = 0, PosY = 0, VelX = 0, VelY = 0, Facing = 1, AttackMul = 1, HitPauseTime = 0,
        Contact = ContactKind.None, ContactTime = 0, HitShakeTime = 0, HitTime = 0, FallDamage = 0, HitBy = [new(0, 0), new(0, 0)], HitOverride = [new(0, 0, 0), new(0, 0, 0), new(0, 0, 0)],
        PauseMoveTime = 0, SuperMoveTime = 0, IsFrozen = false, AssertFlags = [], TargetIds = [], Var = new int[60], FVar = new float[40], SysVar = new int[5], SysFVar = new float[5],
    };

    private static EntityValue Invoke(string name, string function, int n, EntitySnapshot e, GameSnapshot g)
    {
        var d = e.Detail;
        var raw = d?.Raw;
        int? Shot(params int[] kinds) => raw is not { } b ? null
            : kinds.Contains(b.I32(Entity.ProjectileHitKind)) && (n == 0 || b.I32(Entity.ProjectileHitId) == n) ? b.I32(Entity.ProjectileHitTime) : -1;
        int? value = function switch
        {
            "numhelper" => Helpers(e, g).Count(h => n == 0 || h.HelperId == n),
            "numexplod" => g.Explods.Count(x => x.OwnerId == e.PlayerId && (n == -1 || x.Id == n)),
            "numtarget" => d?.TargetHitIds.Count(id => n == -1 || id == n),
            "numprojid" => Shots(e, g).Count(p => p.ProjId == n),
            "projhittime" => Shot(2), "projguardedtime" => Shot(1), "projcanceltime" => Shot(3), "projcontacttime" => Shot(1, 2),
            "animexist" => Flag(d?.HasAnim(n, false)), "selfanimexist" => Flag(d?.HasAnim(n, true)),
            "playeridexist" => Flag(Who(n, g) is not null),
            "animelemtime" => d?.AnimElemTime(n),
            _ => d?.AnimElemNo(n),
        };
        return new(name, ValueGroup.System, value ?? 0, value is null ? None : null);
    }

    private static int? Flag(bool? value) => value is { } b ? b ? 1 : 0 : null;
    private static EntitySnapshot? Who(int? id, GameSnapshot g)
    {
        if (id is not null) foreach (var e in g.Entities) if (e.PlayerId == id) return e;
        return null;
    }
    private static IEnumerable<EntitySnapshot> Helpers(EntitySnapshot e, GameSnapshot g)
    {
        var root = e.IsHelper ? e.Detail?.RootId : e.PlayerId;
        return g.Entities.Where(h => h.IsHelper && h.Detail?.RootId is { } its && its == root);
    }
    private static IEnumerable<ProjectileSnapshot> Shots(EntitySnapshot e, GameSnapshot g)
        => g.Projectiles.Where(p => p.RootId == e.PlayerId && p.Raw.Data is not null && p.Raw.I32(Projectile.Active) == 1);

    /// <summary>p2 ではない方の敵。p2 がヘルパーなどで決められない時、MUGENは遠い方を選ぶ。</summary>
    private static EntitySnapshot? FourthPlayer(List<EntitySnapshot> enemies, EntitySnapshot? p2, Func<EntitySnapshot?, float?> distance)
    {
        if (enemies.Count == 2) return enemies.Find(o => o != p2) is { } other && enemies.Contains(p2!) ? other
            : Math.Abs(distance(enemies[1]) ?? 0) <= Math.Abs(distance(enemies[0]) ?? 0) ? enemies[0] : enemies[1];
        // 1体だけの時は、p2 がその本人でもそのヘルパーでもない時だけ。
        return p2 is null || enemies.Count == 0 || (p2.IsHelper ? p2.Detail?.RootId : p2.PlayerId) == enemies[0].PlayerId ? null : enemies[0];
    }

    private static readonly (int Bit, string Name)[] AttackKinds =
        [(8, "NA"), (16, "SA"), (32, "HA"), (64, "NT"), (128, "ST"), (256, "HT"), (512, "NP"), (1024, "SP"), (2048, "HP")];

    /// <summary>「S, NA」のような文字を、MUGENの中のビットに直す。読めなければ0。</summary>
    internal static int AttackBits(string text)
    {
        var parts = text.ToUpperInvariant().Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 2 || parts[0].Any(c => c is not ('S' or 'C' or 'A'))) return 0;
        var bits = (parts[0].Contains('S') ? 1 : 0) | (parts[0].Contains('C') ? 2 : 0) | (parts[0].Contains('A') ? 4 : 0);
        foreach (var part in parts[1..])
        {
            var kinds = AttackKinds.Where(k => part.Length == 2 && k.Name[1] == (part[1] == 'P' ? 'P' : part[1]) && (part[0] == 'A' || k.Name[0] == part[0])).ToList();
            if (kinds.Count == 0) return 0;
            foreach (var k in kinds) bits |= k.Bit;
        }
        return bits;
    }

    /// <summary>攻撃中でなければ0。</summary>
    internal static int HitDefAttr(EntitySnapshot e) => e.MoveType == "A" && e.Detail is { } d ? d.Raw.I32(Entity.HitDefAttr) : 0;

    private static string AttackText(int bits) => (bits & 7) == 0 || bits >> 3 == 0 ? None
        : ((bits & 1) != 0 ? "S" : "") + ((bits & 2) != 0 ? "C" : "") + ((bits & 4) != 0 ? "A" : "") + ", " + string.Join(", ", AttackKinds.Where(k => (bits & k.Bit) != 0).Select(k => k.Name));

    private static List<EntityValue> System(EntitySnapshot e, GameSnapshot g)
    {
        var list = new List<EntityValue>(110);
        void Word(string name, string? value) => list.Add(new(name, ValueGroup.System, 0, value ?? None));
        void Int(string name, int? value) { if (value is { } n) list.Add(new(name, ValueGroup.System, n)); else Word(name, None); }
        void Float(string name, float? value) { if (value is { } n) list.Add(new(name, ValueGroup.System, n, IsInteger: false)); else Word(name, None); }
        void Bool(string name, bool? value) => Int(name, Flag(value));
        // MUGENは、当たった瞬間を1と数える。
        int Contact(ContactKind kinds) => (e.Contact & kinds) != 0 ? e.ContactTime + 1 : 0;

        var d = e.Detail;
        var raw = d?.Raw;
        int? At(int at) => raw?.I32(at);
        var p2 = Who(d?.P2Id, g);
        // 1.1b1 のトリガーは、ヘルパーの名前を本体の名前で答える。
        string? NameOf(EntitySnapshot? of) => of is { IsHelper: true, Detail: { IsWide: true } its } && Who(its.RootId, g) is { } owner ? owner.Name : of?.Name;
        var parent = Who(e.ParentId, g);
        var root = e.IsHelper ? Who(d?.RootId, g) : null;
        float? X(EntitySnapshot? to) => to?.Detail is { } other ? d?.DistX(other) : null;
        float? Y(EntitySnapshot? to) => to?.Detail is { } other ? d?.DistY(other) : null;
        var others = g.Entities.Where(o => !o.IsHelper && o.PlayerId != e.PlayerId && o.PlayerId != d?.RootId).ToList();
        var enemies = g.Entities.Where(o => !o.IsHelper && o.Side != e.Side && o.Side != 0 && e.Side != 0).ToList();

        Bool("alive", e.Alive); Int("life", e.Life); Int("lifemax", At(Entity.LifeMax)); Int("power", e.Power); Int("powermax", d?.PowerMax); Bool("ctrl", e.Ctrl);
        Int("stateno", e.StateNo); Int("prevstateno", e.PrevStateNo); Int("time", At(Entity.Time));
        Word("statetype", e.StateType); Word("movetype", e.MoveType); Word("physics", e.Physics);
        Int("anim", e.AnimNo); Int("animtime", d?.AnimTime); Int("animelemno(0)", d?.AnimElemNo(0));
        Float("pos x", e.PosX); Float("pos y", e.PosY); Float("vel x", e.VelX); Float("vel y", e.VelY);
        Float("screenpos x", d?.ScreenX); Float("screenpos y", d?.ScreenY);
        Int("facing", e.Facing); Float("attack", e.AttackMul);
        Int("frontedgedist", d?.EdgeDist(true, false)); Int("frontedgebodydist", d?.EdgeDist(true, true));
        Int("backedgedist", d?.EdgeDist(false, false)); Int("backedgebodydist", d?.EdgeDist(false, true));

        Word("p2name", NameOf(p2)); Int("p2life", p2?.Life); Int("p2stateno", p2?.StateNo); Word("p2statetype", p2?.StateType); Word("p2movetype", p2?.MoveType);
        Float("p2dist x", X(p2)); Float("p2dist y", Y(p2));
        Float("p2bodydist x", p2?.Detail is { } near ? d?.BodyDistX(near) : null); Float("p2bodydist y", Y(p2));
        Float("parentdist x", X(parent)); Float("parentdist y", Y(parent)); Float("rootdist x", X(root)); Float("rootdist y", Y(root));

        Int("movecontact", Contact(ContactKind.Guarded | ContactKind.Hit)); Int("movehit", Contact(ContactKind.Hit));
        Int("moveguarded", Contact(ContactKind.Guarded)); Int("movereversed", Contact(ContactKind.Reversed));
        Int("hitcount", At(Entity.HitCount)); Int("uniqhitcount", At(Entity.UniqHitCount)); Word("hitdefattr", AttackText(HitDefAttr(e)));
        Bool("inguarddist", d is null ? null : g.Entities.Any(o => o.Side != e.Side && o.Side != 0 && o.Detail?.Threatens(d, g.Projectiles) == true));
        Int("hitpausetime", e.HitPauseTime); Int("hitshaketime", e.HitShakeTime); Int("hittime", e.HitTime);
        Bool("hitshakeover", raw is null ? null : e.HitShakeTime < 1); Bool("hitover", raw is null ? null : e.HitTime < 0);
        Int("hitfall", At(0x1070)); Int("fall.damage", e.FallDamage); Bool("canrecover", raw is { } b ? b.I32(0x1080) != 0 && b.I32(0x1084) >= b.I32(0x1088) : null);
        Float("hitvel x", d?.HitVel(0x1058) * e.Facing); Float("hitvel y", d?.HitVel(0x105C));
        for (var i = 0; i < e.HitBy.Length; i++) Word($"hitby({i})", e.HitBy[i].Time == 0 ? None : $"{e.HitBy[i].Attr:X} / {e.HitBy[i].Time}F");
        for (var i = 0; i < e.HitOverride.Length; i++) Word($"hitoverride({i})", e.HitOverride[i].Time == 0 ? None : $"{e.HitOverride[i].StateNo} / {e.HitOverride[i].Time}F");
        Int("pausemovetime", e.PauseMoveTime); Int("supermovetime", e.SuperMoveTime); Bool("frozen", e.IsFrozen);
        Word("target", e.TargetIds.Length == 0 ? None : string.Join(' ', e.TargetIds));
        Word("stateowner", e.StateOwnerId is { } owner ? $"{owner}" : null);
        Word("assertspecial", e.AssertFlags.Length == 0 ? null : string.Join(' ', e.AssertFlags));

        Int("numhelper", Helpers(e, g).Count()); Int("numexplod", g.Explods.Count(x => x.OwnerId == e.PlayerId)); Int("numproj", Shots(e, g).Count());
        Int("numtarget", d?.TargetHitIds.Length); Int("numenemy", enemies.Count); Int("numpartner", others.Count(o => o.Side == e.Side));
        Int("id", e.PlayerId); Bool("ishelper", e.IsHelper); Word("name", NameOf(e)); Word("authorname", d?.Author);
        Word("p3name", others.FirstOrDefault(o => o.Side == e.Side)?.Name); Word("p4name", FourthPlayer(enemies, p2, X)?.Name);
        Int("palno", At(Entity.PalNo) + 1); Int("teamside", e.Side); Word("teammode", d?.TeamMode); Bool("ishometeam", d?.IsHomeTeam);
        for (var i = 0; i < e.SysVar.Length; i++) Int($"sysvar({i})", e.SysVar[i]);
        for (var i = 0; i < e.SysFVar.Length; i++) Float($"sysfvar({i})", e.SysFVar[i]);

        Int("roundno", g.RoundNo); Int("roundstate", g.RoundState); Int("roundsexisted", d?.RoundsExisted); Int("matchno", d?.MatchNo); Bool("matchover", d?.IsMatchOver);
        Bool("win", d?.Won(-1)); Bool("winko", d?.Won(1)); Bool("wintime", d?.Won(3)); Bool("winperfect", d?.WonPerfectly(g));
        Bool("lose", d?.Lost(-1)); Bool("loseko", d?.Lost(1)); Bool("losetime", d?.Lost(3)); Bool("drawgame", d?.Drawn);
        Int("gametime", g.GameTime); Int("roundtime", g.RoundTimeLeft); Int("tickspersecond", d?.TicksPerSecond); Int("pause", g.PauseTime); Int("superpause", g.SuperPauseTime);
        return list;
    }
}
