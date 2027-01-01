using System.Diagnostics;
using Workbench.Debug;

/// <summary>写しのIKEMENで、値の受け取り、操作、条件停止、録画を確かめる。使い方: --ikemen exe 秒 p1 p2 [記録先]</summary>
internal static class IkemenProbe
{
    public static int Run(string[] args)
    {
        EngineProcess.UseEnginePixels();
        var install = new MugenInstall(args[0]);
        var setup = new MatchSetup(new(args[2], IsAi: true), new(args[3], 2, IsAi: true), "stages/stage0.def", 2);
        var seconds = double.Parse(args[1]);
        var bad = 0;
        void Check(string name, bool ok, object? got = null) { if (!ok) bad++; Console.WriteLine($"{(ok ? "OK " : "BAD")} {name} {got}"); }
        using var engine = EngineProcess.Start(install, MugenInstall.Arguments(setup, null, true));
        using var session = MugenSession.Attach(engine);
        List<DamageEvent> damages = [];
        List<string> failures = [];
        List<ErrorCapture> warnings = [];
        var hits = new System.Collections.Concurrent.ConcurrentQueue<(string, int)>();
        using var damage = session.WatchDamage(d => { lock (damages) damages.Add(d); });
        var path = args.Length > 4 ? args[4] : null;
        var n = 0;
        using var watcher = session.WatchEngine(damage, false, new WatchEvents { Stopped = (c, t) => hits.Enqueue((c.ToString()!, t)), Failed = f => failures.Add($"{f.Kind} {f.Text} | {f.Def} | {f.Site}"), Warned = (c, _) => { lock (warnings) warnings.Add(c); } },
            path is null ? null : new RecordingOptions(() => n++ == 0 ? path : $"{path}-{n}", true));
        GameSnapshot? Now() { engine.Update(); return session.Read(); }
        bool Wait(Func<GameSnapshot?, bool> until, double s) { var t = Stopwatch.StartNew(); while (t.Elapsed.TotalSeconds < s && !engine.HasExited) { if (until(Now())) return true; Thread.Sleep(5); } return false; }
        try
        {
            Check("match starts", Wait(g => failures.Count > 0 || g is { RoundState: 2 }, 30) && failures.Count == 0, Now()?.GameTime);
            if (Now() is not { } first) { Console.WriteLine(string.Join("\n", failures)); return 1; }
            foreach (var e in first.Entities.Take(1)) foreach (var v in EntityValue.Of(e, first).Where(v => v.Group != ValueGroup.Var && v.Group != ValueGroup.FVar)) Console.Write($"{v.Name}={v} | ");
            Console.WriteLine();
            session.Control.Pause();
            Thread.Sleep(200);
            var t0 = Now()!.GameTime;
            Thread.Sleep(300);
            Check("pause", Now()!.GameTime == t0 && session.Control.IsPaused(), t0);
            for (var i = 1; i <= 5; i++) { session.Control.Step(); Thread.Sleep(120); Check("step", Now()!.GameTime == t0 + i, Now()!.GameTime - t0); }
            session.Control.SetBoxes(true); session.Control.SetDebugText(true, 0); Thread.Sleep(150);
            Check("control", session.ReadControl() is { Paused: true, Boxes: true, DebugText: true, Fast: false }, session.ReadControl());
            session.Control.SetBoxes(false); session.Control.SetDebugText(false, 0);
            watcher.SetConditions([new StopCondition(true, ConditionTarget.P1, 0, "life", "<", "1000"), new StopCondition(true, ConditionTarget.P2, 0, "life", "<", "1000")]);
            session.Control.Run(0);
            Check("condition", Wait(_ => !hits.IsEmpty, seconds), hits.TryPeek(out var h) ? h : null);
            Thread.Sleep(200);
            Check("stopped at", Now() is { } g && g.Entities.Any(e => e.Life < 1000) && session.Control.IsPaused() && g.GameTime == h.Item2 - 1, $"{Now()?.GameTime} {h.Item2} {string.Join(',', Now()!.Entities.Select(e => e.Life))}");
            watcher.SetConditions([]);
            session.Control.SetFast(true); session.Control.Run(0);
            var (from, clock) = (Now()!.GameTime, Stopwatch.StartNew());
            Thread.Sleep(2000);
            Console.WriteLine($"fast {(Now()!.GameTime - from) / clock.Elapsed.TotalSeconds:0} /s");
            session.Control.SetFast(false);
            (from, clock) = (Now()!.GameTime, Stopwatch.StartNew());
            Thread.Sleep((int)(seconds * 1000));
            Console.WriteLine($"normal {((Now()?.GameTime ?? 0) - from) / clock.Elapsed.TotalSeconds:0.0} /s missed {damage.MissedFrames}");
            if (args.Contains("end"))
            {
                // 試合を最後まで進め、終わった後に記録が閉じるかを見る。
                session.Control.SetFast(true);
                Check("match ends", Wait(g => g is null, 45) || engine.HasExited, $"exited {engine.HasExited}");
                SpinWait.SpinUntil(() => watcher.CurrentRecording is null, 5000);
                Check("recording closed", watcher.CurrentRecording is null);
                Console.WriteLine($"exited {engine.HasExited}");
            }
            lock (damages) Console.WriteLine("damage " + string.Join(" | ", damages.Take(6)));
            Check("characters", session.Characters().Select(c => c.Def).Order().SequenceEqual(new[] { args[2], args[3] }.Select(c => $"chars/{c}/{c}.def").Distinct().Order()), string.Join(" | ", session.Characters().Select(c => $"{c.Name} {c.Def}")));
        }
        finally { watcher.ExitExpected = true; engine.Kill(); watcher.WaitForEnd(default); }
        var diagnoser = new Diagnoser(install.Folder);
        lock (warnings) foreach (var d in warnings.Select(diagnoser.Diagnose)) Console.WriteLine($"warned {d.Capture.GameTime} {d.Capture.Text} | {d.Capture.Def} | {d.Capture.Actor?.Name} | {d.Site?.File}:{d.Site?.Line} {d.Reason.Rule} {string.Join(",", d.Reason.Values)} {string.Join(" ", d.Others.Select(o => $"{o.Site.File}:{o.Site.Line}"))}");
        Check("no failure", failures.Count == 0, string.Join(" ; ", failures));
        Check("watch error", watcher.Error is null && watcher.RecordingError is null, watcher.Error ?? watcher.RecordingError);
        if (path is not null)
        {
            using var r = new Recording(path);
            var times = r.Frames.Select(f => f.Time).ToList();
            Check("no gaps", times.Zip(times.Skip(1)).All(p => p.Second == p.First + 1), $"{times.Count} frames {times.FirstOrDefault()}..{times.LastOrDefault()}");
            Check("screens", r.Frames.All(f => f.Screen >= 0), r.Frames.Count(f => f.Screen < 0));
            Console.WriteLine($"first fighttime {EntityValue.Find("fighttime", r.ReadSnapshot(0)!.Entities[0], r.ReadSnapshot(0)!)} entities {r.ReadSnapshot(times.Count / 2)!.Entities.Count} helpers {string.Join(",", r.ReadSnapshot(times.Count / 2)!.Entities.Where(e => e.IsHelper).Take(3).Select(e => $"{e.HelperId}/{e.ParentId}"))} projectiles {Enumerable.Range(0, times.Count).Max(i => i % 20 == 0 ? r.ReadSnapshot(i)!.Projectiles.Count : 0)} explods {Enumerable.Range(0, times.Count).Max(i => i % 20 == 0 ? r.ReadSnapshot(i)!.Explods.Count : 0)} sounds {r.ReadSounds(5, new SceneFiles(install.Folder, [])).Count}");
            var last = r.ReadSnapshot(times.Count - 1)!;
            foreach (var i in (int[])[times.Count / 2, times.Count - 1]) foreach (var e in r.ReadSnapshot(i)!.Entities) Console.WriteLine($"maps {times[i]} {e.Name} {e.HelperId}: {string.Join(" ", EntityValue.Of(e, last, ValueGroup.Map))}");
            Console.WriteLine($"replay {last.GameTime} {string.Join(" / ", last.Entities.Select(e => $"{e.Name} life {e.Life} state {e.StateNo} redlife {EntityValue.Find("redlife", e, last)}"))} {RecordingInfo.Load(path)}");
        }
        session.Dispose();
        engine.Dispose();
        Check("module removed", !File.Exists(Path.Combine(install.Folder, "external", "mods", "mmt_link.lua")));
        Console.WriteLine($"bad {bad}");
        return bad;
    }
}
