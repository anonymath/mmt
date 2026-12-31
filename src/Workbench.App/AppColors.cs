using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Data;
using System.Windows.Interop;
using System.Windows.Media;

namespace Workbench.App;

/// <summary>名前付きの色。ダークとライトの2組があり、利用者が変えたものは組ごとに持つ。</summary>
internal static class AppColors
{
    /// <summary>設定に並べる順。名前のない組は、設定には出さない。</summary>
    public static readonly (string Group, (string Name, string Dark, string Light)[] Items)[] Groups =
    [
        ("Color_Main", [("Go", "#2a74c7", "#1668c4"), ("GoText", "#ffffff", "#ffffff")]),
        ("Color_Window", [("Frame", "#202020", "#f3f3f3"), ("FrameText", "#ffffff", "#1a1a1a"), ("Around", "#1e2024", "#e4e7ec"), ("PanelHead", "#33373e", "#eef0f4"), ("PanelText", "#e6e8eb", "#1c2026"), ("PanelLine", "#434851", "#bcc3cd")]),
        ("Color_Base", [("Back", "#1e2024", "#e4e7ec"), ("PanelBack", "#282b30", "#ffffff"), ("Raise", "#33373e", "#eef0f4"), ("Line", "#434851", "#bcc3cd"), ("Fore", "#e6e8eb", "#1c2026"), ("SubFore", "#a4abb5", "#566070"),
            ("Accent", "#4aa3ff", "#1668c4"), ("Selected", "#24507d", "#cfe3fb"), ("Green", "#6fd08c", "#1c7a3c"), ("Run", "#f2b84b", "#a86400"), ("Red", "#ff6b6b", "#c62828")]),
        ("Color_Tabs", [("TabBack", "#33373e", "#eef0f4"), ("TabText", "#e6e8eb", "#1c2026"), ("TabSelected", "#24507d", "#cfe3fb"), ("TabSelectedText", "#e6e8eb", "#10283f")]),
        ("Color_Editor", [("EditBack", "#282b30", "#f7f8fa"), ("LineNumber", "#7d848e", "#6a7380"), ("CurrentLine", "#2f343b", "#e6ebf2"), ("Selection", "#3b6ea5", "#a9cdf5"), ("Found", "#25607f", "#ffdc7d"), ("RunningBack", "#4b3f22", "#fff0cc"), ("CauseBack", "#59292d", "#fbd9d9")]),
        ("Color_Code", [("EditText", "#e6e8eb", "#1c2026"), ("Header", "#5fb0ff", "#0b64b0"), ("Key", "#9fc3dc", "#2d6a86"), ("Controller", "#7fdc9b", "#1c7a3c"), ("Trigger", "#cfa8ff", "#7a3fb8"), ("Number", "#f0b57a", "#a0520a"), ("Text", "#b9d98a", "#566a10"), ("Comment", "#8a94a3", "#66707d")]),
        ("", [("Faint", "#7d848e", "#6a7380"), ("RowLine", "#383c44", "#dfe3e9"), ("Thumb", "#6b7280", "#98a1ae"), ("ThumbOver", "#8b93a1", "#7c8694"), ("RunDim", "#8a7440", "#c9a55a"), ("BadgeText", "#111111", "#ffffff"), ("ChangedBack", "#5a4715", "#ffe9a8"), ("ChangedText", "#ffe3a0", "#6b4500")]),
    ];

    /// <summary>1つの色。値を替えると、つながっているブラシが全部変わる。</summary>
    private sealed class Tint(string dark, string light) : INotifyPropertyChanged
    {
        public string Default => IsLight ? light : dark;
        public string Other => IsLight ? dark : light;
        public Color Color { get; private set; } = (Color)ColorConverter.ConvertFromString(dark);
        public event PropertyChangedEventHandler? PropertyChanged;
        public void Show(string code) { Color = (Color)ColorConverter.ConvertFromString(code); PropertyChanged?.Invoke(this, new(nameof(Color))); }
    }

    private static readonly Dictionary<string, Tint> Tints = Groups.SelectMany(g => g.Items).ToDictionary(i => i.Name, i => new Tint(i.Dark, i.Light));
    private static AppSettings? _settings;

