using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Workbench.Debug;

// 使い方: Workbench.Probe [--pid <番号>] [--json | --damage]
//   --record <ファイル> [--no-screen]: 全フレームを記録する (標準入力を閉じるかCtrl+Cで終了)。
//   --both を足すと、画面と、描き直すための値の両方を残す。
//   --compare <ファイル> <MUGENのフォルダー> <書き出し先> [探すフォルダー...]: --both の記録で、描き直した画面と本物の画面の違いを調べる。
//   --list <ファイル>: 記録の要点を1件ずつJSONで出力する。MUGENは不要。
//   --seek <ファイル>: でたらめな順に読んでも、先頭から読んだ時と同じかを調べ、速さを出力する。
//   --errors <exe> <秒> [--precise] <キャラ...>: 1つずつ試合を始め、異常が起きた時の診断を1行ずつJSONで出力する。
//   --files <フォルダー>: 中のキャラのファイルを読み、保存しても1バイトも変わらないかと、知らないコントローラーを調べる。書き込まない。
//   --sprites <フォルダー> [秒]: 中のSFFとAIRを読み、書き直しても変わらないか、でたらめな書き換えでほかのコマが変わらないかを調べる。書き込まない。
//   --control: 標準入力の操作 (pause, resume, pace 33, step, fast 1, boxes 1, debug 0, stopat P1 0 life < 800, read) を行う。
//   --damage: ダメージを受けるたびに1行ずつJSONで出力する (標準入力を閉じるかCtrl+Cで終了)。
//   --json: 現在の値を1回だけJSONで出力する。省略時は一覧を更新し続ける (Ctrl+Cで終了)。
//   --names: 監視できる値の名前を1行ずつ出力する。
//   --values <ファイル> <名前;名前...>: 記録の全フレームについて、指定した値を1体1行のJSONで出力する。
Console.OutputEncoding = Encoding.UTF8;
if (args.Contains("--names")) { foreach (var name in EntityValue.Names) Console.WriteLine(name); return 0; }
var valuesAt = Array.IndexOf(args, "--values");
if (valuesAt >= 0)
{
    using var recording = new Recording(args[valuesAt + 1]);
    var names = args[valuesAt + 2].Split(';');
    for (var i = 0; i < recording.Frames.Count; i++)
        if (recording.ReadSnapshot(i) is { } game)
            foreach (var e in game.Entities)
                Console.WriteLine(JsonSerializer.Serialize(new
                {
                    Time = game.GameTime, Id = e.PlayerId, e.Name, Helper = e.IsHelper, Root = e.ParentId, Owner = e.StateOwnerId, e.StateNo, Frozen = e.IsFrozen || e.HitPauseTime > 0, e.Var, e.FVar,
                    Values = names.ToDictionary(n => n, n => EntityValue.Find(n, e, game) is { } v ? v.Text ?? (object)v.Number : null),
                }));
    return 0;
}
var listAt = Array.IndexOf(args, "--list");
if (listAt >= 0 && listAt + 1 < args.Length)
{
    ListRecording(args[listAt + 1]);
    return 0;
}
var seekAt = Array.IndexOf(args, "--seek");
if (seekAt >= 0) return SeekRecording(args[seekAt + 1]);
var compareAt = Array.IndexOf(args, "--compare");
if (compareAt >= 0) return SceneProbe.Run(args[compareAt + 1], args[compareAt + 2], args[compareAt + 3], args[(compareAt + 4)..]);
var errorsAt = Array.IndexOf(args, "--errors");
if (errorsAt >= 0) return ErrorProbe.Run(args[(errorsAt + 1)..]);
var filesAt = Array.IndexOf(args, "--files");
if (filesAt >= 0) return FileProbe.Run(args[filesAt + 1], args.Length > filesAt + 2 ? Enum.Parse<Workbench.Formats.EngineKind>(args[filesAt + 2]) : default);
var ikemenAt = Array.IndexOf(args, "--ikemen");
if (ikemenAt >= 0) return IkemenProbe.Run(args[(ikemenAt + 1)..]);
var scriptAt = Array.IndexOf(args, "--to-zss");
if (scriptAt >= 0) { File.WriteAllText(args[scriptAt + 2], Workbench.Formats.ScriptFile.FromCns(Workbench.Formats.CharacterFiles.Decode(File.ReadAllBytes(args[scriptAt + 1])))); return 0; }
if (args.Contains("--engines")) return EngineProbe.Run();
var spritesAt = Array.IndexOf(args, "--sprites");
if (spritesAt >= 0) return SpriteProbe.Run(args[spritesAt + 1], args.Length > spritesAt + 2 ? int.Parse(args[spritesAt + 2]) : 60);
var dumpAt = Array.IndexOf(args, "--sff-dump");
if (dumpAt >= 0) return SpriteProbe.Dump(args[dumpAt + 1], args[dumpAt + 2], args.Length > dumpAt + 3 ? args[dumpAt + 3] : null);
var json = args.Contains("--json");
var at = Array.IndexOf(args, "--pid");
int pid;
if (at >= 0)
{
    if (at + 1 >= args.Length || !int.TryParse(args[at + 1], out pid))
    {
        Console.Error.WriteLine("--pid には番号を指定してください。");
        return 2;
    }
}
else
{
    var found = Process.GetProcessesByName("Winmugen");
    if (found.Length != 1)
    {
        Console.Error.WriteLine(found.Length == 0
            ? "WinMUGENが起動していません。" : "WinMUGENが複数起動しています。--pid で指定してください。");
        return 1;
    }
    pid = found[0].Id;
}

