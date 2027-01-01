using System.Diagnostics;
using Workbench.Formats;

/// <summary>実在のキャラで、ファイルの読み書きの部品と見取り図を確かめる。書き込みはしない。</summary>
internal static class FileProbe
{
    public static int Run(string folder, EngineKind engine = EngineKind.WinMugen)
    {
        var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true };
        var paths = new[] { "*.def", "*.cns", "*.cmd", "*.st", "*.air", "*.txt" }.SelectMany(p => Directory.EnumerateFiles(folder, p, options)).Distinct().ToList();
        int broken = 0, exact = 0, utf8 = 0;
        long bytes = 0;
        Parallel.ForEach(paths, new ParallelOptions { MaxDegreeOfParallelism = 4 }, path => Try(path, () =>
        {
            var original = File.ReadAllBytes(path);
            var file = TextFile.Load(path);
            Interlocked.Add(ref bytes, original.Length);
            if ((file.CodePage == TextFile.Utf8Page)) Interlocked.Increment(ref utf8);
            if (file.Encode(file.Text, file.CodePage).AsSpan().SequenceEqual(original)) Interlocked.Increment(ref exact);
            else { Interlocked.Increment(ref broken); Console.WriteLine("CHANGED " + path); }
        }));
        Console.WriteLine($"files {paths.Count} ({bytes / 1e6:0} MB) same {exact} changed {broken} utf8 {utf8}");

        var results = new System.Collections.Concurrent.ConcurrentBag<(string Def, int States, double Ms, List<Finding> Found, int Controllers, int Lines)>();
        Parallel.ForEach(paths.Where(p => p.EndsWith(".def", StringComparison.OrdinalIgnoreCase)), new ParallelOptions { MaxDegreeOfParallelism = 4 }, def => Try(def, () =>
        {
            var files = new CharacterFiles(def, Path.Combine(folder, "none"));
            if (files.Named("cmd") is null) return;
            var clock = Stopwatch.StartNew();
            var map = new CharacterMap(files);
            var ms = clock.Elapsed.TotalMilliseconds;
            var names = files.StateFiles();
            results.Add((def, map.States.Count, ms, CharacterCheck.Run(files, TimeSpan.FromSeconds(6), engine), names.Sum(n => files.Blocks(n).Count(b => !b.IsStatedef)), names.Sum(n => files.Lines(n).Length)));
            Parts(def, map, files);
        }));
        Console.WriteLine($"characters {results.Count} controllers {results.Sum(r => r.Controllers)}");
        foreach (var r in results.OrderByDescending(r => r.Ms).Take(4)) Console.WriteLine($"slow {r.Ms:0}ms states {r.States} lines {r.Lines} {Path.GetFileName(r.Def)}");
        foreach (var g in results.SelectMany(r => r.Found.Select(f => (f, r.Def))).GroupBy(x => x.f.Rule).OrderByDescending(g => g.Count()))
            Console.WriteLine($"{g.Count(),7} {g.Select(x => x.Def).Distinct().Count(),4} chars  {g.Key}");
        foreach (var g in results.SelectMany(r => r.Found.Where(f => f.Rule == "type.unknown").Select(f => (Type: f.Values[0].ToString()!.ToLowerInvariant(), r.Def))).GroupBy(x => x.Type).OrderByDescending(g => g.Count()).Take(40))
            Console.WriteLine($"unknown {g.Key} x{g.Count()} e.g. {Path.GetFileName(g.First().Def)}");
        // 画面で「間違い」と出すもの。普通に動くキャラで出たら、規則の方を疑う。
        foreach (var (def, f) in results.SelectMany(r => r.Found.Where(f => f.Rule is "need" or "def.missing" or "cmd.many" or "state.52" or "state.140" or "redirect" or "elem" or "proj" or "other" or "version" or "zss" or "sff.new" or "other.key" || Environment.GetEnvironmentVariable("ALL") is not null).Select(f => (r.Def, f))).Take(Environment.GetEnvironmentVariable("ALL") is null ? 40 : int.MaxValue))
            Console.WriteLine($"check {f.Rule}{(f.CanCrash ? "!" : "")} {def} {f.File}:{f.Line} {string.Join(", ", f.Values)}");
        return broken + _bad == 0 ? 0 : 1;
    }

    private static int _bad;

    /// <summary>1つのキャラで失敗しても、残りを続ける。</summary>
    private static void Try(string path, Action action)
    {
        try { action(); }
        catch (Exception e) { Interlocked.Increment(ref _bad); Console.WriteLine($"BAD {e.GetType().Name} {path}  {string.Join(" < ", (e.StackTrace ?? "").Split('\n').Take(3).Select(l => l.Trim()))}"); }
    }

    /// <summary>コマンド、音声、演出、一覧の部品。画面を開く時に通るもの。</summary>
    private static void Parts(string def, CharacterMap map, CharacterFiles files)
    {
        Try(def + " (variables)", () => { map.Variables(); map.Sounds(); });
        Try(def + " (cmd)", () =>
        {
            var commands = new CommandFile(files.Lines(files.Named("cmd")!));
            foreach (var part in commands.Commands.SelectMany(c => CommandFile.Split(c.Input)))
                if (CommandPart.Read(part) is { } p && CommandPart.Read(p.ToString()) != p) throw new InvalidDataException("command " + part);
        });
        foreach (var key in new[] { "intro.storyboard", "ending.storyboard" })
            if (files.Named(key) is { } name && files.Find(name) is { } path) Try(path, () => new StoryFile(CharacterFiles.Split(TextFile.Load(path).Text)).Check());
        if (files.Named("sound") is { } sound && files.Find(sound) is { } snd) Try(snd, () =>
        {
            var bytes = File.ReadAllBytes(snd);
            SoundFile file;
            try { file = SoundFile.Read(bytes); }
            catch (InvalidDataException) { Console.WriteLine("snd refused " + snd); return; }
            using var stream = new MemoryStream(bytes.Length);
            file.Write(stream, file.Sounds);
            var again = SoundFile.Read(stream.ToArray()).Sounds;
            if (again.Count != file.Sounds.Count || again.Zip(file.Sounds).Any(x => (x.First.Group, x.First.Number) != (x.Second.Group, x.Second.Number) || !x.First.Data.Span.SequenceEqual(x.Second.Data.Span))) throw new InvalidDataException("snd changed");
        });
    }
}
