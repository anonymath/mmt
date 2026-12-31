using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using Workbench.Formats;

namespace Workbench.App.Sprites;

/// <summary>今のアニメを、動くGIFにする。</summary>
internal static class GifExport
{
    public static void Show(VisualContext visual, FrameworkElement owner)
    {
        if (visual.Anims is not { Current: { Frames.Count: > 0 } action }) return;
        var scale = Ui.Id(new ComboBox { ItemsSource = new[] { "1", "2", "3", "4" }, SelectedIndex = 0 }, "GifScale");
        var back = Ui.Combo("GifBack", ["Gif_Clear", "Gif_Colored"], 0);
        var boxes = Ui.Check("Gif_Boxes", false, _ => { });
        var loop = Ui.Check("Gif_Loop", true, _ => { });
        Ui.Dialog("Air_Gif", Ui.Stack(Ui.Field("Gif_Scale", scale), Ui.Field("Gif_Back", back), boxes, loop), "Gif_Save", () =>
        {
            var dialog = new SaveFileDialog { Filter = "GIF|*.gif", FileName = $"{visual.Character!.Title}_{action.Number}" };
            if (dialog.ShowDialog() != true) return false;
            try
            {
                var bytes = Make(visual, action, scale.SelectedIndex + 1, back.SelectedIndex == 0 ? null : visual.Look.Back, boxes.IsChecked == true, loop.IsChecked == true);
                SafeFile.Write(dialog.FileName, f => f.Write(bytes), null);
                return true;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { VisualContext.Say("Code_SaveFailed", dialog.FileName, e.Message); return false; }
        }, 380, 260, owner).ShowDialog();
    }

    public static byte[] Make(VisualContext visual, AirAction action, int scale, Color? back, bool withBoxes, bool isLooped)
    {
        var frames = action.Frames.Where(f => f.Element.Time != 0).ToList();
        if (frames.Count == 0) frames = [.. action.Frames.Take(1)];
        // すべてのコマが入る大きさ。
        var area = Rect.Empty;
        foreach (var f in frames)
        {
            if (visual.LayerOf(f.Element, withBlend: false) is { } l)
                area.Union(new Rect(l.X + (l.FlipX ? l.AxisX - l.Picture.PixelWidth + 1 : -l.AxisX), l.Y + (l.FlipY ? l.AxisY - l.Picture.PixelHeight + 1 : -l.AxisY), l.Picture.PixelWidth, l.Picture.PixelHeight));
            if (withBoxes) foreach (var b in f.Attack.Concat(f.Hurt)) area.Union(new Rect(b.Left, b.Top, b.Right - b.Left + 1, b.Bottom - b.Top + 1));
        }
        if (area.IsEmpty) area = new(0, 0, 1, 1);
        var (w, h) = ((int)area.Width, (int)area.Height);
        List<LoadedPicture> pictures = [];
        foreach (var f in frames)
        {
            var bgra = new byte[w * h * 4];
            if (back is { } c) for (var i = 0; i < bgra.Length; i += 4) (bgra[i], bgra[i + 1], bgra[i + 2], bgra[i + 3]) = (c.B, c.G, c.R, 255);
            if (visual.LayerOf(f.Element, withBlend: back is not null) is { } l) Draw(bgra, w, h, l, area);
            if (withBoxes)
            {
                foreach (var b in f.Hurt) Frame(bgra, w, h, b, area, (0xff, 0xa8, 0x6b));
                foreach (var b in f.Attack) Frame(bgra, w, h, b, area, (0x6b, 0x6b, 0xff));
            }
            pictures.Add(new(w, h, [], null, bgra));
        }
        var palette = ImageFiles.Reduce(pictures)!;
        using var file = new MemoryStream();
        var gif = new GifWriter(file, w * scale, h * scale, palette, isLooped);
        var (owed, isEndless) = (0.0, false);
        for (var i = 0; i < frames.Count && !isEndless; i++)
        {
            // GIFの時間は100分の1秒きざみなので、余りを次のコマへ回す。
            isEndless = frames[i].Element.Time < 0;
            owed += (isEndless ? 60 : frames[i].Element.Time) * 100 / 60.0;
            // 2未満は、見るソフトによっては遅くされてしまう。
            var delay = Math.Max(2, (int)Math.Round(owed));
            owed -= delay;
            var small = ImageFiles.Fit(pictures[i].Colors!, palette);
            var large = small;
            if (scale > 1)
            {
                large = new byte[w * scale * h * scale];
                for (var y = 0; y < h * scale; y++) for (var x = 0; x < w * scale; x++) large[y * w * scale + x] = small[y / scale * w + x / scale];
            }
            gif.Add(large, Math.Min(delay, 65535));
        }
        gif.End();
        return file.ToArray();
    }

    private static void Draw(byte[] bgra, int w, int h, StageLayer l, Rect area)
    {
        var (pw, ph) = (l.Picture.PixelWidth, l.Picture.PixelHeight);
        var from = new byte[pw * ph * 4];
        new FormatConvertedBitmap(l.Picture, PixelFormats.Bgra32, null, 0).CopyPixels(from, pw * 4, 0);
        for (var y = 0; y < ph; y++)
            for (var x = 0; x < pw; x++)
            {
                if (from[(y * pw + x) * 4 + 3] == 0) continue;
                var tx = (int)(l.X - area.X) + (l.FlipX ? l.AxisX - x : x - l.AxisX);
                var ty = (int)(l.Y - area.Y) + (l.FlipY ? l.AxisY - y : y - l.AxisY);
                if (tx >= 0 && ty >= 0 && tx < w && ty < h) from.AsSpan((y * pw + x) * 4, 4).CopyTo(bgra.AsSpan((ty * w + tx) * 4));
            }
    }

    private static void Frame(byte[] bgra, int w, int h, AirBox b, Rect area, (byte B, byte G, byte R) color)
    {
        void Put(int x, int y)
        {
            (x, y) = (x - (int)area.X, y - (int)area.Y);
            if (x >= 0 && y >= 0 && x < w && y < h) (bgra[(y * w + x) * 4], bgra[(y * w + x) * 4 + 1], bgra[(y * w + x) * 4 + 2], bgra[(y * w + x) * 4 + 3]) = (color.B, color.G, color.R, 255);
        }
        for (var x = b.Left; x <= b.Right; x++) { Put(x, b.Top); Put(x, b.Bottom); }
        for (var y = b.Top; y <= b.Bottom; y++) { Put(b.Left, y); Put(b.Right, y); }
    }
}

/// <summary>GIF89a。0番の色を透明にする。</summary>
internal sealed class GifWriter
{
    private readonly Stream _file;
    private readonly int _width, _height;

