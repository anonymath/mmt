using System.Diagnostics;
using System.Globalization;
using System.IO.Pipes;
using System.Text;
using Workbench.Formats;
using static Workbench.Debug.WinMugenLayout;

namespace Workbench.Debug;

/// <summary>
/// IKEMENの中のLua (IkemenScript) から1コマ分ずつ値を受け取り、WinMUGENと同じ並びの仮のメモリに置く。読む側も記録も、版の違いを知らなくてよい。
/// IKEMENは返事を受け取るまで次のコマへ進まないので、1コマも欠けない。
/// </summary>
internal sealed class IkemenView : MemoryView, IDisposable
{
    public const string Name = "IKEMEN GO";
    private const uint GameAt = 0x100000, NamesAt = 0x120000, EntitiesAt = 0x1000000, EntityStep = 0x8000, CharactersAt = 0x2000000, CharacterStep = 0x4000, ExplodsAt = 0x3000000;
    /// <summary>実体ごとの、アニメ、ターゲット、飛び道具、答えた値の文字を置く場所。</summary>
    private const int AnimAt = 0x4000, TargetsAt = 0x4100, ShotsAt = 0x4200, ShotItemsAt = 0x4600, TextAt = 0x6000, MapsAt = 0x7000, TextSize = 0xFF0, MaxShots = 8;

    private readonly NamedPipeServerStream _pipe;
    private readonly string _folder, _file;
    private readonly Thread _thread;
    private readonly Lock _sending = new();
    private readonly StringBuilder _commands = new();
    private readonly Dictionary<int, double[]> _consts = [], _hitVars = [];
    private readonly Dictionary<int, int> _received = [];
    private readonly Dictionary<string, (uint At, string[] Names)> _characters = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<(int Player, string Def)> _named = [];
    private volatile Dictionary<uint, byte[]> _pages = [];
    private volatile Action<int?>? _frame;
    private int _lastTime = -1, _fast, _boxes, _text, _target;
    private volatile bool _closed;

    /// <summary>試合が終わって、次の引数を待っている。</summary>
    public volatile bool IsWaiting;

    /// <summary>次の試合の引数を渡す。渡す前に届いた「待っている」を、渡した後のものと取り違えない。</summary>
    public void Continue(IEnumerable<string> arguments) { lock (_sending) { _commands.Append("next\t").AppendJoin('\t', arguments).Append('\n'); IsWaiting = false; } }

