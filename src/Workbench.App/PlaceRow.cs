using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using Workbench.App.Sprites;
using Workbench.Formats;

namespace Workbench.App;

/// <summary>一覧に出す、コードの中の1か所。Place がなければ、使い方ごとの見出し。</summary>
internal sealed record PlaceRow(CodePlace? Place, string Title)
{
    public Brush Color => (Brush)Application.Current.Resources[Place is null ? "Accent" : Place.Helper is null ? "Fore" : "Run"];
    public FontWeight Weight => Place is null ? FontWeights.SemiBold : FontWeights.Normal;
    public bool IsPlace => Place is not null;
    public override string ToString() => Title;

    /// <summary>ファイルと行、ステート、使うヘルパー。</summary>
    public static string Where(CodePlace p) => Loc.Current.Format("Err_Place", p.File, p.Line) + (p.State is { } s ? $"  [def {s}]" : "")
        + (p.Helper is { } helper ? $"  [{$"{Loc.Current["Use_Helper"]} {helper}".TrimEnd()}]" : "");

    /// <summary>使い方ごとに、見出しを付けて並べる。</summary>
    public static List<PlaceRow> List(IEnumerable<CodePlace> places) => [.. places.GroupBy(p => p.Use).OrderBy(g => g.Key).SelectMany(g =>
        g.Select(p => new PlaceRow(p, $"{Where(p)}  {p.Text}")).Prepend(g.Key is { } use ? new PlaceRow(null, $"■ {Loc.Current["Use_" + use]} ({g.Count()})") : null).OfType<PlaceRow>())];

    /// <summary>長い行を折り返す一覧にする。</summary>
    public static void Prepare(ListBox list)
    {
        ScrollViewer.SetHorizontalScrollBarVisibility(list, ScrollBarVisibility.Disabled);
        list.ItemTemplate = Ui.Template(() =>
        {
            var text = Ui.TextCell(nameof(Title));
            text.SetValue(TextBlock.TextWrappingProperty, TextWrapping.Wrap);
            text.SetBinding(TextBlock.ForegroundProperty, new Binding(nameof(Color)) { Mode = BindingMode.OneWay });
            text.SetBinding(TextBlock.FontWeightProperty, new Binding(nameof(Weight)) { Mode = BindingMode.OneWay });
            return text;
        });
        var style = new Style(typeof(ListBoxItem), (Style)Application.Current.Resources["ListItem"]);
        style.Setters.Add(new Setter(UIElement.IsEnabledProperty, new Binding(nameof(IsPlace)) { Mode = BindingMode.OneWay }));
        list.ItemContainerStyle = style;
    }
}
