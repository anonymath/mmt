using System.IO;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using ICSharpCode.AvalonEdit.Document;
using Workbench.Formats;

namespace Workbench.App;

/// <summary>前に開いていた時の中身。選ばれるまで読まない。</summary>
public sealed record PastState(string File, int Record);

/// <summary>
/// 作業の履歴を、アプリを閉じても残す。ファイルを開いてから閉じるまでを1つのファイルとし、前と違う所だけを書き足す。
/// 1つのファイルに最初の中身も入っているので、キャラのファイルを消したり替えたりしても戻せる。
/// </summary>
public sealed class HistoryStore(string root)
{
    private const string Extension = ".mmthistory";
    private readonly Dictionary<WorkHistory, Log> _logs = [];
    private readonly Dictionary<string, (long Length, List<HistoryEntry> Entries)> _read = [];

    private string FolderOf(string path) =>
        Path.Combine(root, Path.GetFileName(path) + "_" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(path.ToLowerInvariant())))[..16]);

    /// <summary>画面のスレッドで、まだ書いていない分を受け取る。</summary>
    /// <returns>書く作業。裏のスレッドで、受け取った順に呼ぶ。</returns>
    public Action Take(IEnumerable<IHistoried> files)
    {
        List<(Log Log, List<HistoryStep> Steps)> todo = [];
        foreach (var file in files)
        {
            var steps = file.History.TakeSteps();
            if (steps.Count == 0 && !(_logs.TryGetValue(file.History, out var known) && known.IsBehind)) continue;
            if (!_logs.TryGetValue(file.History, out var log)) _logs[file.History] = log = new(FolderOf(file.Path));
            todo.Add((log, steps));
        }
        return () => { foreach (var (log, steps) in todo) log.Write(steps); };
    }

    /// <summary>前に開いていた時の履歴。新しい順。</summary>
    public List<HistoryEntry> PastOf(IHistoried file)
    {
        var now = _logs.GetValueOrDefault(file.History)?.Path;
        List<HistoryEntry> all = [];
        foreach (var one in Files(FolderOf(file.Path)).Where(f => f.FullName != now))
        {
            if (!_read.TryGetValue(one.FullName, out var known) || known.Length != one.Length)
            {
                try { known = _read[one.FullName] = (one.Length, Log.ReadEntries(one.FullName)); }
                // 途中で切れたものは読めた分だけ、開けないものは飛ばす。
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException) { continue; }
            }
            all.AddRange(known.Entries);
        }
        return [.. all.OrderByDescending(e => e.Time)];
    }

    /// <summary>このファイルの履歴を、前の分も含めて消す。</summary>
    public void Forget(IHistoried file)
    {
        _logs.Remove(file.History);
        foreach (var one in Files(FolderOf(file.Path))) Delete(one);
    }

    private static List<FileInfo> Files(string folder, SearchOption depth = SearchOption.TopDirectoryOnly) =>
        Directory.Exists(folder) ? [.. new DirectoryInfo(folder).EnumerateFiles("*" + Extension, depth)] : [];

    public (int Count, long Bytes) Measure() { var all = Files(root, SearchOption.AllDirectories); return (all.Count, all.Sum(f => f.Length)); }

    /// <summary>合計が上限を超えていたら、古いものから消す。</summary>
    /// <param name="dry">消さずに、消える量だけを調べる。</param>
    /// <returns>消した量。</returns>
    public long Prune(long maxBytes, bool dry = false)
    {
        var gone = 0L;
        // 今書いているものは、書くたびに日時が新しくなるので、最後まで残る。
        try
        {
            var all = Files(root, SearchOption.AllDirectories).OrderByDescending(f => f.LastWriteTimeUtc).ToList();
            var total = 0L;
            for (var i = 0; i < all.Count; i++)
            {
                var size = all[i].Length; // 消したあとは読めない
                if ((total += size) > maxBytes && i > 0 && (dry || Delete(all[i]))) gone += size;
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } // 数えている間に消えた
        return gone;
    }

    /// <returns>使用中などで消せなかった数。</returns>
    public int Clear() => Files(root, SearchOption.AllDirectories).Count(f => !Delete(f));

    private static bool Delete(FileInfo file)
    {
        try
        {
            file.Delete();
            if (!file.Directory!.EnumerateFileSystemInfos().Any()) file.Directory.Delete();
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    /// <summary>1つのファイルへの書き足しと、読み出し。</summary>
    private sealed class Log(string folder)
    {
        private static readonly byte[] Mark = "MMTHIS1\0"u8.ToArray();
        private readonly List<HistoryStep> _steps = [];
        private IFormat? _format;
        private object? _before;

        public string? Path { get; private set; }
        /// <summary>書けなかった分が残っている。</summary>
        public bool IsBehind { get; private set; }

        public void Write(List<HistoryStep> steps)
        {
            _steps.AddRange(steps);
            // 設定で消された時と、書けなかった時は、中身の全部から別のファイルに書き始める。
            if (IsBehind || Path is not null && !File.Exists(Path)) Path = null;
            if (_steps.Count == 0) return;
            try
            {
                IsBehind = true;
                var isNew = Path is null;
                if (isNew)
                {
                    Directory.CreateDirectory(folder);
                    (Path, _before, _format) = (System.IO.Path.Combine(folder, $"{DateTime.Now:yyyyMMdd-HHmmss-fff}{Extension}"), null, FormatOf(_steps[0].Entry.State));
                }
                using var file = new FileStream(Path!, isNew ? FileMode.CreateNew : FileMode.Open, FileAccess.Write, FileShare.Read, 1 << 16);
                file.Seek(0, SeekOrigin.End);
                using var to = new BinaryWriter(file);
                if (isNew) { to.Write(Mark); to.Write(_format!.Kind); }
                foreach (var (entry, replaces) in _steps)
                {
                    to.Write(entry.Time.Ticks);
                    to.Write(replaces);
                    to.Write(entry.IsSaved);
                    to.Write(entry.What.Key);
                    to.Write(entry.What.Values.Length);
                    foreach (var value in entry.What.Values) to.Write(value?.ToString() ?? "");
                    to.Write(entry.Detail);
                    to.Flush();
                    // 長さは中身の後で書く。0のままなら、書いている途中で落ちたもの。
                    var at = file.Position;
                    to.Write(0L);
                    _format!.Write(to, _before, entry.State);
                    to.Flush();
                    var end = file.Position;
                    file.Position = at;
                    to.Write(end - at - 8);
                    to.Flush();
                    file.Position = end;
                    _before = entry.State;
                }
                _steps.Clear();
                IsBehind = false;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } // 次に書く時に、もう一度試す
        }

        private static BinaryReader Open(string path, out IFormat format)
        {
            var from = new BinaryReader(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete));
            try
            {
                if (!from.ReadBytes(Mark.Length).AsSpan().SequenceEqual(Mark)) throw new InvalidDataException();
                format = FormatOf(from.ReadByte());
                return from;
            }
            catch { from.Dispose(); throw; }
        }

        private static HistoryEntry ReadHead(BinaryReader from, string path, int record, out bool replaces, out long end)
        {
            var time = new DateTime(from.ReadInt64());
            replaces = from.ReadBoolean();
            var (isSaved, key) = (from.ReadBoolean(), from.ReadString());
            var values = new object?[from.ReadInt32() is >= 0 and < 20 and var n ? n : throw new InvalidDataException()];
            for (var i = 0; i < n; i++) values[i] = from.ReadString();
            var detail = from.ReadString();
            var length = from.ReadInt64();
            end = from.BaseStream.Position + length;
            if (length <= 0 || end > from.BaseStream.Length) throw new EndOfStreamException();
            return new(time, new(key, values), detail, new PastState(path, record), isSaved);
        }

        public static List<HistoryEntry> ReadEntries(string path)
        {
            using var from = Open(path, out _);
            List<HistoryEntry> all = [];
            try
            {
                for (var i = 0; from.BaseStream.Position < from.BaseStream.Length; i++)
                {
                    var entry = ReadHead(from, path, i, out var replaces, out var end);
                    if (replaces && all.Count > 0) all[^1] = entry; else all.Add(entry);
                    from.BaseStream.Position = end;
                }
            }
            // 途中で切れているか、壊れている。そこまでを使う。
            catch (Exception e) when (e is EndOfStreamException or ArgumentException or FormatException) { }
            return all;
        }

        public static object ReadState(PastState state)
        {
            using var from = Open(state.File, out var format);
            object? now = null;
            for (var i = 0; i <= state.Record; i++)
            {
                ReadHead(from, state.File, i, out _, out _);
                now = format.Read(from, now);
            }
            return now!;
        }
    }

    public static object Read(PastState state)
    {
        try { return Log.ReadState(state); }
        // 壊れたファイル。
        catch (Exception e) when (e is ArgumentException or InvalidCastException or OverflowException or FormatException or OutOfMemoryException) { throw new InvalidDataException(e.Message, e); }
    }

    // ---- 中身の書き方。前と違う所だけを書く ----

    private interface IFormat
    {
        byte Kind { get; }
        void Write(BinaryWriter to, object? before, object now);
        object Read(BinaryReader from, object? before);
    }

    private static IFormat FormatOf(object state) => FormatOf((byte)(state switch { ITextSource => 1, SpritePalette => 2, SpriteList => 5, List<Sprite> => 3, List<Sound> => 4, _ => 0 }));

    private static IFormat FormatOf(byte kind)
    {
        switch (kind)
        {
            case 1: return new TextFormat();
            case 2: return new ColorsFormat();
            case 3: // 0.5 まで。色の表がない
                var sprites = new SpriteLog();
                return new ListFormat<Sprite>(kind, sprites.Write, sprites.Read);
            case 5: return new SpritesFormat();
            case 4:
                // 番号だけを変えた音は、同じ中身を指す。
                var (ids, data) = (new Dictionary<ReadOnlyMemory<byte>, int>(), new List<byte[]>());
                return new ListFormat<Sound>(kind, (to, s) =>
                {
                    to.Write(s.Group);
                    to.Write(s.Number);
                    var isKnown = ids.TryGetValue(s.Data, out var id);
                    to.Write(isKnown ? id : -1);
                    if (isKnown) return;
                    ids[s.Data] = ids.Count;
                    to.Write(s.Data.Length);
                    to.Write(s.Data.Span);
                }, from =>
                {
                    var (group, number, id) = (from.ReadInt32(), from.ReadInt32(), from.ReadInt32());
                    if (id < 0) { id = data.Count; data.Add(from.ReadBytes(from.ReadInt32())); }
                    return new Sound(group, number, data[id]);
                });
            default: throw new InvalidDataException();
        }
    }

    private sealed class SpritesFormat : IFormat
    {
        private readonly SpriteLog _log = new();
        private readonly ListFormat<Sprite> _list;
        public SpritesFormat() => _list = new(Kind, _log.Write, _log.Read);
        public byte Kind => 5;

        public void Write(BinaryWriter to, object? before, object now)
        {
            _list.Write(to, before, now);
            to.Write(((SpriteList)now).Palettes is not null);
            if (((SpriteList)now).Palettes is { } table) _log.WriteTable(to, table);
        }

        public object Read(BinaryReader from, object? before)
        {
            var items = (List<Sprite>)_list.Read(from, before);
            return new SpriteList(items, from.ReadBoolean() ? _log.ReadTable(from) : null);
        }
    }

    private sealed class ColorsFormat : IFormat
    {
        public byte Kind => 2;
        public void Write(BinaryWriter to, object? before, object now) => to.Write(((SpritePalette)now).ToAct());
        public object Read(BinaryReader from, object? before) => SpritePalette.FromAct(from.ReadBytes(SpritePalette.Size));
    }

    private sealed class TextFormat : IFormat
    {
        public byte Kind => 1;

        public void Write(BinaryWriter to, object? before, object now)
        {
            var (old, text) = ((before as ITextSource)?.Text ?? "", ((ITextSource)now).Text);
            var (start, end) = (old.AsSpan().CommonPrefixLength(text), 0);
            while (end < Math.Min(old.Length, text.Length) - start && old[^(end + 1)] == text[^(end + 1)]) end++;
            var added = MemoryMarshal.AsBytes(text.AsSpan(start, text.Length - start - end)).ToArray();
            using var packed = new MemoryStream();
            using (var zip = new DeflateStream(packed, CompressionLevel.Fastest, leaveOpen: true)) zip.Write(added);
            to.Write(start);
            to.Write(end);
            to.Write((int)packed.Length);
            to.Write(packed.GetBuffer(), 0, (int)packed.Length);
        }

        public object Read(BinaryReader from, object? before)
        {
            var (old, start, end) = ((before as ITextSource)?.Text ?? "", from.ReadInt32(), from.ReadInt32());
            using var text = new MemoryStream();
            using (var zip = new DeflateStream(new MemoryStream(from.ReadBytes(from.ReadInt32())), CompressionMode.Decompress)) zip.CopyTo(text);
            return new StringTextSource(string.Concat(old.AsSpan(0, start), MemoryMarshal.Cast<byte, char>(text.GetBuffer().AsSpan(0, (int)text.Length)), old.AsSpan(old.Length - end)));
        }
    }

    private sealed class ListFormat<T>(byte kind, Action<BinaryWriter, T> write, Func<BinaryReader, T> read) : IFormat where T : class
    {
        public byte Kind => kind;

        public void Write(BinaryWriter to, object? before, object now)
        {
            var (old, items) = (before as List<T> ?? [], (List<T>)now);
            var (start, end, both) = (0, 0, Math.Min(old.Count, items.Count));
            while (start < both && ReferenceEquals(old[start], items[start])) start++;
            while (end < both - start && ReferenceEquals(old[^(end + 1)], items[^(end + 1)])) end++;
            to.Write(start);
            to.Write(end);
            to.Write(items.Count - start - end);
            for (var i = start; i < items.Count - end; i++) write(to, items[i]);
        }

        public object Read(BinaryReader from, object? before)
        {
            var (old, start, end, count) = (before as List<T> ?? [], from.ReadInt32(), from.ReadInt32(), from.ReadInt32());
            var items = old.GetRange(0, start);
            for (var i = 0; i < count; i++) items.Add(read(from));
            items.AddRange(old.GetRange(old.Count - end, end));
            return items;
        }
    }
}
