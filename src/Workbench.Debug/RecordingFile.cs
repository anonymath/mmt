using System.Buffers;
using System.Collections.Concurrent;
using System.IO.Compression;
using System.IO.Hashing;
using System.Text;
using System.Text.Json;

namespace Workbench.Debug;

public enum RecordKind : byte
{
    /// <summary>1フレームの処理が終わった時点のデータ。</summary>
    Frame = 1,
    /// <summary>同じ時点の画面。</summary>
    Screen = 2,
    /// <summary>エラーや終了の記録 (文章)。</summary>
    Event = 3,
    /// <summary>フレームの途中で落ちた、または止まった時のデータ。</summary>
    Fault = 4,
    /// <summary>値をまとめて縮めたもの。中に Frame と Fault が続く。</summary>
    Values = 5,
    /// <summary>画面の動画の一続き。</summary>
    Video = 6,
    /// <summary>画面を劣化なしでまとめたもの。試合が終わると、Video に作り直す。</summary>
    Screens = 7,
    /// <summary>画面の動画の一続き。グラフィックボードで作ったH.264。</summary>
    Movie = 8,
    /// <summary>MUGENが出した音の一続き (SoundClip)。音を値から鳴らせない、1.1b1 と IKEMEN の記録に入る。</summary>
    Sound = 9,
}

/// <summary>1件の値。Values のかたまりの中に、続けて入っている。</summary>
internal readonly record struct ValueHead(RecordKind Kind, bool IsKey, int GameTime, int Length)
{
    public const int Size = 10;
}

/// <summary>
/// 追記だけで作る記録ファイル。1件ごとに長さとCRCを持ち、途中で切れても手前までは読める。
/// 値も画面もフレームをまたいでまとめて縮める。画面を動画にするのは、試合の後 (RecordingConverter)。追いつかなければ Add が待つので、件数が欠けることはない。
/// </summary>
internal sealed class RecordingWriter : IDisposable
{
    /// <summary>01は、1件ずつ縮めていた頃 (1.8.2まで) のもの。中の1件の形は同じで、種類が増えた。</summary>
    public const string Magic = "MWREC002", OldMagic = "MWREC001";
    private const int QueueLimit = 128;
    /// <summary>1件ごとに書くとディスクが休まないので、この量か時間のどちらかまで、まとめておく。MUGENが落ちてもこのツールは動いているので、記録は欠けない。</summary>
    private const int ChunkBytes = 16 << 20, ChunkMs = 10_000;
    /// <summary>値をまとめるフレーム数。長いほど縮むが、読む時に戻す量も増える。</summary>
    private const int BlockFrames = 300;

    /// <param name="Frame">画面が、記録の何番目のフレームのものか。</param>
    private readonly record struct Raw(RecordKind Kind, bool IsKey, int GameTime, ArraySegment<byte> Data, int Frame = 0, ScreenImage? Image = null);

    private readonly FileStream _file;
    private readonly BlockingCollection<Task<Raw>> _queue = new(QueueLimit);
    private readonly Thread _thread;
    private volatile Exception? _error;
    private int _pending;
    // 以下は書くスレッドだけが使う。
    private readonly MemoryStream _chunk = new();
    private readonly List<ValueHead> _heads = [];
    private readonly MemoryStream _values = new();
    private readonly byte[] _buffer = new byte[1 << 16];
    private BrotliEncoder _brotli;
    private readonly MemoryStream _screens = new();
    private readonly List<int> _images = [];
    private BrotliEncoder _screenBrotli;
    private ScreenImage? _last;
    private long _written;

    public int PeakQueue { get; private set; }
    public int Pending => Volatile.Read(ref _pending);

