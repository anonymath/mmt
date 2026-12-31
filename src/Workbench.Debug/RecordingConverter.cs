using System.IO.Hashing;
using System.Runtime.InteropServices;
using System.Text;

namespace Workbench.Debug;

/// <summary>試合の間に劣化なしで残した画面を、動画に作り直す。試合中にはできない、時間のかかる縮め方を使う。</summary>
public static class RecordingConverter
{
    private readonly record struct Item(long At, int Length, RecordKind Kind);

    /// <summary>途中のファイル (Partial) と、できあがって置き換えを待つファイル。途中で止められた時は、次に最初から作り直す。</summary>
    internal const string Partial = ".tmp", Ready = ".done";

    /// <summary>作り終えていて、元の記録と置き換えるだけになっている。</summary>
    public static bool IsReady(string path) => File.Exists(path + Ready);
    public static long ReadyBytes(string path) => new FileInfo(path + Ready) is { Exists: true } file ? file.Length : 0;

    /// <summary>このパソコンで使える、動画を作るハードウェアの名前。なければ null。初めて調べる時は少しかかる。</summary>
    public static string? HardwareName => HardwareClip.EncoderName;

    /// <param name="useHardware">使えるハードウェアがあれば、それで作る。受け付けなかった所は、CPUで作り直す。</param>
    /// <param name="progress">終わった割合 (0〜1)。別のスレッドから呼ばれる。</param>
    /// <param name="replace">偽なら、作るだけで、元の記録と置き換えない。もう一度、真で呼ぶと置き換える。</param>
    /// <returns>作り直したら真。まだ書いている途中、再生中で置き換えられない、または止めた時は偽。もう一度呼べば続きをする。</returns>
    /// <exception cref="IOException">読み書きできない。元の記録はそのまま残る。</exception>
    /// <exception cref="DllNotFoundException">部品がない。元の記録はそのまま残る。</exception>
    public static bool Convert(string path, Action<double> progress, CancellationToken stop, bool useHardware = false, bool replace = true)
    {
        var (made, ready) = (path + Partial, path + Ready);
        try
        {
            if (!File.Exists(ready))
            {
                using (var source = OpenDone(path))
                {
                    if (source is null) return false;
                    using var output = new FileStream(made, FileMode.Create, FileAccess.Write, FileShare.Delete);
                    if (!Convert(source, output, progress, stop, useHardware && HardwareName is not null)) return false;
                    output.Flush(true);
                }
                File.Move(made, ready);
            }
            if (!replace) return true;
            if (!File.Exists(path)) { File.Delete(ready); return false; } // 作る間に消された
            try { File.Move(ready, path, true); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
            if (RecordingInfo.Load(path) is { } info) (info with { IsRaw = false }).Save(path);
            return true;
        }
        finally { try { File.Delete(made); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } }
    }

    /// <summary>書いている側がまだ閉じていなければ null。</summary>
    private static FileStream? OpenDone(string path)
    {
        try { return new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete); }
        catch (IOException) { return null; }
    }

