using System.Diagnostics;
using System.Text.Encodings.Web;
using System.Text.Json;
using Workbench.Debug;

/// <summary>試験キャラを順に戦わせ、診断の結果を出力する。</summary>
internal static class ErrorProbe
{
    private static readonly JsonSerializerOptions Format = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public static int Run(string[] args)
    {
        var install = new MugenInstall(args[0]);
        var limit = double.Parse(args[1]);
        var precise = args[2] == "--precise";
        // 同時に読み込ませると互いに止まり合うため、起動は1つずつ。試合に入ってからは重ねる。
        using var loading = new SemaphoreSlim(1);
        Parallel.ForEach(args.Skip(precise ? 3 : 2), new ParallelOptions { MaxDegreeOfParallelism = Directory.Exists(Path.Combine(install.Folder, "Elecbyte.MUGEN.libs")) ? 1 : 4 }, name =>
        {
            var result = One(install, name, limit, precise, loading);
            lock (Format) Console.WriteLine(result);
        });
        return 0;
    }

    private static string One(MugenInstall install, string name, double limit, bool precise, SemaphoreSlim loading)
    {
        loading.Wait();
        var isLoading = true;
        void Loaded() { if (isLoading) loading.Release(); isLoading = false; }
        var clock = Stopwatch.StartNew();
        ErrorCapture? failed = null;
        var warnings = new List<(ErrorCapture Capture, WarningCount Count)>();
        var setup = new MatchSetup(new PlayerSetup($"{name}/{name}.def"), new PlayerSetup($"{name}/{name}.def"), Directory.Exists(Path.Combine(install.Folder, "Elecbyte.MUGEN.libs")) ? "kfm" : "GG-Justice-Gray");
        using var engine = EngineProcess.Start(install, [.. MugenInstall.Arguments(setup, null, install.IsIkemen), "-nosound"]);
        try
        {
            using var session = MugenSession.Attach(engine);
            using var watcher = session.WatchEngine(null, precise, new WatchEvents
            {
                Stopped = (_, _) => { },
                Failed = c => Interlocked.CompareExchange(ref failed, c, null),
                Warned = (c, n) => { lock (warnings) warnings.Add((c, n)); },
            });
            int? fight = null;
            var time = 0;
            while (Volatile.Read(ref failed) is null && !engine.HasExited && clock.Elapsed.TotalSeconds < limit)
            {
                if (session.Read() is { GameTime: > 0 } g)
                {
                    Loaded();
                    time = g.GameTime;
                    if (g.RoundState == 2) fight ??= time;
                    if (fight is { } f && time - f > (name == "w_all" ? 420 : 250)) break;
                }
                Thread.Sleep(20);
            }
            if (engine.HasExited) Thread.Sleep(500);
            uint? exit = engine.HasExited ? engine.ExitCode : null;
            engine.Kill();
            var diagnoser = new Diagnoser(install.Folder, [$"chars/{name}/{name}.def"]);
            var after = Stopwatch.StartNew();
            var d = failed is null ? null : diagnoser.Diagnose(failed);
            return JsonSerializer.Serialize(new
            {
                Name = name, Kind = failed?.Kind.ToString(), Text = failed?.Text, d?.IsCertain, d?.Site, d?.Reason, Others = d?.Others, failed?.Site?.State, failed?.Site?.Index,
                Actor = failed?.Actor?.Name, failed?.Def, History = failed?.History.Count, DiagnoseMs = after.ElapsedMilliseconds, Exit = exit, Seconds = Math.Round(clock.Elapsed.TotalSeconds, 1), Error = watcher.Error?.Message, Time = time,
                Warnings = warnings.Select(w => new { w.Capture.Text, w.Count.Count, Diagnosis = diagnoser.Diagnose(w.Capture) }).Select(w => new { w.Text, w.Count, w.Diagnosis.Site?.Line, w.Diagnosis.Site?.Header, w.Diagnosis.Reason.Rule }),
            }, Format);
        }
        finally
        {
            Loaded();
            engine.Kill();
        }
    }
}