    public RecordingWriter(string path)
    {
        _file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read, bufferSize: 0);
        _file.Write(Encoding.ASCII.GetBytes(Magic));
        _thread = new Thread(Loop) { Name = "RecordingWriter" };
        _thread.Start();
    }

    /// <param name="encode">Frame と Fault の中身は、書き終えると ArrayPool に返す。</param>
    /// <exception cref="IOException">書き込みに失敗していた場合。黙って欠けさせない。</exception>
    public void Add(RecordKind kind, bool isKey, int gameTime, Func<ArraySegment<byte>> encode) => Put(() => new(kind, isKey, gameTime, encode()));

    /// <param name="frame">記録の何番目のフレームか。</param>
    /// <exception cref="IOException">書き込みに失敗していた場合。</exception>
    public void AddScreen(int gameTime, int frame, ScreenImage image) => Put(() => new(RecordKind.Screens, true, gameTime, default, frame, image));

    private void Put(Func<Raw> make)
    {
        if (_error is { } e) throw new RecordingWriteException(e);
        PeakQueue = Math.Max(PeakQueue, _queue.Count);
        Interlocked.Increment(ref _pending);
        _queue.Add(Task.Run(make));
    }

    /// <summary>まとめておいた分を、すぐに書かせる。書き終えると Pending が0になる。</summary>
    public void Flush()
    {
        Interlocked.Increment(ref _pending);
        try { _queue.Add(Task.FromResult(default(Raw))); }
        catch (InvalidOperationException) { Interlocked.Decrement(ref _pending); } // もう閉じるところで、残りは全部書かれる
    }

    private void Loop()
    {
        _written = Environment.TickCount64;
        foreach (var task in _queue.GetConsumingEnumerable())
        {
            if (_error is not null) { Interlocked.Decrement(ref _pending); continue; } // 待っている側を止めないよう、取り出しだけ続ける
            try
            {
                Handle(task.GetAwaiter().GetResult());
                if (_chunk.Length >= ChunkBytes || Environment.TickCount64 - _written >= ChunkMs) WriteOut();
            }
            catch (Exception e) { _error = e; }
            finally { Interlocked.Decrement(ref _pending); }
        }
        try { if (_error is null) { CloseAll(); WriteOut(); } }
        catch (Exception e) { _error = e; }
        finally { _screenBrotli.Dispose(); _brotli.Dispose(); }
    }

    private void Handle(Raw r)
    {
        switch (r.Kind)
        {
            case 0:
                CloseAll();
                WriteOut();
                break;
            case RecordKind.Screens:
                AddImage(r.Image!, r.Frame);
                break;
            case RecordKind.Event:
                // 出来事は、それまでに終わったフレームの後に置く。
                CloseValues();
                Append(r.Kind, true, r.GameTime, r.Data.Count, Deflate(r.Data));
                break;
            case RecordKind.Sound:
                Append(r.Kind, true, r.GameTime, r.Data.Count, [.. r.Data]);
                break;
            default:
                AddValues(r);
                break;
        }
    }

    private void WriteOut()
    {
        _file.Write(_chunk.GetBuffer(), 0, (int)_chunk.Length);
        _chunk.SetLength(0);
        _written = Environment.TickCount64;
    }

    private void CloseAll()
    {
        CloseValues();
        CloseImages();
    }

    private void Append(RecordKind kind, bool isKey, int gameTime, int raw, byte[] data) => Append(_chunk, kind, isKey, gameTime, raw, data);

    internal static void Append(Stream output, RecordKind kind, bool isKey, int gameTime, int raw, byte[] data)
    {
        using var w = new BinaryWriter(output, Encoding.UTF8, leaveOpen: true);
        w.Write((byte)kind); w.Write(isKey); w.Write(gameTime); w.Write(raw); w.Write(data.Length);
        w.Write(Crc32.HashToUInt32(data));
        w.Write(data);
    }

    // ---- 値 ----

    private void AddValues(Raw r)
    {
        if (_heads.Count == 0) _brotli = new BrotliEncoder(5, 24);
        _heads.Add(new(r.Kind, r.IsKey, r.GameTime, r.Data.Count));
        Squeeze(ref _brotli, _values, r.Data, false);
        ArrayPool<byte>.Shared.Return(r.Data.Array!);
        if (_heads.Count >= BlockFrames) CloseValues();
    }

    private void Squeeze(ref BrotliEncoder brotli, MemoryStream output, ReadOnlySpan<byte> data, bool isLast)
    {
        while (true)
        {
            var result = brotli.Compress(data, _buffer, out var read, out var written, isLast);
            output.Write(_buffer, 0, written);
            data = data[read..];
            if (result == OperationStatus.InvalidData) throw new InvalidOperationException("brotli");
            if (result == OperationStatus.Done && data.IsEmpty) return;
        }
    }

    /// <summary>件数、それぞれの見出し、まとめて縮めた中身。見出しだけなら、戻さずに読める。</summary>
    private void CloseValues()
    {
        if (_heads.Count == 0) return;
        Squeeze(ref _brotli, _values, [], true);
        _brotli.Dispose();
        var output = new MemoryStream();
        using (var w = new BinaryWriter(output, Encoding.UTF8, leaveOpen: true))
        {
            w.Write(_heads.Count);
            foreach (var h in _heads) { w.Write((byte)h.Kind); w.Write(h.IsKey); w.Write(h.GameTime); w.Write(h.Length); }
        }
        _values.WriteTo(output);
        Append(RecordKind.Values, true, _heads[0].GameTime, _heads.Sum(h => h.Length), output.ToArray());
        _heads.Clear();
        _values.SetLength(0);
    }

    // ---- 画面 ----

    private void AddImage(ScreenImage image, int frame)
    {
        if (_images.Count == ScreenClip.MaxFrames || _last is { } last && (last.Width, last.Height) != (image.Width, image.Height)) CloseImages();
        if (_images.Count == 0) _screenBrotli = new BrotliEncoder(2, 24);
        Squeeze(ref _screenBrotli, _screens, _last is null ? image.Pixels : Delta.Xor(image.Pixels, _last.Pixels), false);
        _images.Add(frame);
        _last = image;
    }

    private void CloseImages()
    {
        if (_last is not { } last) return;
        Squeeze(ref _screenBrotli, _screens, [], true);
        _screenBrotli.Dispose();
        var data = ScreenClip.ToBytes(last.Width, last.Height, _images, _screens);
        Append(RecordKind.Screens, true, 0, data.Length, data);
        _images.Clear();
        _screens.SetLength(0);
        _last = null;
    }

    private static byte[] Deflate(ReadOnlySpan<byte> raw)
    {
        var output = new MemoryStream();
        using (var z = new DeflateStream(output, CompressionLevel.Fastest, true)) z.Write(raw);
        return output.ToArray();
    }

    public void Dispose()
    {
        _queue.CompleteAdding();
        _thread.Join();
        var error = _error;
        try { _file.Flush(true); } catch (IOException e) { error ??= e; }
        _file.Dispose();
        if (error is not null) throw new RecordingWriteException(error);
    }
}

public enum EventKind { EngineExited = 1, RecordingStopped = 2, Fault = 3, ErrorDialog = 4, Freeze = 5 }

/// <summary>試合中の出来事。文にせず種類と値で残し、表示する時に選ばれた言語の文にする。</summary>
/// <param name="Text">MUGENが出した文面そのまま。</param>
public sealed record RecordedEvent(EventKind Kind, uint? ExitCode = null, FaultInfo? Fault = null, string? Text = null);
