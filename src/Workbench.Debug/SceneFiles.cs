using System.Collections.Concurrent;
using System.Text.RegularExpressions;
using Workbench.Formats;

namespace Workbench.Debug;

internal enum SceneKind { Unknown, Character, Named, Stage, Fight, Effects, Font }

/// <param name="Def">MUGENのフォルダーから見た場所。Named ではキャラの名前 (Number は絵の数)、Fight から後は system.def。</param>
internal readonly record struct SceneSource(SceneKind Kind, string Def, int Number = 0);

/// <summary>再現に使う絵のファイル。MUGENのフォルダーになければ、設定で決めたフォルダーを探す。</summary>
/// <param name="folders">キャラとステージを探すほかのフォルダー。</param>
public sealed class SceneFiles(string engineFolder, IReadOnlyList<string> folders)
{
    private const long MaxPixels = 200_000_000;

    /// <summary>開けなかったファイルは null。</summary>
    private readonly Dictionary<SceneSource, IReadOnlyList<SpriteImage>?> _files = [];
    private readonly Dictionary<(SceneSource, int), ScenePixels?> _pixels = [];
    private readonly Dictionary<SceneSource, SoundFile?> _soundFiles = [];
    private readonly Dictionary<(SceneSource, int, int), (short[], int)?> _sounds = [];
    private readonly ConcurrentDictionary<string, bool> _missing = [];
    private long _held;

    /// <summary>見つからない、または記録した時と中身が違うもの。</summary>
    public IReadOnlyCollection<string> Missing => [.. _missing.Keys.Order()];

    internal ScenePixels? Pixels(SceneSource source, int index, int width, int height, int count)
    {
        if (source.Kind == SceneKind.Unknown) return null;
        if (_pixels.TryGetValue((source, index), out var known)) return known;
        if (!_files.TryGetValue(source, out var file))
        {
            file = _files[source] = Open(source);
            if (file is null || file.Count != count) _missing[NameOf(source)] = true;
        }
        ScenePixels? pixels = null;
        if (file is not null && index < file.Count)
        {
            var image = file[index];
            if (image.Width == width && image.Height == height) pixels = new(width, height, image.Pixels());
            else _missing[NameOf(source)] = true;
        }
        if ((_held += pixels?.Data.Length ?? 0) > MaxPixels) { _pixels.Clear(); _held = 0; }
        return _pixels[(source, index)] = pixels;
    }

    /// <summary>音1つ。ファイルか番号がなければ null。</summary>
    internal (short[] Samples, int Channels)? Sound(SceneSource source, int group, int number)
    {
        if (_sounds.TryGetValue((source, group, number), out var known)) return known;
        if (!_soundFiles.TryGetValue(source, out var file)) file = _soundFiles[source] = Try(() => PathOf(source, isSound: true) is { } path ? SoundFile.Read(File.ReadAllBytes(path)) : null);
        // 番号が重なる時は、前のものだけが鳴る。
        var wave = file?.Sounds.FirstOrDefault(s => s.Group == group && s.Number == number)?.Wave?.To16();
        if (wave is null) _missing[$"{source.Def} ({group}, {number})"] = true;
        return _sounds[(source, group, number)] = wave is null ? null : (System.Runtime.InteropServices.MemoryMarshal.Cast<byte, short>(wave.Samples.Span).ToArray(), wave.Channels);
    }

