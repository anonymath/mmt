using System.Runtime.CompilerServices;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Workbench.Formats;

namespace Workbench.App.Sprites;

/// <summary>絵を、画面に出せる形にする。</summary>
public static class Pictures
{
    private sealed class Entry
    {
        public SpritePalette? Colors;
        public WeakReference<BitmapSource>? Picture;
    }

    private static readonly ConditionalWeakTable<SpriteImage, Entry> Made = [];

    /// <summary>0番は透ける。壊れた絵は null。フルカラーの絵は、自分の色で出す。</summary>
    public static BitmapSource? Of(SpriteImage image, SpritePalette colors)
    {
        if (image.IsBroken && image.Png is null) return null;
        if (image.IsTrueColor) colors = SpritePalette.Black;
        var entry = Made.GetOrCreateValue(image);
        if (ReferenceEquals(entry.Colors, colors) && entry.Picture is { } known && known.TryGetTarget(out var picture)) return picture;
        if (image.Png is not { } png) picture = Make(image.Pixels(), image.Width, image.Height, colors);
        else
            try { picture = Decode(png.ToArray()); }
            catch (Exception e) when (e is NotSupportedException or System.IO.IOException or FormatException or OverflowException or ArgumentException or System.Runtime.InteropServices.COMException) { return null; }
        (entry.Colors, entry.Picture) = (colors, new(picture));
        return picture;
    }

    /// <summary>PNGに書かれた解像度は使わない。</summary>
    private static BitmapSource Decode(byte[] png)
    {
        var read = new FormatConvertedBitmap(BitmapFrame.Create(new System.IO.MemoryStream(png), BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad), PixelFormats.Bgra32, null, 0);
        var points = new byte[read.PixelWidth * read.PixelHeight * 4];
        read.CopyPixels(points, read.PixelWidth * 4, 0);
        var made = BitmapSource.Create(read.PixelWidth, read.PixelHeight, 96, 96, PixelFormats.Bgra32, null, points, read.PixelWidth * 4);
        made.Freeze();
        return made;
    }

    public static BitmapSource Make(byte[] pixels, int width, int height, SpritePalette colors, bool isClear = true)
    {
        var list = new Color[256];
        for (var i = 0; i < 256; i++) list[i] = Color.FromArgb(i == 0 && isClear ? (byte)0 : (byte)255, colors.Rgb[i * 3], colors.Rgb[i * 3 + 1], colors.Rgb[i * 3 + 2]);
        var made = BitmapSource.Create(width, height, 96, 96, PixelFormats.Indexed8, new BitmapPalette(list), pixels, width);
        made.Freeze();
        return made;
    }

    /// <summary>1色の背景の上に、MUGENの加算や減算で描いた時の色。</summary>
    public static SpritePalette Mix(SpritePalette colors, (int Source, int Below, bool IsSubtract) mix, Color back)
    {
        if (mix is { Source: 256, Below: 0 }) return colors;
        var rgb = new byte[SpritePalette.Size];
        byte[] below = [back.R, back.G, back.B];
        for (var i = 0; i < rgb.Length; i++)
            rgb[i] = (byte)Math.Clamp(mix.IsSubtract ? below[i % 3] - colors.Rgb[i] : (colors.Rgb[i] * mix.Source + below[i % 3] * mix.Below) / 256, 0, 255);
        return new(rgb);
    }
}
