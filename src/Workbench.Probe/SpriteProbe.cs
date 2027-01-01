using System.Collections.Concurrent;
using System.Diagnostics;
using Workbench.Formats;

/// <summary>実在のキャラで、SFFとAIRの部品を確かめる。書き込みはしない。</summary>
internal static class SpriteProbe
{
    public static int Run(string folder, int seconds)
    {
        var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true };
        var random = new Random(3);
        var paths = Directory.EnumerateFiles(folder, "*.sff", options).Concat(Directory.EnumerateFiles(folder, "*.air", options)).OrderBy(_ => random.Next()).ToList();
        var count = new ConcurrentDictionary<string, int>();
        var clock = Stopwatch.StartNew();
        void Note(string what, string path, int n = 1)
        {
            if (count.AddOrUpdate(what, n, (_, v) => v + n) <= n * 3 && what.StartsWith("BAD")) Console.WriteLine($"{what}  {path}");
        }
        Parallel.ForEach(paths, new ParallelOptions { MaxDegreeOfParallelism = 3 }, path =>
        {
            if (clock.Elapsed.TotalSeconds > seconds) { Note("not reached", path); return; }
            try
            {
                if (path.EndsWith(".air", StringComparison.OrdinalIgnoreCase)) Air(path, Note);
                else if (new FileInfo(path).Length > 300_000_000) Note("skipped >300MB", path);
                else Sff(path, Note);
            }
            catch (SpriteFileException e) { Note("refused " + e.Problem, path); }
            catch (Exception e) { Note("BAD " + e.GetType().Name + " " + e.StackTrace?.Split('\n').FirstOrDefault()?.Trim(), path); }
        });
        foreach (var (what, n) in count.OrderBy(c => c.Key)) Console.WriteLine($"{n,9} {what}");
        Console.WriteLine($"{clock.Elapsed.TotalSeconds:0}s");
        return count.Keys.Any(k => k.StartsWith("BAD")) ? 1 : 0;
    }

    /// <summary>点と色を、ほかの道具の結果と比べられる形で書き出す (m0/tools/verify_sff2.py)。</summary>
    /// <param name="changed">一部を消して、1枚おきに詰め直したSFFを書く場所。</param>
    public static int Dump(string path, string to, string? changed)
    {
        var file = SpriteFile.Read(File.ReadAllBytes(path));
        using var all = new BinaryWriter(File.Create(to));
        foreach (var s in file.Sprites)
        {
            foreach (var value in new[] { s.Group, s.Number, s.AxisX, s.AxisY, s.Image.Width, s.Image.Height, s.Image.IsTrueColor ? 1 : 0, s.IsCopy ? 1 : 0 }) all.Write(value);
            all.Write(s.Palette.Rgb);
            all.Write(s.Image.Pixels());
        }
        if (changed is null) return 0;
        var made = new Dictionary<SpriteImage, SpriteImage>();
        var next = file.Sprites.Where((_, i) => i % 7 != 3).Select((s, i) => s.Image.IsBroken ? s : made.TryGetValue(s.Image, out var known) ? s with { Image = known }
            : s with { Image = made[s.Image] = i % 2 == 0 ? s.Image : SpriteImage.Create(s.Image.Pixels(), s.Image.Width, s.Image.Height) });
        using var written = File.Create(changed);
        file.Write(written, file.Arrange(next, (file.Sprites as SpriteList)?.Palettes));
        return 0;
    }

    private static void Sff(string path, Action<string, string, int> note)
    {
        var bytes = File.ReadAllBytes(path);
        var file = SpriteFile.Read(bytes);
        note("sff", path, 1);
        note("sprites", path, file.Sprites.Count);
        for (var i = 0; i < file.Sprites.Count; i += Math.Max(1, file.Sprites.Count / 25))
        {
            var s = file.Sprites.First(x => (x.Group, x.Number) == (file.Sprites[i].Group, file.Sprites[i].Number));
            var one = SpriteFile.ReadOne(path, 1, (-9, -9), (s.Group, s.Number));
            note(one is not null && one.Palette.IsSame(s.Palette) && one.Image.Pixels().AsSpan().SequenceEqual(s.Image.Pixels()) ? "read one" : "BAD read one", path, 1);
        }
        using var same = new MemoryStream(bytes.Length);
        file.Write(same, file.Sprites);
        var written = same.GetBuffer().AsSpan(0, (int)same.Length);
        note(written.SequenceEqual(bytes) ? "sff same bytes" : "sff other bytes", path, 1);
        Compare(file.Sprites, SpriteFile.Read(written.ToArray()).Sprites, path, note);
        IReadOnlyList<Sprite> Arrange(IEnumerable<Sprite> sprites) => file.Arrange(sprites, (file.Sprites as SpriteList)?.Palettes);
        var arranged = Arrange(file.Sprites);
        if (!arranged.SequenceEqual(file.Sprites)) note("BAD arrange changed", path, 1);
        if (file.Sprites.Count is > 3 and < 20000)
        {
            // 並べ替えと削除をして書き、読み直した時に色と点が変わらないか。
            var random = new Random(file.Sprites.Count);
            var mixed = Arrange(file.Sprites.Where(_ => random.Next(8) > 0).OrderBy(s => s.Group).ThenBy(s => s.Number));
            using var stream = new MemoryStream(bytes.Length);
            file.Write(stream, mixed);
            Compare(mixed, SpriteFile.Read(stream.ToArray()).Sprites, path, note);
        }
        foreach (var s in file.Sprites.Where(s => !s.IsCopy).Take(40))
        {
            if (s.Image.IsBroken) { note("broken picture", path, 1); continue; }
            var pixels = s.Image.Pixels();
            if (!SpriteImage.Create(pixels, s.Image.Width, s.Image.Height).Pixels().AsSpan().SequenceEqual(pixels)) note("BAD encode", path, 1);
        }
    }

    private static void Compare(IReadOnlyList<Sprite> a, IReadOnlyList<Sprite> b, string path, Action<string, string, int> note)
    {
        if (a.Count != b.Count) { note("BAD count", path, 1); return; }
        for (var i = 0; i < a.Count; i++)
        {
            var (x, y) = (a[i], b[i]);
            if ((x.Group, x.Number, x.AxisX, x.AxisY, x.IsShared, x.IsCopy) != (y.Group, y.Number, y.AxisX, y.AxisY, y.IsShared, y.IsCopy)) { note("BAD values", path, 1); return; }
            if (!x.Palette.IsSame(y.Palette)) { note("BAD palette", path, 1); return; }
            if (x.Image.Width != y.Image.Width || (i % 16 == 0 && !x.Image.Pixels().AsSpan().SequenceEqual(y.Image.Pixels()))) { note("BAD pixels", path, 1); return; }
        }
    }

    private static void Air(string path, Action<string, string, int> note)
    {
        var lines = CharacterFiles.Split(TextFile.Load(path).Text);
        var clock = Stopwatch.StartNew();
        var actions = AirFile.Read(lines);
        if (clock.ElapsedMilliseconds > 400) note($"air slow {clock.ElapsedMilliseconds / 500 * 500}ms", path, 1);
        note("air", path, 1);
        note("actions", path, actions.Count);
        note("frames", path, actions.Sum(a => a.Frames.Count));
        var random = new Random(lines.Length);
        foreach (var action in actions)
        {
            var own = lines[(action.Line - 1)..action.LastLine];
            if (!new AirBlock(own).Lines().SequenceEqual(own)) { note("BAD air lines", path, 1); return; }
            if (action.Frames.Count is 0 or > 200 || random.Next(4) > 0) continue;
            var before = action.Frames.ToList();
            var expected = before.ConvertAll(f => (f.Element, Attack: f.Attack.ToList(), Hurt: f.Hurt.ToList()));
            var block = new AirBlock(own);
            for (var step = 0; step < 6 && expected.Count > 0; step++)
            {
                var i = random.Next(expected.Count);
                switch (random.Next(7))
                {
                    case 0:
                        List<AirBox> boxes = [.. Enumerable.Range(0, random.Next(3)).Select(n => new AirBox(n, -5, 9, step))];
                        block.SetBoxes(i, BoxKind.Hurt, boxes);
                        expected[i] = expected[i] with { Hurt = boxes };
                        break;
                    case 1: block.Remove(i); expected.RemoveAt(i); break;
                    case 2 when i + 1 < expected.Count: block.SwapWithNext(i); (expected[i], expected[i + 1]) = (expected[i + 1], expected[i]); break;
                    case 3:
                        block.Insert(i + 1, expected[i].Element, i);
                        expected.Insert(i + 1, expected[i]);
                        break;
                    case 4:
                        var changed = expected[i].Element with { X = step, Time = 7, Flip = step % 2 == 0 ? "H" : "", Blend = step % 3 == 0 ? "A1" : "" };
                        block.Set(i, changed);
                        expected[i] = expected[i] with { Element = changed };
                        break;
                    case 5: block.ToggleLoopStart(i); break;
                    case 6:
                        block.SetBoxes(i, BoxKind.Attack, []);
                        expected[i] = expected[i] with { Attack = [] };
                        break;
                }
            }
            var text = block.Lines();
            if (text.Any(l => AirFileZero(l)) && !own.Any(AirFileZero)) { note("BAD zero boxes", path, 1); return; }
            var after = AirFile.Read(text);
            if (after.Count != 1 || after[0].Frames.Count != expected.Count) { note("BAD frame count", $"{path} {action.Number}", 1); return; }
            for (var i = 0; i < expected.Count; i++)
            {
                var (e, f) = (expected[i], after[0].Frames[i]);
                if (e.Element != f.Element) { note("BAD element", $"{path} {action.Number} {e.Element} -> {f.Element}", 1); return; }
                if (!e.Attack.SequenceEqual(f.Attack) || !e.Hurt.SequenceEqual(f.Hurt)) { note("BAD boxes", $"{path} {action.Number} #{i}", 1); return; }
            }
            note("edited actions", path, 1);
        }
    }

    private static bool AirFileZero(string line) => line.TrimStart().StartsWith("clsn", StringComparison.OrdinalIgnoreCase) && CharacterFiles.Code(line).Replace(" ", "").EndsWith(":0");
}