try
{
    using var session = MugenSession.Attach(pid);
    if (json)
    {
        Console.WriteLine(JsonSerializer.Serialize(session.Read()));
        return 0;
    }
    var recordAt = Array.IndexOf(args, "--record");
    if (recordAt >= 0 && recordAt + 1 < args.Length)
    {
        using var cancel = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) => { e.Cancel = true; cancel.Cancel(); };
        if (Console.IsInputRedirected) _ = Task.Run(() => { while (Console.In.ReadLine() is not null) { } cancel.Cancel(); });
        Console.WriteLine(JsonSerializer.Serialize(session.Record(args[recordAt + 1], !args.Contains("--no-screen"), cancel.Token, args.Contains("--both"), args.Contains("--whole"))));
        return 0;
    }
    var controlAt = Array.IndexOf(args, "--control");
    if (controlAt >= 0) // 標準入力の1行ごとに操作し、結果を返す
    {
        EngineWatcher? conditions = null;
        var quiet = new WatchEvents { Stopped = (c, t) => Console.WriteLine($"stopped {t} {c}"), Failed = _ => { }, Warned = (_, _) => { } };
        using var hits = session.WatchDamage(d => Console.WriteLine("damage " + JsonSerializer.Serialize(d)));
        while (Console.In.ReadLine()?.Split(' ', 2) is { } line)
        {
            switch (line[0])
            {
                case "pause": session.Control.Pause(); break;
                case "resume": session.Control.Run(0); break;
                case "pace": session.Control.Run(int.Parse(line[1])); break;
                case "step": session.Control.Step(); break;
                case "fast": session.Control.SetFast(line[1] == "1"); break;
                case "boxes": session.Control.SetBoxes(line[1] == "1"); break;
                case "debug": session.Control.SetDebugText(line[1] != "-1", int.Parse(line[1])); break;
                case "stopat":
                    conditions?.Dispose();
                    var p = (line[1] == "frames" ? "P1 0 life = 0" : line[1]).Split(' ');
                    conditions = line[1] == "none" ? null : session.WatchEngine(hits, false, quiet);
                    if (line[1] != "frames") conditions?.SetConditions([new StopCondition(true, Enum.Parse<ConditionTarget>(p[0]), int.Parse(p[1]), p[2], p[3], p[4])]);
                    break;
                case "read": Console.WriteLine(JsonSerializer.Serialize(new { Control = session.ReadControl(), Game = session.Read() })); break;
            }
        }
        conditions?.Dispose();
        return 0;
    }
    if (args.Contains("--damage"))
    {
        using var stop = new ManualResetEventSlim();
        Console.CancelKeyPress += (_, e) => { e.Cancel = true; stop.Set(); };
        if (Console.IsInputRedirected) _ = Task.Run(() => { while (Console.In.ReadLine() is not null) { } stop.Set(); });
        var damageWatch = session.WatchDamage(d => Console.WriteLine(JsonSerializer.Serialize(d)));
        while (session.IsAlive && !stop.Wait(100)) { }
        damageWatch.Dispose();
        Console.Error.WriteLine($"確認できなかったフレーム: {damageWatch.MissedFrames}");
        return 0;
    }
    var recent = new System.Collections.Concurrent.ConcurrentQueue<DamageEvent>();
    using var watch = session.WatchDamage(d => { recent.Enqueue(d); while (recent.Count > 5) recent.TryDequeue(out _); });
    while (session.IsAlive)
    {
        var text = new StringBuilder($"{session.EngineName}  pid={pid}  Ctrl+Cで終了\n");
        if (session.Read() is { } g) Describe(text, g);
        else text.Append("\n試合の開始を待っています。\n");
        text.Append("最近のダメージ\n");
        foreach (var d in recent) text.Append($"    {d.GameTime}F  [{d.AttackerId}]→[{d.VictimId}]  {d.Damage}  (life {d.LifeBefore}→{d.LifeBefore - d.Damage})\n");
        if (!Console.IsOutputRedirected) Console.Clear();
        Console.Write(text);
        Thread.Sleep(100);
    }
    return 0;
}
catch (Exception e) when (e is UnsupportedEngineException or ArgumentException or IOException or System.ComponentModel.Win32Exception)
{
    Console.Error.WriteLine(e.Message);
    return 1;
}