    public IkemenView(string folder)
    {
        _folder = folder;
        var name = $"mmt-{Environment.ProcessId}-{Guid.NewGuid():N}";
        PipePath = @"\\.\pipe\" + name;
        _pipe = new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly, 1 << 16, 1 << 20);
        _file = Path.Combine(folder, "external", "mods", IkemenScript.FileName);
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_file)!);
            File.WriteAllText(_file, IkemenScript.Text());
        }
        catch { _pipe.Dispose(); throw; }
        CommandNames = (character, _, _) => { lock (_characters) return _characters.Values.FirstOrDefault(c => c.At == character).Names ?? []; };
        _thread = new Thread(Run) { IsBackground = true, Name = "IKEMEN link" };
        _thread.Start();
    }

    /// <summary>1コマ分を並べ直すのにかかった、最長の時間。</summary>
    public double BuildMs { get; private set; }
    public string PipePath { get; }

    /// <summary>動いている間は null。</summary>
    public Func<uint?> ExitCode { get; set; } = () => null;

    /// <summary>エンジンのデバッグ表示。起動してすぐに入れる。見張る側が、コマを受け取るたびに読む。</summary>
    public IkemenConsole? Console { get; set; }
    public override bool IsScripted => true;
    public override string EngineName => Name;

    /// <summary>1コマ受け取るたびに、試合の時間を渡して呼ぶ。時間が進まずに画面だけが出た時は null。戻るまでIKEMENは待つ。</summary>
    public Action<int?>? Frame { set => _frame = value; }

    /// <summary>次の返事に付ける。</summary>
    public void Send(string command) { lock (_sending) _commands.Append(command).Append('\n'); }

    public override Block? Read(uint address, int size)
    {
        var pages = _pages;
        var data = new byte[size];
        for (var done = 0; done < size;)
        {
            var at = address + (uint)done;
            if (!pages.TryGetValue(at & ~0xFFFu, out var page)) return null;
            var n = Math.Min(size - done, 0x1000 - (int)(at & 0xFFF));
            page.AsSpan((int)(at & 0xFFF), n).CopyTo(data.AsSpan(done));
            done += n;
        }
        return new Block(data);
    }

    private void Run()
    {
        try
        {
            _pipe.WaitForConnectionAsync().GetAwaiter().GetResult();
            using var reader = new StreamReader(_pipe, new UTF8Encoding(false), false, 1 << 16, leaveOpen: true);
            List<string> lines = [];
            while (!_closed && reader.ReadLine() is { } line)
            {
                if (line != "E") { lines.Add(line); continue; }
                var rests = lines is ["W"];
                try { Take(lines); }
                catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException or FormatException or IndexOutOfRangeException or ArgumentException or OverflowException) { Trace.WriteLine(e); _pages = []; }
                lines.Clear();
                string reply;
                lock (_sending) { reply = _commands + "ok\n"; _commands.Clear(); IsWaiting = rests && !reply.Contains("next\t"); }
                _pipe.Write(Encoding.UTF8.GetBytes(reply));
                _pipe.Flush();
            }
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException or InvalidOperationException or OperationCanceledException) { }
        _pages = [];
    }

    private void Take(List<string> lines)
    {
        var head = lines[0].Split('\t');
        if (head[0] == "C") Console?.Find(IkemenScript.Mark);
        if (head[0] != "F") { (_pages, _lastTime) = ([], -1); _consts.Clear(); _hitVars.Clear(); _received.Clear(); _named.Clear(); if (head[0] == "S") _frame?.Invoke(null); return; }
        var time = Whole(head[1]);
        var isNew = time != _lastTime;
        var start = Stopwatch.GetTimestamp();
        Build(head, [.. lines.Skip(1).Select(l => l.Split('\t'))], time, isNew);
        BuildMs = Math.Max(BuildMs, Stopwatch.GetElapsedTime(start).TotalMilliseconds);
        if (!isNew) { if (head[2] != "1") _frame?.Invoke(null); return; } // 止めている間は、同じコマが届き続ける
        _lastTime = time;
        _frame?.Invoke(time);
    }

    // ---- 仮のメモリを作る

    private static double Number(string text) => double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var n) && double.IsFinite(n) ? n : 0;
    private static int Whole(string text) => (int)Math.Clamp(Number(text), int.MinValue, int.MaxValue);

    private sealed class Space
    {
        public Dictionary<uint, byte[]> Pages { get; } = [];
        public void Write(uint address, ReadOnlySpan<byte> data)
        {
            while (data.Length > 0)
            {
                var start = address & ~0xFFFu;
                if (!Pages.TryGetValue(start, out var page)) Pages[start] = page = new byte[0x1000];
                var n = Math.Min(data.Length, 0x1000 - (int)(address - start));
                data[..n].CopyTo(page.AsSpan((int)(address - start)));
                address += (uint)n;
                data = data[n..];
            }
        }
        public void Int(uint address, long value) => Write(address, BitConverter.GetBytes((int)value));
        public void Real(uint address, double value) => Write(address, BitConverter.GetBytes((float)value));

        /// <summary>可変長の一覧の管理欄。</summary>
        public void List(uint at, uint items, uint index, int count, int stride)
        {
            Int(at + Pool.Count, count); Int(at + Pool.Capacity, count); Int(at + Pool.Stride, stride); Int(at + Pool.Items, items); Int(at + Pool.Index, index);
            for (var i = 0; i < count; i++) Int(index + (uint)(i * Pool.EntrySize), 1);
        }

        /// <summary>アニメの番号だけがわかる形。</summary>
        public void Anim(uint at, int number)
        {
            Int(at + WinMugenLayout.Anim.Table, at + 0x24);
            Int(at + 0x24, at + 0x28);
            List(at + 0x28, 0, at + 0x48, 1, 4);
            Int(at + 0x48 + Pool.EntryKey, number);
        }
    }

    private static uint EntityAt(int slot) => EntitiesAt + (uint)slot * EntityStep;

    private void Build(string[] head, string[][] rows, int time, bool isNew)
    {
        var s = new Space();
        s.Int(GamePointer, GameAt);
        s.Int(TicksPerSecond, 60);
        s.Write(Paused, [(byte)(head[2] == "1" ? 1 : 0)]);
        // 読む側がまとめて読む範囲は、全部用意する。
        s.Write(GameAt, new byte[0xD000]);
        s.Int(GameAt + Game.Time, time); s.Int(GameAt + Game.RoundState, Whole(head[3])); s.Int(GameAt + Game.RoundNo, Whole(head[4])); s.Int(GameAt + Game.RoundTimeLeft, Whole(head[5]));
        s.Int(GameAt + Game.MatchNo, Whole(head[6])); s.Int(GameAt + Game.Winner, Math.Max(0, Whole(head[7])));
        s.Int(GameAt + Game.Fast, _fast); s.Int(GameAt + Game.Boxes, _boxes); s.Int(GameAt + Game.DebugText, _text); s.Int(GameAt + Game.DebugTarget, _target); s.Int(GameAt + Game.DebugAllowed, 1);
        var items = IkemenScript.Items;
        s.Write(NamesAt, Encoding.UTF8.GetBytes(string.Join('\t', items.Select(i => i.Name)) + "\0"));

        int Column(string name) => Array.FindIndex(items, i => i.Name == name);
        int Extra(string name) => items.Length + Array.IndexOf(IkemenScript.Extras, name);
        void Text(uint at, string line)
        {
            var text = Encoding.UTF8.GetBytes(line);
            s.Write(at, text.AsSpan(0, Math.Min(text.Length, TextSize)));
            s.Write(at + (uint)Math.Min(text.Length, TextSize), [0]);
        }
        var slots = new Dictionary<int, int>();
        for (var i = 0; i < rows.Length; i++) slots[Whole(rows[i][0])] = i;
        List<string> explods = [];
        for (var i = 0; i < rows.Length; i++)
        {
            var row = rows[i];
            string Of(string name) => row[Column(name)];
            uint Who(string name) => slots.TryGetValue(Whole(row[Extra(name)]), out var slot) ? EntityAt(slot) : 0;
            var at = EntityAt(i);
            s.Int(GameAt + Game.EntityTable + (uint)i * 4, at);
            var b = new Block(new byte[Tail.At + Tail.Size]);
            for (var c = 0; c < items.Length; c++) if (items[c].At != 0) b.Put(items[c].At, Number(row[c]));
            var (id, facing) = (Whole(row[0]), Whole(Of("facing")) < 0 ? -1 : 1);
            b.Put(Entity.Exists, 1);
            b.Put(Entity.Number, i + 1);
            b.Put(Entity.Facing, facing);
            b.Put(-Entity.PosX, Number(Of("pos x")) + Entity.ScreenCenterX);
            b.Put(-Entity.VelX, Number(Of("vel x")) * facing);
            b.Put(Entity.StateType, "SCAL".IndexOf(Of("statetype")[..1], StringComparison.Ordinal) + 1);
            b.Put(Entity.MoveType, "IAH".IndexOf(Of("movetype")[..1], StringComparison.Ordinal));
            b.Put(Entity.Physics, "NSCA".IndexOf(Of("physics")[..1], StringComparison.Ordinal));
            b.Put(Entity.StateOwner, Whole(row[Extra("owner")]) is var owner && owner != id && slots.TryGetValue(owner, out var its) ? its + 1 : -1);
            b.Put(Entity.HelperId, Whole(row[Extra("helperid")]));
            b.Put(Entity.ParentId, Whole(row[Extra("parent")]));
            b.Put(Entity.PalNo, Whole(Of("palno")) - 1);
            b.Put(Entity.Links + 4, Who("root"));
            b.Put(Tail.At + Tail.P2, Who("p2"));
            b.Put(Entity.Links, Who("parent"));
            int hit = Whole(Of("movehit")), guarded = Whole(Of("moveguarded")), reversed = Whole(Of("movereversed"));
            b.Put(Entity.ContactKind, (hit > 0 ? 2 : 0) | (guarded > 0 ? 1 : 0) | (reversed > 0 ? 4 : 0));
            b.Put(Entity.ContactTime, Math.Max(0, Math.Max(hit, Math.Max(guarded, reversed)) - 1));
            var label = EngineText.Ansi.GetBytes(Of("name"));
            label.AsSpan(0, Math.Min(label.Length, Entity.NameLength - 1)).CopyTo(b.Data.AsSpan(Entity.Name));
            var flags = row[Extra("flags")];
            for (var f = 0; f < flags.Length; f++)
                if (flags[f] == '1') { if (f < Entity.FlagNames.Length) b.Data[Entity.Flags + f] = 1; else s.Write(GameAt + Game.Flags + (uint)(f - Entity.FlagNames.Length), [1]); }

            var next = items.Length + IkemenScript.Extras.Length;
            var hitVars = EntityValue.HitVarNames.Count();
            if (row[next] == "=") next++;
            else (_hitVars[id], next) = ([.. row.Skip(next).Take(hitVars).Select(Number)], next + hitVars);
            if (_hitVars.TryGetValue(id, out var hurt)) for (var n = 0; n < hurt.Length; n++) EntityValue.PutHitVar(b, n, hurt[n]);
            b.Put(Entity.Attacker, Who("attacker"));
            for (var n = 0; n < 60; n++) b.Put(Entity.Var + n * 4, Number(row[next++]));
            for (var n = 0; n < 40; n++) b.Put(-(Entity.FVar + n * 4), Number(row[next++]));
            for (var n = 0; n < 5; n++) b.Put(Entity.SysVar + n * 4, Number(row[next++]));
            for (var n = 0; n < 5; n++) b.Put(-(Entity.SysFVar + n * 4), Number(row[next++]));
            if (row.Length > next) _consts[id] = [.. row.Skip(next).Select(Number)];
            if (_consts.TryGetValue(id, out var consts)) for (var n = 0; n < consts.Length; n++) EntityValue.PutConst(b, n, consts[n]);

            // 受けたダメージの合計が増えた分が、このコマのダメージ。
            var received = Whole(Of("receiveddamage"));
            var before = _received.GetValueOrDefault(id);
            b.Put(Entity.Damage, received > before ? received - before : 0);
            b.Put(Entity.OwnTime, time);
            if (isNew) _received[id] = received;

            // IKEMENは、ヘルパーのキャラをいつも select.def の最初のものと答える。本体の行から取る。
            var body = slots.TryGetValue(Whole(row[Extra("root")]), out var bodyAt) ? rows[bodyAt] : row;
            b.Put(Entity.Character, Character(s, body[Extra("character")], body[Column("name")], body[Column("authorname")], Whole(Of("playerno"))));
            for (var c = 0; row[Extra("commands")] is var active && c < Math.Min(active.Length, Entity.CommandLimit); c++) b.Data[Entity.Commands + c] = (byte)(active[c] - '0');
            s.Anim(at + AnimAt, Whole(Of("anim")));
            b.Put(Entity.Anim, at + AnimAt);

            uint[] targets = [.. row[Extra("targets")].Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(Whole).Where(slots.ContainsKey).Select(x => EntityAt(slots[x]))];
            s.List(at + TargetsAt, at + TargetsAt + 0x20, at + TargetsAt + 0x50, targets.Length, 4);
            for (var n = 0; n < targets.Length; n++) s.Int(at + TargetsAt + 0x20 + (uint)n * 4, targets[n]);
            b.Put(Entity.TargetPool, at + TargetsAt);

            string[][] shots = [.. row[Extra("projectiles")].Split(';', StringSplitOptions.RemoveEmptyEntries).Take(MaxShots).Select(x => x.Split(' '))];
            s.Int(at + ShotsAt, at + ShotsAt + 4);
            s.List(at + ShotsAt + 4, at + ShotItemsAt, at + ShotsAt + 0x40, shots.Length, Projectile.Size);
            for (var n = 0; n < shots.Length; n++)
            {
                var p = new Block(new byte[Projectile.Size]);
                p.Put(Projectile.Id, Number(shots[n][0])); p.Put(Projectile.Active, 1); p.Put(Projectile.AnimNo, Number(shots[n][1]));
                p.Put(-Projectile.X, Number(shots[n][2]) + Entity.ScreenCenterX); p.Put(-Projectile.Y, Number(shots[n][3])); p.Put(Projectile.Facing, Number(shots[n][4]));
                s.Write(at + ShotItemsAt + (uint)(n * Projectile.Size), p.Data);
            }
            b.Put(Entity.ProjectilePool, at + ShotsAt);
            explods.AddRange(row[Extra("explods")].Split(';', StringSplitOptions.RemoveEmptyEntries).Select(x => $"{id} {x}"));
            s.Write(at, b.Data);
            Text(at + TextAt, string.Join('\t', row.Take(items.Length)));
            Text(at + MapsAt, row[Extra("maps")]);
        }

        s.Int(GameAt + Game.ExplodPool, ExplodsAt);
        s.Int(ExplodsAt + Explod.PoolItems, ExplodsAt + 0x10000); s.Int(ExplodsAt + Explod.PoolCapacity, explods.Count); s.Int(ExplodsAt + Explod.PoolCount, explods.Count);
        for (var n = 0; n < explods.Count; n++)
        {
            var (x, at, anim) = (explods[n].Split(' '), ExplodsAt + 0x10000 + (uint)(n * Explod.Size), ExplodsAt + 0x100000 + (uint)(n * 0x80));
            s.Write(at, new byte[Explod.Size]);
            s.Int(at, 1); s.Int(at + Explod.OwnerId, Whole(x[0])); s.Int(at + Explod.Id, Whole(x[1])); s.Int(at + Explod.Anim, anim);
            s.Real(at + Explod.X, Number(x[3]) + Entity.ScreenCenterX); s.Real(at + Explod.Y, Number(x[4])); s.Int(at + Explod.Age, Whole(x[5])); s.Int(at + Explod.RemoveTime, Whole(x[6]));
            s.Anim(anim, Whole(x[2]));
        }
        _pages = s.Pages;
    }

    /// <summary>キャラの記録。名前、作者、DEF、コマンドを置き、コマンドの名前をIKEMENに教える。</summary>
    private uint Character(Space s, string def, string name, string author, int player)
    {
        (uint At, string[] Names) found;
        int count;
        lock (_characters)
        {
            if (!_characters.TryGetValue(def, out found)) _characters[def] = found = (CharactersAt + (uint)_characters.Count * CharacterStep, Commands(def));
            count = _characters.Count;
        }
        string[] distinct = [.. found.Names.Distinct()];
        if (_named.Add((player, def)))
        {
            Send("names\t" + player + "\t" + string.Join('\t', distinct.Take(Entity.CommandLimit)));
            Send("maps\t" + player + "\t" + string.Join('\t', Debug.CommandNames.Maps(_folder, def)));
        }
        void Text(uint at, string text, int size) { var b = EngineText.Ansi.GetBytes(text); s.Write(at, b.AsSpan(0, Math.Min(b.Length, size - 1))); }
        var data = found.At;
        s.Write(data, new byte[0x1000]);
        Text(data, name, Entity.NameLength);
        Text(data + WinMugenLayout.Character.Author, author, 64);
        s.Int(data + WinMugenLayout.Character.CommandItems, data + 0x1000); s.Int(data + WinMugenLayout.Character.CommandItems + 4, found.Names.Length); s.Int(data + WinMugenLayout.Character.CommandItems + 8, found.Names.Length);
        for (var i = 0; i < found.Names.Length; i++) s.Int(data + 0x1000 + (uint)(i * WinMugenLayout.Character.CommandSize + WinMugenLayout.Character.CommandNumber), Array.IndexOf(distinct, found.Names[i]));
        // 読み込んだキャラの表は、隙間なく並べる。
        var record = CharactersAt - 0x100000 + (data - CharactersAt) / CharacterStep * CharacterCache.Size;
        s.Write(record, new byte[CharacterCache.Size]);
        s.Int(record, 1); s.Int(record + CharacterCache.Data, data);
        var slash = def.LastIndexOfAny(['/', '\\']) + 1;
        Text(record + CharacterCache.Folder, def[..slash], 256); Text(record + CharacterCache.DefName, def[slash..], 256);
        s.Int(GameAt + Game.CharacterCache, CharactersAt - 0x100000); s.Int(GameAt + Game.CharacterCache + 4, count); s.Int(GameAt + Game.CharacterCache + 8, count);
        return data;
    }

    private string[] Commands(string def)
    {
        // 置き場所 (0x3000) に収まる分だけ。
        return Debug.CommandNames.Load(_folder, def) is { } names ? [.. names.Take(500)] : [];
    }

    /// <summary>IKEMENが答えた、名前と値。</summary>
    public static List<(string, string)>? Reported(MemoryView memory, Block entity)
    {
        if (Text(memory, NamesAt, 0x1000) is not { } names || Text(memory, EntityAt(entity.I32(Entity.Number) - 1) + TextAt, 0x1000) is not { } values) return null;
        return [.. names.Split('\t').Zip(values.Split('\t'))];
    }

    /// <summary>map変数の、名前と値。</summary>
    public static List<(string, string)> Maps(MemoryView memory, Block entity)
        => Text(memory, EntityAt(entity.I32(Entity.Number) - 1) + MapsAt, 0x1000) is { Length: > 0 } text ? [.. text.Split('\x1F').Chunk(2).Where(p => p.Length == 2).Select(p => (p[0], p[1]))] : [];

    private static string? Text(MemoryView memory, uint at, int size) => memory.Read(at, size) is { } b && b.Data.AsSpan().IndexOf((byte)0) is >= 0 and var end ? Encoding.UTF8.GetString(b.Data, 0, end) : null;

    // ---- 操作

    /// <summary>MUGENへの書き込みと同じ意味のことを、Luaに頼む。</summary>
    public void Set(uint address, int value)
    {
        if (address == Paused) Send(value != 0 ? "pause" : "run");
        else if (address == GameAt + Game.RoundTimeLeft) Send($"time\t{value}");
        else if (address == GameAt + Game.Fast) { _fast = value; Send($"speed\t{(value != 0 ? 8 : 1)}"); }
        else if (address == GameAt + Game.Boxes) { _boxes = value; Send($"boxes\t{value}"); }
        else if (address == GameAt + Game.DebugText) { _text = value; Send($"text\t{value}"); }
        else if (address == GameAt + Game.DebugTarget) _target = value;
    }

    public void Dispose()
    {
        if (_closed) return;
        _closed = true;
        _pipe.Dispose();
        try { File.Delete(_file); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } // 残っても、ツールから起動しない限り何もしない
    }
}

