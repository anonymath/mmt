using System.IO.Compression;
using System.IO.Hashing;
using System.Text;
using System.Text.Json;
using Microsoft.Win32.SafeHandles;

namespace Workbench.Debug;

/// <param name="Time">このフレームの試合時間。</param>
/// <param name="IsProblem">処理の途中で落ちた、または止まった時の値。</param>
public readonly record struct FrameEntry(int Time, bool IsProblem, int Data, int Screen);

/// <summary>
/// 記録を好きなフレームから読む。記録中のファイルも、開いた時点までを読める。
/// 値は差分で書かれているので、60フレームごとの全体の記録から順に戻す。画面は、動画の一続きの先頭から順に戻す。
/// </summary>
public sealed class Recording : IDisposable
{
    /// <param name="Block">値のかたまりの番号。1件ずつ書かれたものは -1。</param>
    /// <param name="Start">かたまりを戻した中での位置。動画では、一続きの中の何枚目か。</param>
    private readonly record struct Item(long At, int Packed, int Raw, bool IsKey, int Block = -1, int Start = 0);

    private sealed class ValueBlock(Item item, int head)
    {
        public Item Item => item;
        /// <summary>縮めた中身の前にある、見出しの長さ。</summary>
        public int Head => head;
        /// <summary>並列に読む時も、使っている間だけ共有する。</summary>
        public WeakReference<byte[]>? Data { get; set; }
    }

    private readonly SafeFileHandle _file;
    private readonly List<Item> _data = [], _screens = [];
    private readonly List<ValueBlock> _blocks = [];
    private readonly List<(Item Item, int FirstFrame, int Count)> _sounds = [];
    private readonly List<(int Index, SoundClip? Clip)> _heard = [];
    private readonly byte[]?[] _recent = new byte[]?[2];
    private readonly Func<uint, uint, int, string[]> _names;
    private readonly bool _isWide, _isScripted;
    private readonly Chain<FramePages> _frameChain;
    private readonly Chain<ScreenImage> _screenChain;
    private readonly List<(int First, IEnumerator<ScreenImage> Reader, List<ScreenImage> Images)> _clips = [];

    public string Path { get; }
    public IReadOnlyList<FrameEntry> Frames { get; }

    /// <summary>出来事と、その時までに終わっていたフレームの位置。</summary>
    public IReadOnlyList<(int Frame, RecordedEvent Event)> Events { get; }

    public bool HasScreens => _screens.Count > 0;
    /// <summary>MUGENが出した音を、そのまま残してある。</summary>
    public bool HasSound => _sounds.Count > 0;

    /// <exception cref="InvalidDataException">記録のファイルではない、または1フレームも入っていない。</exception>
    public Recording(string path)
    {
        Path = path;
        _file = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        try
        {
            var frames = new List<FrameEntry>();
            var events = new List<(int, RecordedEvent)>();
            Index(frames, events);
            if (frames.Count == 0) throw new InvalidDataException(path);
            (Frames, Events) = (frames, events);
        }
        catch
        {
            _file.Dispose();
            throw;
        }
        var info = RecordingInfo.Load(path);
        (_isWide, _isScripted) = (info?.Engine == Mugen11View.Name, info?.Engine == IkemenView.Name);
        var names = info?.Commands ?? [];
        _names = (character, _, count) => names.TryGetValue(character, out var found) && found?.Length == count && !found.Contains(null) ? found : [];
        _frameChain = new(this, _data, DecodeFrame);
        _screenChain = new(this, _screens, DecodeScreen);
    }