    private static bool Convert(FileStream source, FileStream output, Action<double> progress, CancellationToken stop, bool useHardware)
    {
        var magic = new byte[8];
        source.ReadExactly(magic);
        if (Encoding.ASCII.GetString(magic) != RecordingWriter.Magic) return false;
        output.Write(magic);
        // 画面のほかは、そのまま写す。画面は、どのフレームのものかを自分で持っているので、後ろにまとめてよい。
        var groups = new List<List<Item>>();
        var (head, length, size, count, all) = (new byte[18], source.Length, (0, 0), 0, 0L);
        for (long at = 8; at + 18 <= length;)
        {
            source.Position = at;
            source.ReadExactly(head);
            var item = new Item(at, 18 + BitConverter.ToInt32(head, 10), (RecordKind)head[0]);
            if (item.Length < 18 || at + item.Length > length) break; // 書きかけの1件
            if (item.Kind == RecordKind.Screens)
            {
                var shape = new byte[8];
                source.ReadExactly(shape);
                var (own, more) = (ScreenClip.SizeOf(shape), Math.Clamp(BitConverter.ToInt32(shape, 4), 1, ScreenClip.MaxFrames));
                if (groups.Count == 0 || own != size || count + more > Av1Encoder.ClipFrames) { groups.Add([]); count = 0; }
                groups[^1].Add(item);
                (size, count, all) = (own, count + more, all + more);
            }
            else output.Write(Read(source, item));
            at += item.Length;
        }

        var (next, done, shown, error) = (-1, 0, -1, (Exception?)null);
        void Step()
        {
            var now = Math.Min(100, Interlocked.Increment(ref done) * 100L / all);
            if (Interlocked.Exchange(ref shown, (int)now) != now) progress(now / 100.0);
        }
        // CPUでは、1つで約200 MBのメモリーを使うので、6つまで。ハードウェアで同時に作れる数には、3つまでのものがある。
        var workers = Enumerable.Range(0, Math.Clamp(Environment.ProcessorCount / 2, 1, useHardware ? 3 : 6)).Select(_ => new Thread(() =>
        {
            try
            {
                while (error is null && !stop.IsCancellationRequested && Interlocked.Increment(ref next) is var i && i < groups.Count)
                {
                    List<byte[]> items;
                    lock (source) items = groups[i].ConvertAll(g => Read(source, g));
                    var video = ToVideo(items, Step, stop, useHardware);
                    if (stop.IsCancellationRequested) return;
                    lock (output)
                    {
                        // 壊れていて作り直せないものは、元のまま残す。
                        if (video is not null) output.Write(video); else foreach (var item in items) output.Write(item);
                    }
                }
            }
            catch (Exception e) { error = e; }
        }) { Name = "RecordingConverter", IsBackground = true, Priority = ThreadPriority.Lowest }).ToList();
        workers.ForEach(w => w.Start());
        workers.ForEach(w => w.Join());
        if (error is not null) throw error is IOException or DllNotFoundException ? error : new IOException(error.Message, error);
        return !stop.IsCancellationRequested;
    }

    private static byte[] Read(FileStream source, Item item)
    {
        var data = new byte[item.Length];
        source.Position = item.At;
        source.ReadExactly(data);
        return data;
    }

    /// <returns>1件分。壊れている、または小さすぎて動画にできなければ null。</returns>
    private static byte[]? ToVideo(List<byte[]> items, Action step, CancellationToken stop, bool useHardware)
    {
        try
        {
            if (items.Any(i => Crc32.HashToUInt32(i.AsSpan(18)) != BitConverter.ToUInt32(i, 14))) return null;
            var clips = items.ConvertAll(i => i[18..]);
            var (width, height) = ScreenClip.SizeOf(clips[0]);
            var frames = clips.SelectMany(ScreenClip.FramesOf).ToArray();
            if (!Av1Encoder.Fits(width, height)) return null;
            if (useHardware && ToMovie(width, height, frames, clips, step, stop) is { } movie) return movie;
            if (stop.IsCancellationRequested || Av1Encoder.Encode(width, height, frames.Length, clips.SelectMany(ScreenClip.Images).Select(i => { step(); return i; }), stop) is not { } packets) return null;
            var data = new VideoClip(width, height, frames, packets).ToBytes();
            return ToItem(RecordKind.Video, data);
        }
        catch (Exception e) when (e is InvalidDataException or InvalidOperationException) { return null; }
    }

    private static byte[] ToItem(RecordKind kind, byte[] data)
    {
        var output = new MemoryStream();
        RecordingWriter.Append(output, kind, true, 0, data.Length, data);
        return output.ToArray();
    }

    /// <returns>ハードウェアでは作れなければ null。</returns>
    private static byte[]? ToMovie(int width, int height, int[] frames, List<byte[]> clips, Action step, CancellationToken stop)
    {
        try
        {
            if (HardwareClip.Encode(width, height, frames, clips.SelectMany(ScreenClip.Images), stop) is not { } made) return null;
            // 元の画面を捨てる前に、全部の枚数が戻ることを確かめる。ドライバーによる違いを、ここで見つける。
            foreach (var _ in made.Images()) { if (stop.IsCancellationRequested) return null; step(); }
            return ToItem(RecordKind.Movie, made.ToBytes());
        }
        catch (Exception e) when (e is COMException or InvalidCastException or InvalidDataException or DllNotFoundException or EntryPointNotFoundException or ArgumentException) { return null; }
    }
}
