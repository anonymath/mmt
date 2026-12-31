using System.Diagnostics;
using System.Runtime.InteropServices;
using Workbench.Debug;

/// <summary>描き直した画面と、同じ時に写した本物の画面を比べる。</summary>
internal static class SceneProbe
{
    public static int Run(string path, string folder, string output, string[] folders)
    {
        using var recording = new Recording(path);
        var files = new SceneFiles(folder, folders);
        var rows = new List<(int Frame, int Bad)>();
        var clock = new Stopwatch();
        for (var i = 0; i < recording.Frames.Count; i++)
        {
            if (recording.ReadScreen(i) is not { } real) continue;
            recording.ReadSnapshot(i);
            clock.Start();
            var drawn = recording.ReadScene(i, files);
            clock.Stop();
            if (drawn is null || drawn.Pixels.Length != real.Pixels.Length) { rows.Add((i, int.MaxValue)); continue; }
            var a = MemoryMarshal.Cast<byte, ushort>(real.Pixels);
            var b = MemoryMarshal.Cast<byte, ushort>(drawn.Pixels);
            var bad = 0;
            for (var p = 0; p < a.Length; p++) if (a[p] != b[p]) bad++;
            rows.Add((i, bad));
        }
        Console.WriteLine($"{rows.Count} frames, same {rows.Count(r => r.Bad == 0)}, under 1% {rows.Count(r => r.Bad < 3072)}, median {rows.Select(r => r.Bad).Order().ElementAt(rows.Count / 2)}, draw {clock.Elapsed.TotalMilliseconds / rows.Count:0.0} ms");
        Console.WriteLine("missing: " + string.Join(", ", files.Missing));
        var parts = Math.Max(1, rows.Count / 24);
        Console.WriteLine("different: " + string.Join(" ", rows.Where(r => r.Bad > 0).Take(60).Select(r => $"{r.Frame}:{r.Bad}")));
        Directory.CreateDirectory(output);
        foreach (var part in rows.Chunk(parts))
        {
            var (frame, _) = part.MaxBy(r => r.Bad);
            var real = recording.ReadScreen(frame)!;
            File.WriteAllBytes(Path.Combine(output, $"{frame:00000}.real"), real.Pixels);
            if (recording.ReadScene(frame, files) is { } drawn) File.WriteAllBytes(Path.Combine(output, $"{frame:00000}.drawn"), drawn.Pixels);
        }
        return 0;
    }
}