    private void Index(List<FrameEntry> frames, List<(int, RecordedEvent)> events)
    {
        // 見出しだけを読む。中身は飛ばすので、長い記録でもすぐに終わる。
        var length = RandomAccess.GetLength(_file);
        var head = new byte[18];
        if (RandomAccess.Read(_file, head.AsSpan(0, 8), 0) != 8 || Encoding.ASCII.GetString(head, 0, 8) is not (RecordingWriter.Magic or RecordingWriter.OldMagic)) throw new InvalidDataException(Path);
        FrameEntry? problem = null;
        var shown = new List<(int Frame, int Screen)>();
        for (long at = 8; at + 18 <= length;)
        {
            if (RandomAccess.Read(_file, head, at) != 18) break;
            var h = new Block(head);
            var item = new Item(at + 18, h.I32(10), h.I32(6), h.U8(1) != 0);
            if (item.Packed < 0 || item.Raw < 0 || item.At + item.Packed > length) break; // 書きかけの1件
            var time = h.I32(2);
            switch ((RecordKind)h.U8(0))
            {
                case RecordKind.Frame or RecordKind.Fault:
                    AddValue((RecordKind)h.U8(0), time, item);
                    break;
                case RecordKind.Values:
                    foreach (var (kind, when, one) in HeadsOf(item)) AddValue(kind, when, one);
                    break;
                case RecordKind.Video or RecordKind.Screens or RecordKind.Movie:
                    // 壊れた一続きは飛ばす。そこの画面だけが、直前のものになる。
                    if (Unpack(item) is not { } clip) break;
                    try
                    {
                        foreach (var (frame, i) in ((RecordKind)h.U8(0) switch { RecordKind.Video => VideoClip.Read(clip).Frames, RecordKind.Movie => HardwareClip.Read(clip).Frames, _ => ScreenClip.FramesOf(clip) }).Select((f, i) => (f, i))) { _screens.Add(item with { IsKey = i == 0, Start = i }); shown.Add((frame, _screens.Count - 1)); }
                    }
                    catch (InvalidDataException) { }
                    break;
                case RecordKind.Sound:
                    var place = new byte[SoundClip.HeadSize];
                    if (item.Packed >= place.Length && RandomAccess.Read(_file, place, item.At) == place.Length) _sounds.Add((item, BitConverter.ToInt32(place), BitConverter.ToInt32(place, 4)));
                    break;
                case RecordKind.Screen:
                    _screens.Add(item);
                    if (frames.Count > 0 && frames[^1].Time == time) frames[^1] = frames[^1] with { Screen = _screens.Count - 1 };
                    break;
                case RecordKind.Event:
                    if (Read<byte[]>(item, (raw, _) => raw, null) is { } text && JsonSerializer.Deserialize<RecordedEvent>(text) is { } found) events.Add((Math.Max(0, frames.Count - 1), found));
                    break;
            }
            at = item.At + item.Packed;
        }
        // MUGENが自分で処理して続いた時の途中の値は、試合の流れに入れない。
        if (problem is { } last && frames.Count > 0) frames.Add(last);
        // 動画は値より後に書かれる。写せなかったフレームには、直前の画面を当てる。
        foreach (var (frame, screen) in shown) if (frame >= 0 && frame < frames.Count) frames[frame] = frames[frame] with { Screen = screen };
        if (shown.Count > 0) for (var i = 1; i < frames.Count; i++) if (frames[i].Screen < 0) frames[i] = frames[i] with { Screen = frames[i - 1].Screen };

        void AddValue(RecordKind kind, int time, Item item)
        {
            _data.Add(item);
            // 1枚ずつ残した画面は、値の後に書かれる。それまでは、直前の画面。
            var entry = new FrameEntry(time, kind == RecordKind.Fault, _data.Count - 1, shown.Count > 0 ? -1 : _screens.Count - 1);
            if (kind == RecordKind.Fault) problem = entry;
            else { problem = null; frames.Add(entry); }
        }
    }

    /// <summary>値のかたまりの、見出しだけを読む。</summary>
    private List<(RecordKind Kind, int Time, Item Item)> HeadsOf(Item block)
    {
        List<(RecordKind, int, Item)> found = [];
        var count = new byte[4];
        if (block.Packed < 4 || RandomAccess.Read(_file, count, block.At) != 4 || BitConverter.ToInt32(count) is not (> 0 and var n) || n > (block.Packed - 4) / ValueHead.Size) return found;
        var heads = new byte[n * ValueHead.Size];
        if (RandomAccess.Read(_file, heads, block.At + 4) != heads.Length) return found;
        var h = new Block(heads);
        long start = 0;
        for (var i = 0; i < n; i++)
        {
            var (at, length) = (i * ValueHead.Size, h.I32(i * ValueHead.Size + 6));
            if (length < 0 || start + length > block.Raw || (RecordKind)h.U8(at) is not (RecordKind.Frame or RecordKind.Fault)) return [];
            found.Add(((RecordKind)h.U8(at), h.I32(at + 2), new(0, 0, length, h.U8(at + 1) != 0, _blocks.Count, (int)start)));
            start += length;
        }
        _blocks.Add(new(block, 4 + heads.Length));
        return found;
    }

    private byte[]? DataOf(int index)
    {
        var block = _blocks[index];
        lock (block)
        {
            byte[]? data = null;
            if (block.Data?.TryGetTarget(out data) != true)
            {
                // 大きさを偽った小さなファイルに、メモリを使い切らされないようにする。
                if (block.Item.Raw > 1 << 30 || ReadPacked(block.Item) is not { } packed) return null;
                data = new byte[block.Item.Raw];
                if (!BrotliDecoder.TryDecompress(packed.AsSpan(block.Head), data, out var size) || size != data.Length) return null;
                block.Data = new(data);
            }
            // 続けて読む間は、捨てられないようにする。
            if (!ReferenceEquals(_recent[0], data)) (_recent[0], _recent[1]) = (data, _recent[0]);
            return data;
        }
    }

