using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using Workbench.App.Sprites;
using Workbench.Debug;

namespace Workbench.App;

/// <param name="Percent">元の画面に対する大きさ。50、100、200。</param>
/// <param name="Rate">1秒のコマ数。0なら全部のコマを、GIFの一番速い毎秒50コマで。</param>
/// <param name="IsRaw">AVIを圧縮しない。</param>
public sealed record MovieOptions(bool IsGif, int Percent, int Rate = 60, bool IsRaw = false);

/// <summary>記録の画面を、ほかのソフトで見られるファイルにする。</summary>
public static class MovieExport
{
    /// <param name="range">書き出すフレーム (両端を含む)。null なら全部。</param>
    public static void Show(bool isGif, string path, (int From, int To)? range, Func<string, SceneFiles> files, FrameworkElement owner)
    {
        int count;
        try { using var recording = new Recording(path); count = recording.Frames.Count; }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            App.ShowProblem(new Message("Replay_OpenFailed", e is InvalidDataException ? path : e.Message));
            return;
        }
        var (from, to) = range is { } r ? (Math.Clamp(r.From, 0, count - 1), Math.Clamp(r.To, 0, count - 1)) : (0, count - 1);
        int[] percents = [100, 50, 200], rates = [30, 50, 15, 0];
        var (percent, rate, isRaw) = (100, 30, false);
        var part = Ui.Plain("MoviePart");
        part.Text = Loc.Current.Format("Movie_Part", from + 1, to + 1, to - from + 1, (to - from + 1) / 60.0);
        var size = Ui.Id(new ComboBox { ItemsSource = percents.Select(p => $"{p}%"), SelectedIndex = 0, Margin = Ui.Gap }, "MovieSize");
        size.SelectionChanged += (_, _) => percent = percents[size.SelectedIndex];
        var body = Ui.Stack(part, Ui.Field("Movie_Size", size), isGif
            ? Ui.Field("Movie_Speed", Ui.Combo("MovieSpeed", ["Movie_Speed30", "Movie_Speed50", "Movie_Speed15", "Movie_SpeedAll"], 0, i => rate = rates[i]))
            : Ui.Field("Movie_Kind", Ui.Combo("MovieKind", ["Movie_Small", "Movie_Raw"], 0, i => isRaw = i == 1)));
        var about = Ui.Text(isGif ? "Movie_GifAbout" : "Movie_AviAbout");
        about.TextWrapping = TextWrapping.Wrap;
        body.Children.Add(about);
        string? target = null;
        var window = Ui.Dialog(isGif ? "Movie_GifTitle" : "Movie_AviTitle", body, "Movie_Save", () =>
        {
            var dialog = new SaveFileDialog { Filter = isGif ? "GIF|*.gif" : "AVI|*.avi", FileName = Path.GetFileNameWithoutExtension(path) + (range is null ? "" : $"_{from + 1}-{to + 1}") };
            if (dialog.ShowDialog() != true) return false;
            target = dialog.FileName;
            return true;
        }, 480, 0, owner, "Settings_Cancel");
        window.Height = double.NaN;
        window.SizeToContent = SizeToContent.Height;
        window.ShowDialog();
        if (target is not null) Run(path, from, to, files, target, isGif ? new(true, percent, rate) : new(false, percent, IsRaw: isRaw), owner);
    }

    private static void Run(string path, int from, int to, Func<string, SceneFiles> files, string target, MovieOptions options, FrameworkElement owner)
    {
        using var stop = new CancellationTokenSource();
        var (text, bar) = (Ui.Plain("MovieWorking"), new ProgressBar { Maximum = 1, Height = 8, Foreground = AppColors.Brush("Go"), Background = AppColors.Brush("Back"), BorderBrush = AppColors.Brush("Line") });
        var window = Ui.Dialog("Movie_WorkTitle", Ui.Stack(text, bar), null, null, 380, 0, owner, "Settings_Cancel");
        window.Height = double.NaN;
        window.SizeToContent = SizeToContent.Height;
        var progress = new Progress<double>(done => (text.Text, bar.Value) = (Loc.Current.Format("Movie_Working", done), done));
        Message? problem = null;
        var isDone = false;
        window.Closing += (_, e) =>
        {
            // 書きかけを片付け終わってから閉じる。
            if (!isDone) { stop.Cancel(); e.Cancel = true; }
        };
        window.Loaded += async (_, _) =>
        {
            try { await Task.Run(() => Save(path, from, to, files, target, options, ((IProgress<double>)progress).Report, stop.Token)); }
            catch (OperationCanceledException) { }
            catch (Exception e) when (e is InvalidDataException) { problem = new("Movie_NoPicture"); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or COMException) { problem = new("Code_SaveFailed", target, e.Message); }
            finally { isDone = true; window.Close(); }
        };
        window.ShowDialog();
        if (problem is not null) App.ShowProblem(problem);
    }

    /// <summary>途中でやめるか失敗したら、何も残さず、元からあったファイルも変えない。</summary>
    /// <returns>できたファイル。大きなAVIは、いくつかに分かれる。</returns>
    /// <exception cref="InvalidDataException">画面が1枚もない。</exception>
    public static List<string> Save(string path, int from, int to, Func<string, SceneFiles> files, string target, MovieOptions options, Action<double> progress, CancellationToken stop)
    {
        List<string> made = [];
        try
        {
            using var recording = new Recording(path);
            var scene = recording.HasScreens ? null : files(recording.EngineFolder);
            // 何番目の絵を、いつまで見せるか。GIFの時間は100分の1秒きざみなので、始まりからの合計を丸めて、ずれをためない。
            var rate = options.Rate == 0 ? 60 : options.Rate;
            var count = Math.Max(1, (int)Math.Ceiling((to - from + 1) * rate / 60.0));
            int DelayOf(int i) => options.Rate == 0 ? 2 : (int)Math.Round((i + 1) * 100.0 / rate) - (int)Math.Round(i * 100.0 / rate);

            // 読むのは順番に、縮めるのは同時に。
            IEnumerable<(int Index, Picture Now, Picture? Before)> Pictures()
            {
                Picture? before = null;
                ScreenImage? last = null;
                for (var i = 0; i < count; i++)
                {
                    stop.ThrowIfCancellationRequested();
                    var frame = from + (int)(i * 60L / rate);
                    last = (scene is null ? recording.ReadScreen(frame) : recording.ReadScene(frame, scene)) ?? last;
                    if (last is null) continue;
                    var now = Picture.Of(last, options.Percent, before);
                    yield return (i, now, before);
                    before = now;
                }
            }
            string Part()
            {
                made.Add(target + $".{made.Count}.mwtmp");
                return made[^1];
            }
            var any = false;
            if (options.IsGif)
            {
                using var file = new FileStream(Part(), FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16);
                GifWriter? gif = null;
                foreach (var (index, picture, bytes) in Together(Pictures(), p => GifFrame(p.Now, p.Before, DelayOf(p.Index)), stop))
                {
                    gif ??= new GifWriter(file, picture.Width, picture.Height, Formats.SpritePalette.Black, true);
                    file.Write(bytes);
                    any = true;
                    progress((index + 1.0) / count);
                }
                gif?.End();
                file.Flush(true);
            }
            else
            {
                AviWriter? avi = null;
                try
                {
                    foreach (var (index, picture, bytes) in Together(Pictures(), p => options.IsRaw ? p.Now.ToRgb() : p.Now.ToJpeg(), stop))
                    {
                        if (avi is not null && !avi.Fits(bytes.Length)) { avi.Dispose(); avi = null; }
                        avi ??= new AviWriter(Part(), picture.Width, picture.Height, options.IsRaw);
                        avi.Add(bytes);
                        any = true;
                        progress((index + 1.0) / count);
                    }
                }
                finally { avi?.Dispose(); }
            }
            if (!any) throw new InvalidDataException();
            List<string> done = [];
            foreach (var part in made)
            {
                // 2つ目からの名前は確かめてもらっていないので、あるものには重ねない。
                var name = target;
                for (var n = done.Count + 1; done.Count > 0 && (File.Exists(name) || done.Contains(name)); n++) name = Path.Combine(Path.GetDirectoryName(target)!, $"{Path.GetFileNameWithoutExtension(target)}_{n}{Path.GetExtension(target)}");
                File.Move(part, name, overwrite: done.Count == 0);
                done.Add(name);
            }
            return done;
        }
        finally
        {
            foreach (var part in made)
                try { File.Delete(part); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }

    /// <summary>順番を守って、いくつか同時に縮める。先に進みすぎてメモリーを使わない。</summary>
    private static IEnumerable<(int Index, Picture Picture, byte[] Bytes)> Together(IEnumerable<(int Index, Picture Now, Picture? Before)> pictures, Func<(int Index, Picture Now, Picture? Before), byte[]> make, CancellationToken stop)
    {
        var most = Math.Clamp(Environment.ProcessorCount / 2, 1, 8);
        var waiting = new Queue<(int, Picture, Task<byte[]>)>();
        foreach (var one in pictures)
        {
            waiting.Enqueue((one.Index, one.Now, Task.Run(() => make(one), stop)));
            if (waiting.Count >= most) yield return Next();
        }
        while (waiting.Count > 0) yield return Next();

        (int, Picture, byte[]) Next()
        {
            var (index, picture, task) = waiting.Dequeue();
            return (index, picture, task.GetAwaiter().GetResult());
        }
    }

    /// <summary>前の絵から変わった所だけの1コマ。変わった所が255色までなら、色は変わらない。</summary>
    private static byte[] GifFrame(Picture now, Picture? before, int delay)
    {
        var (w, h) = (now.Width, now.Height);
        var (left, top, right, bottom) = (0, 0, w - 1, h - 1);
        if (before is not null)
        {
            (left, top, right, bottom) = (w, h, -1, -1);
            for (var y = 0; y < h; y++)
                for (var x = 0; x < w; x++)
                    if (now.Pixels[y * w + x] != before.Pixels[y * w + x]) (left, top, right, bottom) = (Math.Min(left, x), Math.Min(top, y), Math.Max(right, x), Math.Max(bottom, y));
            // 何も変わらなくても、時間を進めるために1点だけ置く。
            if (right < 0) (left, top, right, bottom) = (0, 0, 0, 0);
        }
        var (wide, tall) = (right - left + 1, bottom - top + 1);
        var bgra = new byte[wide * tall * 4];
        for (var y = 0; y < tall; y++)
            for (var x = 0; x < wide; x++)
            {
                var from = (y + top) * w + x + left;
                if (before is not null && now.Pixels[from] == before.Pixels[from]) continue;
                var (r, g, b) = Picture.Rgb(now.Pixels[from]);
                var at = (y * wide + x) * 4;
                (bgra[at], bgra[at + 1], bgra[at + 2], bgra[at + 3]) = (b, g, r, 255);
            }
        var palette = ImageFiles.Reduce([new LoadedPicture(wide, tall, [], null, bgra)])!;
        var output = new MemoryStream();
        GifWriter.Add(output, ImageFiles.Fit(bgra, palette), delay, new(left, top, wide, tall), palette);
        return output.ToArray();
    }

    /// <summary>1ピクセル16ビット (RGB565) の絵。行の余りはない。</summary>
    private sealed record Picture(int Width, int Height, ushort[] Pixels)
    {
        /// <param name="first">途中で画面の大きさが変わっても、最初の絵の大きさにそろえる。</param>
        public static Picture Of(ScreenImage image, int percent, Picture? first)
        {
            var (w, h) = first is null ? (Math.Max(1, image.Width * percent / 100), Math.Max(1, image.Height * percent / 100)) : (first.Width, first.Height);
            var pixels = new ushort[w * h];
            var from = MemoryMarshal.Cast<byte, ushort>(image.Pixels);
            var stride = (image.Width * 2 + 3) / 4 * 2;
            for (var y = 0; y < h && y * 100 / percent < image.Height; y++)
                for (var x = 0; x < w && x * 100 / percent < image.Width; x++) pixels[y * w + x] = from[y * 100 / percent * stride + x * 100 / percent];
            return new(w, h, pixels);
        }

        public static (byte R, byte G, byte B) Rgb(ushort c) => ((byte)(c >> 8 & 0xF8 | c >> 13), (byte)(c >> 3 & 0xFC | c >> 9 & 3), (byte)(c << 3 & 0xF8 | c >> 2 & 7));

        /// <summary>下の行から、青緑赤の順。行は4の倍数にそろえる。</summary>
        public byte[] ToRgb()
        {
            var stride = (Width * 3 + 3) / 4 * 4;
            var data = new byte[stride * Height];
            for (var y = 0; y < Height; y++)
                for (var x = 0; x < Width; x++)
                {
                    var at = (Height - 1 - y) * stride + x * 3;
                    (data[at + 2], data[at + 1], data[at]) = Rgb(Pixels[y * Width + x]);
                }
            return data;
        }

        public byte[] ToJpeg()
        {
            var encoder = new JpegBitmapEncoder { QualityLevel = 92 };
            encoder.Frames.Add(BitmapFrame.Create(BitmapSource.Create(Width, Height, 96, 96, PixelFormats.Bgr565, null, Pixels, Width * 2)));
            var output = new MemoryStream();
            encoder.Save(output);
            return output.ToArray();
        }
    }
}

/// <summary>音のないAVI。閉じる時に、枚数と大きさを書き直す。</summary>
internal sealed class AviWriter : IDisposable
{
    /// <summary>これより大きいと読めないソフトがある。</summary>
    private static long Most = 1_900_000_000;
    private readonly FileStream _file;
    private readonly BinaryWriter _to;
    private readonly bool _isRaw;
    private readonly List<(int At, int Size)> _index = [];
    private int _largest;

    public AviWriter(string path, int width, int height, bool isRaw)
    {
        _isRaw = isRaw;
        _file = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16);
        _to = new BinaryWriter(_file);
        Name("RIFF"); _to.Write(0); Name("AVI ");
        Name("LIST"); _to.Write(192); Name("hdrl");
        Name("avih"); _to.Write(56);
        foreach (var v in new[] { 1_000_000 / 60, 0, 0, 0x10 /* 索引がある */, 0, 0, 1, 0, width, height, 0, 0, 0, 0 }) _to.Write(v);
        Name("LIST"); _to.Write(116); Name("strl");
        Name("strh"); _to.Write(56); Name("vids"); Name(isRaw ? "DIB " : "MJPG");
        foreach (var v in new[] { 0, 0, 0, 1, 60, 0, 0, 0, -1, 0 }) _to.Write(v);
        _to.Write((short)0); _to.Write((short)0); _to.Write((short)width); _to.Write((short)height);
        Name("strf"); _to.Write(40);
        _to.Write(40); _to.Write(width); _to.Write(height); _to.Write((short)1); _to.Write((short)24);
        if (isRaw) _to.Write(0); else Name("MJPG");
        _to.Write((width * 3 + 3) / 4 * 4 * height);
        for (var i = 0; i < 4; i++) _to.Write(0);
        Name("LIST"); _to.Write(0); Name("movi");
    }

    private void Name(string four) => _to.Write(System.Text.Encoding.ASCII.GetBytes(four));

    /// <summary>後ろに付く索引の分も数える。</summary>
    public bool Fits(int more) => _file.Position + more + (_index.Count + 2) * 16L < Most;

    public void Add(byte[] frame)
    {
        _index.Add(((int)_file.Position - Movie, frame.Length));
        Name(_isRaw ? "00db" : "00dc"); _to.Write(frame.Length); _to.Write(frame);
        if (frame.Length % 2 == 1) _to.Write((byte)0);
        _largest = Math.Max(_largest, frame.Length);
    }

    /// <summary>「movi」の文字の場所。索引は、ここから数える。</summary>
    private const int Movie = 12 + 8 + 192 + 8;

    public void Dispose()
    {
        try
        {
            var end = (int)_file.Position;
            Name("idx1"); _to.Write(_index.Count * 16);
            foreach (var (at, size) in _index) { Name(_isRaw ? "00db" : "00dc"); _to.Write(0x10 /* 単独で戻せる */); _to.Write(at); _to.Write(size); }
            foreach (var (at, value) in new[] { (4, (int)_file.Position - 8), (36, _largest * 60), (48, _index.Count), (60, _largest), (140, _index.Count), (144, _largest), (Movie - 4, end - Movie) })
            {
                _to.Flush();
                _file.Position = at;
                _to.Write(value);
            }
            _to.Flush();
            _file.Flush(true);
        }
        finally { _file.Dispose(); }
    }
}