    public GifWriter(Stream file, int width, int height, SpritePalette palette, bool isLooped)
    {
        (_file, _width, _height) = (file, width, height);
        file.Write("GIF89a"u8);
        Word(width);
        Word(height);
        file.Write([0xF7, 0, 0]);
        file.Write(palette.Rgb);
        if (isLooped) file.Write([0x21, 0xFF, 11, .. "NETSCAPE2.0"u8, 3, 1, 0, 0, 0]);
    }

    private void Word(int value) => Word(_file, value);
    private static void Word(Stream file, int value) => file.Write([(byte)value, (byte)(value >> 8)]);

    /// <param name="delay">100分の1秒。</param>
    public void Add(byte[] pixels, int delay)
    {
        // 見せ終えたら消す。前のコマが透けて残らないようにする。
        _file.Write([0x21, 0xF9, 4, 2 << 2 | 1]);
        Word(delay);
        _file.Write([0, 0, 0x2C, 0, 0, 0, 0]);
        Word(_width);
        Word(_height);
        _file.Write([0, 8]);
        Pack(_file, pixels);
        _file.WriteByte(0);
    }

    /// <summary>前のコマの上に重ねる1コマ。0番の所は、前のコマが残る。</summary>
    public static void Add(Stream file, byte[] pixels, int delay, Int32Rect box, SpritePalette palette)
    {
        file.Write([0x21, 0xF9, 4, 1 << 2 | 1]);
        Word(file, delay);
        file.Write([0, 0, 0x2C]);
        foreach (var v in new[] { box.X, box.Y, box.Width, box.Height }) Word(file, v);
        file.WriteByte(0x87); // このコマだけの256色
        file.Write(palette.Rgb);
        file.WriteByte(8);
        Pack(file, pixels);
        file.WriteByte(0);
    }

    public void End() => _file.WriteByte(0x3B);

    private static void Pack(Stream file, byte[] pixels)
    {
        const int Clear = 256, Stop = 257;
        var block = new byte[256];
        var (count, bits, held, size, next) = (0, 0, 0, 9, 258);
        var known = new Dictionary<int, int>();
        void Byte(int b)
        {
            block[++count] = (byte)b;
            if (count == 255) Flush();
        }
        void Flush()
        {
            if (count == 0) return;
            block[0] = (byte)count;
            file.Write(block, 0, count + 1);
            count = 0;
        }
        void Code(int code)
        {
            held |= code << bits;
            for (bits += size; bits >= 8; bits -= 8, held >>= 8) Byte(held & 255);
        }
        Code(Clear);
        var now = (int)pixels[0];
        for (var i = 1; i < pixels.Length; i++)
        {
            var key = now << 8 | pixels[i];
            if (known.TryGetValue(key, out var longer)) { now = longer; continue; }
            Code(now);
            now = pixels[i];
            if (next == 4096) { Code(Clear); known.Clear(); (size, next) = (9, 258); }
            else
            {
                known[key] = next;
                if (next++ == 1 << size) size++;
            }
        }
        Code(now);
        Code(Stop);
        if (bits > 0) Byte(held & 255);
        Flush();
    }
}