    /// <summary>壊れていて読めなければ null。</summary>
    private T? Read<T>(Item item, Func<byte[], T?, T> decode, T? previous) where T : class
    {
        try { return Unpack(item) is { } raw ? decode(raw, previous) : null; }
        catch (Exception e) when (e is IOException or InvalidDataException) { return null; }
    }

    private byte[]? Unpack(Item item)
    {
        // 1件は数MB。Deflate は1000倍ほどまでしか縮まない。大きさを偽った小さなファイルに、メモリを使い切らされないようにする。
        if (item.Block >= 0) return DataOf(item.Block)?[item.Start..(item.Start + item.Raw)];
        if (item.Raw > Math.Min(256 << 20, item.Packed * 1100L + 100) || ReadPacked(item) is not { } packed) return null;
        if (KindOf(item) is RecordKind.Video or RecordKind.Screens or RecordKind.Movie or RecordKind.Sound) return packed;
        var raw = new byte[item.Raw];
        using var z = new DeflateStream(new MemoryStream(packed), CompressionMode.Decompress);
        z.ReadExactly(raw);
        return raw;
    }

    private byte[]? ReadPacked(Item item)
    {
        var packed = new byte[item.Packed];
        return RandomAccess.Read(_file, packed, item.At) == packed.Length && Crc32.HashToUInt32(packed) == ReadCrc(item) ? packed : null;
    }

    private RecordKind KindOf(Item item)
    {
        var kind = new byte[1];
        return RandomAccess.Read(_file, kind, item.At - 18) == 1 ? (RecordKind)kind[0] : 0;
    }

    private uint ReadCrc(Item item)
    {
        var crc = new byte[4];
        return RandomAccess.Read(_file, crc, item.At - 4) == 4 ? BitConverter.ToUInt32(crc) : 0;
    }

    /// <summary>記録したMUGENの版に合わせて読む。</summary>
    private MemoryView View(FramePages pages) => _isWide ? new Mugen11View(pages) { CommandNames = pages.CommandNames } : pages;

    private FramePages DecodeFrame(byte[] raw, FramePages? previous) => FramePages.Decode(raw, previous, _names, _isScripted);

    private static ScreenImage DecodeScreen(byte[] raw, ScreenImage? previous)
    {
        if (raw.Length < 4) throw new InvalidDataException();
        var pixels = raw[4..];
        var (w, h) = (raw[0] | raw[1] << 8, raw[2] | raw[3] << 8);
        if (w == 0 || h == 0 || pixels.Length != (w * 2L + 3) / 4 * 4 * h || previous is not null && previous.Pixels.Length != pixels.Length) throw new InvalidDataException();
        return new(w, h, previous is null ? pixels : Delta.Xor(pixels, previous.Pixels));
    }

    /// <summary>画面からの読み出し。1つのスレッドだけで使う。</summary>
    public GameSnapshot? ReadSnapshot(int frame) => _frameChain.Read(Frames[frame].Data) is { } pages ? new SnapshotReader(View(pages)).Read() : null;

    /// <summary>そのフレームの画面。写せなかった時は、直前の画面。</summary>
    public ScreenImage? ReadScreen(int frame) => Frames[frame].Screen is >= 0 and var at ? KindOf(_screens[at]) == RecordKind.Screen ? _screenChain.Read(at) : ReadClip(at) : null;

    /// <summary>記録した時のMUGENのフォルダー。分からなければ空。</summary>
    public string EngineFolder => Frames.Count > 0 && _frameChain.Read(Frames[0].Data) is { } pages && !_isWide && !_isScripted && pages.Read(pages.Pointer(WinMugenLayout.GamePointer) + WinMugenLayout.Scene.EngineFolder, 260) is { } name
        ? EngineText.Ansi.GetString(name.Data).Split('\0')[0] : "";

    /// <summary>値から描き直した画面。描き直すための値を残していない記録では null。</summary>
    public ScreenImage? ReadScene(int frame, SceneFiles files)
    {
        if (_isWide || _isScripted) return null;
        while (frame > 0 && _frameChain.Read(Frames[frame].Data) is { } skipped && SceneReader.IsSkipped(skipped)) frame--;
        if (_frameChain.Read(Frames[frame].Data) is not { } pages || !SceneReader.IsKept(pages) || SceneReader.SizeOf(pages) is not { } size) return null;
        var canvas = new SceneCanvas(size.Width, size.Height);
        new SceneReader(pages, canvas, files).Draw();
        return canvas.ToImage();
    }

