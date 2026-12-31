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

    /// <summary>0番は透ける。壊れた絵は null。</summary>
    public static BitmapSource? Of(SpriteImage image, SpritePalette colors)
    {
        if (image.IsBroken) return null;
        var entry = Made.GetOrCreateValue(image);
        if (ReferenceEquals(entry.Colors, colors) && entry.Picture is { } known && known.TryGetTarget(out var picture)) return picture;
        picture = Make(image.Pixels(), image.Width, image.Height, colors);
        (entry.Colors, entry.Picture) = (colors, new(picture));
        return picture;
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
