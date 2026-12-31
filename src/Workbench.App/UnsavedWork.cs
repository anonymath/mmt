using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows.Threading;
using Workbench.App.Sprites;
using Workbench.Formats;

namespace Workbench.App;

public enum UnsavedKind { Text, Sprites, Sounds, Act, NewAct }

/// <summary>
/// 保存していない変更の控え。閉じる時にたずねず、次に開いた時に続きから書けるようにする。
/// 書いている間も数秒ごとに控えるので、落ちた時も残る。キャラのファイルには触らない。
/// </summary>
public sealed class UnsavedWork
{
    private const string Extension = ".mwunsaved";

    /// <param name="Copy">控えのファイル名。</param>
    private sealed record Item(UnsavedKind Kind, string Path, string Print, string Copy);
    private sealed record Character(string Def, string? Shown, int Line, List<Item> Items);
    private sealed record Session(List<Character> Characters, string? Current, string Screen);

    /// <param name="Token">中身が変わると別の実体になるもの。</param>
    private sealed record Part(UnsavedKind Kind, string Path, string Print, object Token, Action<Stream> Write);

    private readonly string _folder;
    private readonly CodeWorkspace _code;
    private readonly Func<string> _screen;
    private readonly HistoryStore _history;
    /// <summary>自動の控えで、1秒あたりに書いてよい量の目安。大きなSFFを直すたびに、全体を書き直さないため。</summary>
    private const double BytesPerSecond = 3_000_000;
    private readonly Dictionary<string, (object Token, string Print, string Copy, DateTime Next)> _kept = new(StringComparer.OrdinalIgnoreCase);
    private readonly DispatcherTimer _timer;
    private Task _writing = Task.CompletedTask;
    private string? _last;

