using System.ComponentModel;
using System.Globalization;
using System.Resources;
using System.Windows;
using System.Windows.Data;
using System.Windows.Markup;
using System.Windows.Media;

namespace Workbench.App;

/// <summary>画面の文字。言語を替えると、つながっている表示がすべてその場で変わる。</summary>
public sealed class Loc : INotifyPropertyChanged
{
    public static Loc Current { get; } = new();

    private readonly ResourceManager _strings = new("Workbench.App.Resources.Strings", typeof(Loc).Assembly);
    private CultureInfo _culture = CultureInfo.GetCultureInfo("en");

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>"ja"、"en"、"zh-Hans" のどれか。</summary>
    public string Language
    {
        get => _culture.Name;
        set
        {
            _culture = CultureInfo.GetCultureInfo(value);
            AppFonts.Refresh();
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(Binding.IndexerName));
        }
    }

    public string this[string key] => _strings.GetString(key, _culture) ?? $"[{key}]";

    public string Format(string key, params object?[] values) => string.Format(_culture, this[key], values);

    public static Binding Bind(string key) => new($"[{key}]") { Source = Current, Mode = BindingMode.OneWay };
}

/// <summary>XAMLで {l:T Key} と書くと、その言語の文字になる。</summary>
public sealed class TExtension(string key) : MarkupExtension
{
    public override object ProvideValue(IServiceProvider services) => Loc.Bind(key).ProvideValue(services);
}

/// <summary>あとから言語が変わっても文にし直せるよう、文ではなく種類と値で持つ。</summary>
public sealed record Message(string Key, params object?[] Values)
{
    public override string ToString() => Loc.Current.Format(Key, Values);
}