static void Describe(StringBuilder text, GameSnapshot g)
{
    text.Append($"round {g.RoundNo}  roundstate={g.RoundState}  残り={g.RoundTimeLeft}F  pause={g.PauseTime}/{g.SuperPauseTime}  {string.Join(' ', g.AssertFlags)}\n\n");
    foreach (var e in g.Entities)
    {
        text.Append($"[{e.PlayerId}] {e.Name}  P{e.Side}側")
            .Append(e.IsHelper ? $"  helper({e.HelperId}) 親={e.ParentId}" : "").Append(e.IsFrozen ? "  停止中" : "").Append('\n')
            .Append($"    life={e.Life} power={e.Power} state={e.StateNo}(前{e.PrevStateNo}){(e.StateOwnerId is { } o ? $" ({o}'s state)" : "")} ")
            .Append($"{e.StateType}/{e.MoveType}/{e.Physics} ctrl={(e.Ctrl ? 1 : 0)} anim={e.AnimNo}\n")
            .Append($"    pos={e.PosX:0.0},{e.PosY:0.0} vel={e.VelX:0.00},{e.VelY:0.00} 接触={e.Contact} target={string.Join(',', e.TargetIds)} {string.Join(' ', e.AssertFlags)}\n");
        for (var i = 0; i < 20; i += 10)
            text.Append($"    var({i,2}-{i + 9,2}) ").AppendJoin(" ", e.Var[i..(i + 10)]).Append('\n');
    }
    text.Append($"\nexplod {g.Explods.Count}件\n");
    foreach (var x in g.Explods.Take(8)) text.Append($"    id={x.Id} anim={x.AnimNo} 所有者={x.OwnerId} ({x.ScreenX:0},{x.ScreenY:0})\n");
    text.Append($"projectile {g.Projectiles.Count}件\n");
    foreach (var x in g.Projectiles.Take(8)) text.Append($"    id={x.ProjId} anim={x.AnimNo} 本体={x.RootId} ({x.ScreenX:0},{x.Y:0})\n");
}

static void ListRecording(string path)
{
    using var recording = new Recording(path);
    void Print(string kind, int time, GameSnapshot? game, int? pixel, RecordedEvent? ev) => Console.WriteLine(JsonSerializer.Serialize(new
    {
        Kind = kind, GameTime = time, Text = ev is null ? null : JsonSerializer.Serialize(ev), Pixel = pixel, game?.RoundState,
        Entities = game?.Entities.Select(e => new[] { e.PlayerId, e.HelperId ?? 0, e.StateNo, e.Var[1], e.Var[2] }),
        Explods = game?.Explods.Count, Projectiles = game?.Projectiles.Count,
    }));
    var shown = -1;
    for (var i = 0; i < recording.Frames.Count; i++)
    {
        var frame = recording.Frames[i];
        Print(frame.IsProblem ? "Fault" : "Frame", frame.Time, recording.ReadSnapshot(i), null, null);
        // 写せなかったフレームは前の画面を指すので、新しい時だけ出す。
        if (frame.Screen > shown && recording.ReadScreen(i) is { } s)
        {
            shown = frame.Screen;
            // 画面の下寄り中央の1点。色で時刻を表す検証用キャラとの照合に使う。
            Print("Screen", frame.Time, null, BitConverter.ToUInt16(s.Pixels, (s.Height * 7 / 10 * ((s.Width * 2 + 3) / 4 * 4)) + s.Width / 2 * 2), null);
        }
        foreach (var e in recording.Events.Where(e => e.Frame == i)) Print("Event", frame.Time, null, null, e.Event);
    }
}

static int SeekRecording(string path)
{
    var clock = Stopwatch.StartNew();
    using var a = new Recording(path);
    using var b = new Recording(path);
    Console.WriteLine($"{a.Frames.Count} frames, opened twice in {clock.ElapsedMilliseconds} ms");
    string Of(Recording r, int i) => JsonSerializer.Serialize(r.ReadSnapshot(i)) + (r.ReadScreen(i) is { } s ? Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(s.Pixels)) : "");
    clock.Restart();
    var all = Enumerable.Range(0, a.Frames.Count).Select(i => Of(a, i)).ToArray();
    Console.WriteLine($"in order: {clock.Elapsed.TotalMilliseconds / all.Length:0.0} ms per frame");
    var random = new Random(1);
    int bad = 0, worst = 0;
    var total = 0.0;
    for (var n = 0; n < 200; n++)
    {
        var i = random.Next(all.Length);
        clock.Restart();
        b.ReadSnapshot(i);
        b.ReadScreen(i);
        total += clock.Elapsed.TotalMilliseconds;
        worst = Math.Max(worst, (int)clock.ElapsedMilliseconds);
        if (Of(b, i) != all[i]) bad++;
    }
    var visited = new int[all.Length];
    clock.Restart();
    b.VisitAll((i, game) => { if (all[i].StartsWith(JsonSerializer.Serialize(game))) Interlocked.Increment(ref visited[i]); }, default);
    Console.WriteLine($"random: {bad} wrong of 200, average {total / 200:0.0} ms, worst {worst} ms");
    Console.WriteLine($"parallel: {visited.Count(v => v == 1)} of {all.Length} correct in {clock.ElapsedMilliseconds} ms (with comparison)");
    return bad == 0 && visited.All(v => v == 1) ? 0 : 1;
}