/// <summary>IKEMENから届くコマを、見張りのスレッドへ渡す。</summary>
internal sealed class IkemenGate(IkemenView view, Action<int> finished, Action presenting, Action<long> idle, Action<uint> exiting) : IFrameGate
{
    private readonly SemaphoreSlim _arrived = new(0), _done = new(0);
    private int? _time;

    public bool WatchesScreen { get; set; }
    public uint MainThread => 0;
    public int CurrentTime { get; private set; }
    public void Restart() => CurrentTime = 0;

    public uint? Run(CancellationToken stop)
    {
        var last = Environment.TickCount64;
        view.Frame = time =>
        {
            if (time is null && !WatchesScreen) return;
            _time = time;
            _arrived.Release();
            while (!_done.Wait(100)) if (stop.IsCancellationRequested) return;
        };
        try
        {
            while (!stop.IsCancellationRequested)
            {
                if (_arrived.Wait(100))
                {
                    CurrentTime = _time ?? CurrentTime;
                    try { if (_time is null) presenting(); else finished(CurrentTime); }
                    finally { _done.Release(); }
                    last = Environment.TickCount64;
                    continue;
                }
                if (view.ExitCode() is { } code)
                {
                    exiting(code);
                    return code;
                }
                if (Environment.TickCount64 - last >= 500) idle(Environment.TickCount64 - last);
            }
            return null;
        }
        finally { view.Frame = null; }
    }
}

/// <summary>MugenControl と同じ操作を、IKEMENの中のLuaに頼む。</summary>
internal sealed class IkemenControl(IkemenView view) : MugenControl(0, view)
{
    public override MatchChain Chain() { view.Send("chain"); return new IkemenChain(view); }
    public override bool IsPaused() => !IsPacing && view.Read(Paused, 1) is { } b && b.U8(0) != 0;
    protected override void StepNow() => view.Send("step");
    protected override void Use(Action<uint> action) { if (view.Pointer(GamePointer) is not 0 and var game) action(game); }
    protected override void Write(uint address, byte[] data) => view.Set(address, data.Length == 1 ? data[0] : BitConverter.ToInt32(data));
}

/// <summary>試合が終わったIKEMENに、起動し直さずに次の引数を渡す。</summary>
internal sealed class IkemenChain(IkemenView view) : MatchChain(0, 0)
{
    public override bool IsWaiting => view.IsWaiting;
    public override bool HasRoom => true;
    public override bool Next(MatchSetup setup)
    {
        view.Continue(MugenInstall.Arguments(setup, isIkemen: true));
        return true;
    }
}