    /// <param name="screen">見ている画面。カーソルの場所も、呼ばれた時に控える。</param>
    public UnsavedWork(string folder, CodeWorkspace code, Func<string> screen, HistoryStore history)
    {
        (_folder, _code, _screen, _history) = (Path.Combine(folder, "unsaved"), code, screen, history);
        // 閉じるキャラの履歴は、次の控えを待たずに書く。
        _code.Closing += character => { _writing.Wait(); _history.Take(Historied(character))(); };
        _timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(3) };
        _timer.Tick += (_, _) => { if (_writing.IsCompleted) { var write = Prepare(isLast: false); _writing = Task.Run(() => write()); } };
    }

    private string SessionPath => Path.Combine(_folder, "session.json");

    /// <summary>今の中身を控え終えるまで待つ。</summary>
    /// <returns>控えられたか。</returns>
    public bool Save()
    {
        _writing.Wait();
        return Prepare(isLast: true)();
    }

    private static IEnumerable<IHistoried> Historied(OpenCharacter c) => [.. c.Files, .. c.Acts, .. c.Sprites is { } sprites ? [sprites] : Array.Empty<IHistoried>(), .. c.Sounds is { } sounds ? [sounds] : Array.Empty<IHistoried>()];

    /// <summary>画面のスレッドで中身をつかみ、書く作業は裏でもできるようにする。</summary>
    private Func<bool> Prepare(bool isLast)
    {
        var (current, screen) = (_code.Current?.DefPath, _screen());
        var characters = _code.Characters.ConvertAll(c => (c.DefPath, c.CurrentFile?.Path, Line: c.CurrentFile is { } f ? f.Document.GetLineByOffset(Math.Min(f.Caret, f.Document.TextLength)).LineNumber : 1, Parts: PartsOf(c).ToList()));
        var history = _history.Take(_code.Characters.SelectMany(Historied));
        return () =>
        {
            history();
            try
            {
                Directory.CreateDirectory(_folder);
                var session = JsonSerializer.Serialize(new Session(characters.ConvertAll(c => new Character(c.DefPath, c.Path, c.Line, c.Parts.ConvertAll(p => Keep(p, isLast)))), current, screen));
                if (session == _last) return true;
                File.WriteAllText(SessionPath + ".tmp", session);
                File.Move(SessionPath + ".tmp", SessionPath, overwrite: true);
                _last = session;
                // 新しい一覧を書き終えてから、使わなくなった控えを消す。
                foreach (var old in Directory.GetFiles(_folder, "*" + Extension).Where(f => !session.Contains(Path.GetFileName(f)))) File.Delete(old);
                return true;
            }
            // 閉じる時は、控えられなければ今まで通り保存するかをたずねる。
            catch (Exception) { return false; }
        };
    }

    private static IEnumerable<Part> PartsOf(OpenCharacter character)
    {
        foreach (var file in character.Files.Where(f => f.IsChanged))
        {
            var text = file.Document.CreateSnapshot();
            // Shift_JISなどで書けない文字も失わないよう、画面にある文字のまま控える。
            yield return new(UnsavedKind.Text, file.Path, file.Source.Print, file.Document.Version, to => { to.Write([0xFF, 0xFE]); to.Write(MemoryMarshal.AsBytes(text.Text.AsSpan())); });
        }
        if (character.Sprites is { IsChanged: true } sprites) yield return new(UnsavedKind.Sprites, sprites.Path, sprites.Print, sprites.Items, sprites.Copy());
        if (character.Sounds is { IsChanged: true } sounds) yield return new(UnsavedKind.Sounds, sounds.Path, sounds.Print, sounds.Items, sounds.Copy());
        foreach (var act in character.ChangedActs)
        {
            var colors = act.Colors;
            yield return new(act.IsNew ? UnsavedKind.NewAct : UnsavedKind.Act, act.Path, act.Print, colors, to => to.Write(colors.ToAct()));
        }
    }

    internal static string ToText(byte[] copy) => new(MemoryMarshal.Cast<byte, char>(copy.AsSpan(2)));

    private Item Keep(Part part, bool isLast)
    {
        if (!_kept.TryGetValue(part.Path, out var kept) || kept.Print != part.Print || !ReferenceEquals(kept.Token, part.Token) && (isLast || DateTime.UtcNow >= kept.Next) || !File.Exists(Path.Combine(_folder, kept.Copy)))
        {
            var copy = Guid.NewGuid().ToString("N") + Extension;
            using var file = new FileStream(Path.Combine(_folder, copy), FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 16);
            part.Write(file);
            file.Flush(flushToDisk: true);
            kept = (part.Token, part.Print, copy, DateTime.UtcNow.AddSeconds(file.Length / BytesPerSecond));
            _kept[part.Path] = kept;
        }
        return new(part.Kind, part.Path, part.Print, kept.Copy);
    }

    /// <summary>前に閉じた時に開いていたキャラを開き、保存していなかった中身に戻す。終わったら控え始める。</summary>
    /// <returns>前に見ていた画面。何も開かなければ null。</returns>
    public string? Restore()
    {
        Session? session = null;
        try
        {
            if (File.Exists(SessionPath)) session = JsonSerializer.Deserialize<Session>(File.ReadAllText(SessionPath));
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException)
        {
            // 読めない控えの上に、新しい控えを書かない。
            Report(() => { var to = $"{_folder}-{DateTime.Now:yyyyMMdd-HHmmss}"; Directory.Move(_folder, to); return to; }, "session.json");
        }
        List<(Item Item, string Name)> failed = [];
        foreach (var was in session?.Characters ?? [])
        {
            if (!File.Exists(was.Def) || !_code.Open(was.Def)) { failed.AddRange(was.Items.Select(i => (i, Path.GetFileName(i.Path)))); continue; }
            var character = _code.Current!;
            foreach (var item in was.Items)
            {
                try { _code.Restore(character, item.Kind, item.Path, File.ReadAllBytes(Path.Combine(_folder, item.Copy)), item.Print); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or SpriteFileException or NotSupportedException) { failed.Add((item, Path.GetFileName(item.Path))); }
            }
            _code.EndRestore(character);
            if (was.Shown is { } shown && File.Exists(shown)) _code.GoTo(shown, was.Line, focus: false);
        }
        if (failed.Count > 0)
            Report(() =>
            {
                var to = Path.Combine(Path.GetDirectoryName(_folder)!, "rescued", $"{DateTime.Now:yyyyMMdd-HHmmss}");
                Directory.CreateDirectory(to);
                var n = 0;
                // 同じ名前のファイルが、別のキャラにもあることがある。
                foreach (var (item, name) in failed) File.Copy(Path.Combine(_folder, item.Copy), Path.Combine(to, $"{++n}_{name}"));
                return to;
            }, string.Join(", ", failed.Select(f => f.Name)));
        if (_code.Characters.Find(c => CodeWorkspace.Same(c.DefPath, session?.Current ?? "")) is { } current) _code.Show(current);
        _timer.Start();
        return _code.Characters.Count > 0 ? session?.Screen : null;
    }

    private static void Report(Func<string> move, string names)
    {
        string place;
        try { place = move(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { place = e.Message; }
        App.ShowProblem(new Message("Unsaved_NotRestored", names, place));
    }
}
