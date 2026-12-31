using System.Windows;
using System.Windows.Media;

namespace Workbench.App;

/// <summary>文字の見せ方。</summary>
/// <param name="Name">書体。null なら最初のもの。</param>
/// <param name="Weight">400が標準、700が太字。</param>
public sealed record TextLook(string? Name, double Size, int Weight = 400, bool IsItalic = false)
{
    /// <summary>これより大きいと、欄に入りきらない所が増える。</summary>
    public const int Least = 10, Most = 20;
    public static readonly int[] Weights = [300, 400, 600, 700];
    public static readonly TextLook Screen = new(null, 13), Code = new(null, 14);

    /// <summary>設定のファイルを手で直した時などの、使えない値を捨てる。</summary>
    public static TextLook Repair(TextLook? look, TextLook usual) => look is null ? usual : look with
    {
        Name = string.IsNullOrWhiteSpace(look.Name) ? null : look.Name,
        Size = look.Size is >= Least and <= Most ? look.Size : usual.Size, Weight = Weights.Contains(look.Weight) ? look.Weight : usual.Weight,
    };
}

/// <summary>画面とコードの文字。資源に入れて、開いている画面にもすぐ反映する。</summary>
internal static class AppFonts
{
    private static AppSettings? _settings;
    /// <summary>最初の2つは、XAMLから使うもの。</summary>
    private static readonly HashSet<double> Widths = [62, 70];

    /// <summary>最初の大きさの何倍か。小さくしても、窓は縮めない。</summary>
    public static double Scale => Math.Max(1, (_settings?.ScreenText ?? TextLook.Screen).Size / TextLook.Screen.Size);

    public static void Use(AppSettings settings) { _settings = settings; Refresh(); }

    /// <summary>言語でも書体が替わるので、言語を替えた時にも呼ぶ。</summary>
    public static void Refresh()
    {
        if (Application.Current?.Resources is not { } all) return;
        var (screen, code) = (_settings?.ScreenText ?? TextLook.Screen, _settings?.CodeText ?? TextLook.Code);
        // 日本語の字体には、簡体字の一部がない。
        var usual = (Loc.Current.Language == "zh-Hans" ? "Microsoft YaHei UI, " : "") + "Yu Gothic UI, Meiryo, Segoe UI";
        var family = screen.Name is { } name ? $"{name}, {usual}" : usual;
        Put("AppFont", family);
        Put("CodeFont", code.Name is { } own ? $"{own}, {CodeFamily}" : CodeFamily);
        foreach (var (key, look) in new[] { ("AppFont", screen), ("CodeFont", code) })
        {
            Set(key + "Size", look.Size);
            Set(key + "Weight", FontWeight.FromOpenTypeWeight(look.Weight));
            Set(key + "Style", look.IsItalic ? FontStyles.Italic : FontStyles.Normal);
        }
        Set("CodeFontSmall", code.Size - 2);
        foreach (var width in Widths) Set("Width" + width, width * Scale);
        // メニューと吹き出しは窓の文字を継がず、Windowsの設定を見に行く。何も変えていなければ、そのままにする。
        foreach (var (font, size, weight, style, now) in new (object, object, object, object, double)[]
        {
            (SystemFonts.MenuFontFamilyKey, SystemFonts.MenuFontSizeKey, SystemFonts.MenuFontWeightKey, SystemFonts.MenuFontStyleKey, SystemFonts.MenuFontSize),
            (SystemFonts.StatusFontFamilyKey, SystemFonts.StatusFontSizeKey, SystemFonts.StatusFontWeightKey, SystemFonts.StatusFontStyleKey, SystemFonts.StatusFontSize),
        })
        {
            if (screen == TextLook.Screen) { foreach (var key in new[] { font, size, weight, style }) all.Remove(key); continue; }
            Put(font, family);
            Set(size, now + screen.Size - TextLook.Screen.Size);
            Set(weight, FontWeight.FromOpenTypeWeight(screen.Weight));
            Set(style, screen.IsItalic ? FontStyles.Italic : FontStyles.Normal);
        }

        void Put(object key, string names) { if ((all[key] as FontFamily)?.Source != names) all[key] = new FontFamily(names); }
        // 入れ直すたびに全部の画面を測り直すので、変わったものだけ入れる。
        void Set(object key, object value) { if (!value.Equals(all[key])) all[key] = value; }
    }

    private const string CodeFamily = "Consolas, BIZ UDGothic, MS Gothic";

    /// <summary>文字の大きさに合わせて広がる幅の、資源の名前。</summary>
    public static string Width(double width)
    {
        if (Widths.Add(width)) Application.Current.Resources["Width" + width] = width * Scale;
        return "Width" + width;
    }

    /// <summary>文字の大きさに合わせて広がるようにする。</summary>
    public static T Wide<T>(T view, double width) where T : FrameworkElement { view.SetResourceReference(FrameworkElement.WidthProperty, Width(width)); return view; }

    /// <summary>コードと同じ文字にする。</summary>
    public static void Code(FrameworkElement view)
    {
        view.SetResourceReference(System.Windows.Documents.TextElement.FontFamilyProperty, "CodeFont");
        view.SetResourceReference(System.Windows.Documents.TextElement.FontSizeProperty, "CodeFontSize");
        view.SetResourceReference(System.Windows.Documents.TextElement.FontWeightProperty, "CodeFontWeight");
        view.SetResourceReference(System.Windows.Documents.TextElement.FontStyleProperty, "CodeFontStyle");
    }
}