    private static T? Try<T>(Func<T?> open) where T : class
    {
        try { return open(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or SpriteFileException or InvalidDataException) { return null; }
    }

    private static string NameOf(SceneSource source) => source.Kind == SceneKind.Font ? $"{source.Def} (font{source.Number})" : source.Def;

    private IReadOnlyList<SpriteImage>? Open(SceneSource source) => Try<IReadOnlyList<SpriteImage>>(() =>
    {
        if (source.Kind == SceneKind.Named)
        {
            var data = Path.Combine(engineFolder, "data");
            return Registered().Where(def => Value(def, "info", "name")?.Trim('"') == source.Def)
                    .Select(def => new CharacterFiles(def, data).Named("sprite") is { } name && Beside(def, name, engineFolder) is { } path ? Sprites(path) : null).FirstOrDefault(s => s?.Count == source.Number);
        }
        return PathOf(source) is not { } found ? null : source.Kind == SceneKind.Font ? [Font(File.ReadAllBytes(found))] : Sprites(found);
    });

    /// <summary>絵か音のファイル。</summary>
    private string? PathOf(SceneSource source, bool isSound = false)
    {
        var data = Path.Combine(engineFolder, "data");
        if (source.Kind is SceneKind.Character or SceneKind.Stage)
        {
            foreach (var def in Places(source))
            {
                if (!File.Exists(def)) continue;
                var name = source.Kind == SceneKind.Character ? new CharacterFiles(def, data).Named(isSound ? "sound" : "sprite") : Value(def, "bgdef", "spr");
                if (name is not null && Beside(def, name, engineFolder) is { } path) return path;
            }
            return null;
        }
        foreach (var root in Roots)
        {
            if (Place(root, source.Def) is not { } system || Value(system, "files", "fight") is not { } fight || Beside(system, fight, root) is not { } layout) continue;
            var key = source.Kind switch { SceneKind.Fight => isSound ? "snd" : "sff", SceneKind.Effects => isSound ? "common.snd" : "fightfx.sff", _ => $"font{source.Number}" };
            if (Value(layout, "files", key) is not { } wanted || (Beside(layout, wanted, root) ?? Place(Path.Combine(root, "font"), Path.GetFileName(wanted))) is not { } found) continue;
            return found;
        }
        return null;
    }

    /// <summary>今の画面パックの、キャラセレクト。</summary>
    internal SelectScreen? Screen()
    {
        string In(params string[] names) => Path.Combine([engineFolder, .. names]);
        // IKEMENは save/config.ini、1.0より前は save/config.json に書く。
        var motif = In("save", "config.ini") is var ini && File.Exists(ini) ? Value(ini, "config", "motif")
            : In("save", "config.json") is var json && File.Exists(json) ? Regex.Match(File.ReadAllText(json), @"""Motif""\s*:\s*""([^""]*)""") is { Success: true } m ? m.Groups[1].Value : null
            : In("data", "mugen.cfg") is var cfg && File.Exists(cfg) ? Value(cfg, "options", "motif") : null;
        if (Place(engineFolder, motif ?? "data/system.def") is not { } system || Value(system, "files", "select") is not { } wanted || Beside(system, wanted, engineFolder) is not { } select) return null;
        int Count(string key, int usual) => int.TryParse(Value(system, "select info", key), out var n) && n is > 0 and <= 1000 ? n : usual;
        return new(select, Count("columns", 5), Count("rows", 2));
    }

    /// <summary>今の画面パックに登録してあるキャラのDEF。</summary>
    internal IEnumerable<string> Registered()
    {
        if (Screen()?.Path is not { } select) yield break;
        var inside = false;
        foreach (var line in CharacterFiles.Split(TextFile.Decode(File.ReadAllBytes(select))))
        {
            if (CharacterFiles.SectionOf(line) is { } section) inside = section.Trim() == "characters";
            else if (inside && line.Split(';')[0].Split(',')[0].Trim() is { Length: > 0 } name
                && Place(engineFolder, "chars/" + (name.EndsWith(".def", StringComparison.OrdinalIgnoreCase) ? name : $"{name}/{name.Split('/', '\\')[^1]}.def")) is { } def) yield return def;
        }
    }

    private static List<SpriteImage> Sprites(string path) => [.. SpriteFile.Read(File.ReadAllBytes(path)).Sprites.Select(s => s.Image)];

    /// <summary>FNTは、見出しの次に文字を並べた1枚のPCXが入っている。</summary>
    private static SpriteImage Font(byte[] file)
    {
        if (file.Length < 32 || !file.AsSpan().StartsWith("ElecbyteFnt\0"u8)) throw new InvalidDataException();
        var (at, length) = (BitConverter.ToUInt32(file, 16), BitConverter.ToUInt32(file, 20));
        if (at + (long)length > file.Length) throw new InvalidDataException();
        return SpriteImage.FromPcx(file.AsMemory((int)at, (int)length)).Image;
    }

    private IEnumerable<string> Roots => folders.Prepend(engineFolder);

    private IEnumerable<string> Places(SceneSource source)
    {
        // 記録は人からもらうこともあるので、フォルダーの外は開かない。
        if (Place(engineFolder, source.Def) is { } own) yield return own;
        var parts = source.Def.Replace('/', '\\').Split('\\', StringSplitOptions.RemoveEmptyEntries);
        foreach (var folder in folders)
            for (var skip = 0; skip < parts.Length; skip++)
                if (Place(folder, string.Join('\\', parts[skip..])) is { } path) yield return path;
    }

    private static string? Place(string folder, string name)
    {
        if (folder.Length == 0 || name.Length == 0) return null;
        var root = Path.GetFullPath(folder).TrimEnd('\\') + "\\";
        var path = Path.GetFullPath(Path.Combine(root, name.Replace('/', '\\')));
        return path.StartsWith(root, StringComparison.OrdinalIgnoreCase) && File.Exists(path) ? path : null;
    }

    /// <summary>DEFに書かれた名前から場所。DEFと同じフォルダー、MUGENのフォルダー (root)、その data の順に探す。</summary>
    private static string? Beside(string def, string name, string root)
        => CharacterFiles.PathIn("", name).Length == 0 || Path.IsPathRooted(name) ? null
            : new[] { Path.GetDirectoryName(def)!, root, Path.Combine(root, "data") }.Where(f => f.Length > 0).Select(f => Path.GetFullPath(Path.Combine(f, name.Replace('/', '\\')))).FirstOrDefault(File.Exists);

    private static string? Value(string path, string section, string key)
    {
        var inside = false;
        foreach (var line in File.ReadAllLines(path, EngineText.Ansi))
        {
            if (CharacterFiles.SectionOf(line) is { } name) inside = name.Trim() == section;
            else if (inside && Regex.Match(line, @"^\s*([^=;]+?)\s*=\s*([^;]*)") is { Success: true } m && m.Groups[1].Value.Equals(key, StringComparison.OrdinalIgnoreCase)
                && m.Groups[2].Value.Trim() is { Length: > 0 } value) return value;
        }
        return null;
    }

    /// <summary>絵が見つからない所に出す枠。</summary>
    internal static ScenePixels Frame(int width, int height)
    {
        var data = new byte[width * height];
        for (var y = 0; y < height; y++)
            for (var x = 0; x < width; x++)
                if (x == 0 || y == 0 || x == width - 1 || y == height - 1) data[y * width + x] = 1;
        return new(width, height, data);
    }
}