    /// <summary>色が変わった。生きたブラシを受け取れない部品だけが使う。</summary>
    public static event Action? Changed;

    public static bool IsLight => _settings?.IsLight == true;
    private static Dictionary<string, string> Chosen => IsLight ? _settings!.LightColors : _settings?.Colors ?? [];

    /// <summary>
    /// 値が後から変わるブラシ。アプリの資源に入れたブラシは普通は固められて変えられなくなるが、値をつないだものは固められない。
    /// そのため、一度渡したブラシを取り直さなくても、開いている画面の色がすべて変わる。
    /// </summary>
    internal static SolidColorBrush Live(string name)
    {
        var brush = new SolidColorBrush();
        BindingOperations.SetBinding(brush, SolidColorBrush.ColorProperty, new Binding(nameof(Tint.Color)) { Source = Tints[name] });
        return brush;
    }

    /// <summary>設定の色を使い始める。読めない色は捨てる。</summary>
    public static void Use(AppSettings settings)
    {
        _settings = settings;
        foreach (var colors in new[] { settings.Colors, settings.LightColors })
            foreach (var name in colors.Where(c => !Tints.ContainsKey(c.Key) || Parse(c.Value) is null).Select(c => c.Key).ToList()) colors.Remove(name);
        foreach (var name in Tints.Keys) Tints[name].Show(Code(name));
        foreach (Window window in Application.Current.Windows) DressFrame(window);
        Changed?.Invoke();
    }

    public static bool IsChosen(string name) => Chosen.ContainsKey(name);
    public static string Code(string name) => Chosen.GetValueOrDefault(name) ?? Tints[name].Default;
    public static Color Of(string name) => Tints[name].Color;
    /// <summary>今と逆の、ダークかライトの色。</summary>
    public static Brush Other(string name) => new SolidColorBrush((Color)ColorConverter.ConvertFromString((IsLight ? _settings!.Colors : _settings?.LightColors ?? []).GetValueOrDefault(name) ?? Tints[name].Other));
    public static Brush Brush(string name) => (Brush)Application.Current.Resources[name];

    /// <param name="code">#4080c0 の形。null なら最初の色に戻す。</param>
    public static void Set(string name, string? code)
    {
        if (code is null || code == Tints[name].Default) Chosen.Remove(name); else Chosen[name] = code;
        Tints[name].Show(Code(name));
        if (name is "Frame" or "FrameText") foreach (Window window in Application.Current.Windows) DressFrame(window);
        Changed?.Invoke();
    }

    /// <summary>#4080c0 の形にそろえる。色でなければ null。</summary>
    public static string? Parse(string? text) => text?.Trim().TrimStart('#') is { Length: 6 } hex && hex.All(char.IsAsciiHexDigit) ? "#" + hex.ToLowerInvariant() : null;

    /// <summary>ふちとタイトルバーは、Windows 11 だけで変えられる。変えていなければ、Windowsに任せる。</summary>
    public static void DressFrame(Window window)
    {
        if (new WindowInteropHelper(window).Handle is not (not 0 and var handle)) return;
        void Put(int attribute, int value) => _ = DwmSetWindowAttribute(handle, attribute, ref value, sizeof(int));
        void Dress(int attribute, string name)
        {
            var color = Of(name);
            Put(attribute, IsChosen(name) ? color.R | color.G << 8 | color.B << 16 : -1);
        }
        Put(20, IsLight ? 0 : 1);
        Dress(34, "Frame");
        Dress(35, "Frame");
        Dress(36, "FrameText");
    }

    [DllImport("dwmapi")] private static extern int DwmSetWindowAttribute(nint window, int attribute, ref int value, int size);
}

/// <summary>名前付きの色を、同じ名前のブラシとして Theme.xaml に渡す。</summary>
public sealed class ColorBrushes : ResourceDictionary
{
    public ColorBrushes()
    {
        foreach (var (name, _, _) in AppColors.Groups.SelectMany(g => g.Items)) this[name] = AppColors.Live(name);
        this[SystemColors.ControlBrushKey] = AppColors.Live("Back");
    }
}