    /// <summary>そのフレームで鳴っている音。音の値を残していない、β11までの記録では空。</summary>
    public List<HeardSound> ReadSounds(int frame, SceneFiles files) => _frameChain.Read(Frames[frame].Data) is { } pages ? new SoundReader(View(pages), files).Read() : [];

    /// <summary>そのフレームの時の音の一続き。残っていなければ null。</summary>
    public SoundClip? ReadSound(int frame)
    {
        var (low, high) = (0, _sounds.Count - 1);
        while (low < high) { var middle = (low + high + 1) / 2; if (_sounds[middle].FirstFrame <= frame) low = middle; else high = middle - 1; }
        if (_sounds.Count == 0 || frame < _sounds[low].FirstFrame || frame - _sounds[low].FirstFrame >= _sounds[low].Count) return null;
        if (_heard.Find(h => h.Index == low && h.Clip is not null).Clip is { } kept) return kept;
        var clip = Read<SoundClip>(_sounds[low].Item, (raw, _) => SoundClip.Read(raw), null);
        _heard.Add((low, clip));
        if (_heard.Count > 3) _heard.RemoveAt(0);
        return clip;
    }

    /// <summary>1コマずつ戻しても待たせないよう、戻した絵を2つの一続き分だけ取っておく。</summary>
    private ScreenImage? ReadClip(int index)
    {
        var first = index - _screens[index].Start;
        var at = _clips.FindIndex(c => c.First == first);
        try
        {
            if (at < 0)
            {
                if (Unpack(_screens[first]) is not { } raw) return null;
                _clips.Insert(0, (first, (KindOf(_screens[first]) switch { RecordKind.Video => VideoClip.Read(raw).Images(), RecordKind.Movie => HardwareClip.Read(raw).Images(), _ => ScreenClip.Images(raw) }).GetEnumerator(), []));
                if (_clips.Count > 2) { _clips[2].Reader.Dispose(); _clips.RemoveAt(2); }
            }
            else if (at > 0) (_clips[0], _clips[at]) = (_clips[at], _clips[0]);
            var (_, reader, images) = _clips[0];
            while (images.Count <= index - first) images.Add(reader.MoveNext() ? reader.Current : throw new InvalidDataException());
            return images[index - first];
        }
        catch (Exception e) when (e is IOException or InvalidDataException or DllNotFoundException or BadImageFormatException or InvalidOperationException) { return null; }
    }

    /// <summary>全フレームの値を、順番を問わず並列に読む。visit は複数のスレッドから呼ばれる。</summary>
    public void VisitAll(Action<int, GameSnapshot> visit, CancellationToken stop)
    {
        var frameOf = new Dictionary<int, int>();
        for (var i = 0; i < Frames.Count; i++) frameOf[Frames[i].Data] = i;
        var keys = Enumerable.Range(0, _data.Count).Where(i => _data[i].IsKey).ToList();
        var options = new ParallelOptions { CancellationToken = stop, MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount / 2) };
        Parallel.For(0, keys.Count, options, k =>
        {
            FramePages? pages = null;
            for (var i = keys[k]; i < (k + 1 < keys.Count ? keys[k + 1] : _data.Count); i++)
            {
                stop.ThrowIfCancellationRequested();
                pages = Read(_data[i], DecodeFrame, pages);
                if (pages is null) return;
                if (frameOf.TryGetValue(i, out var frame) && new SnapshotReader(View(pages)).Read() is { } snapshot) visit(frame, snapshot);
            }
        });
    }

    public void Dispose()
    {
        foreach (var clip in _clips) clip.Reader.Dispose();
        _file.Dispose();
    }

    /// <summary>差分の並び。1コマずつ戻しても待たせないよう、戻した結果を2区間分だけ取っておく。</summary>
    private sealed class Chain<T>(Recording owner, List<Item> items, Func<byte[], T?, T> decode) where T : class
    {
        private readonly List<(int Key, List<T> Values)> _groups = [];

        public T? Read(int index)
        {
            var key = index;
            while (key > 0 && !items[key].IsKey) key--;
            var at = _groups.FindIndex(g => g.Key == key);
            var group = at < 0 ? (key, []) : _groups[at];
            if (at >= 0) _groups.RemoveAt(at);
            _groups.Insert(0, group);
            if (_groups.Count > 2) _groups.RemoveAt(2);
            var values = group.Item2;
            while (values.Count <= index - key)
            {
                if (owner.Read(items[key + values.Count], decode, values.Count == 0 ? null : values[^1]) is not { } value) return null;
                values.Add(value);
            }
            return values[index - key];
        }
    }
}
