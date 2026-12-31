using System.Windows;

namespace Workbench.App.Views;

/// <summary>β5までの設定にある別の窓と、並べた画面を、ツールの中のウインドウに置き換える。</summary>
internal static class OldPlaces
{
    public static List<FloatPlace> Adopt(AppSettings settings, FrameworkElement area)
    {
        List<FloatPlace> floats = [];
        var corner = PresentationSource.FromVisual(area)?.CompositionTarget is { } target ? target.TransformFromDevice.Transform(area.PointToScreen(new Point())) : default;
        void Add(SplitLayout layout, ScreenPlace at) => floats.Add(new(layout, at.Left - corner.X, at.Top - corner.Y, at.Width, at.Height));

        // 欄だけの窓。
        foreach (var (screen, layout) in settings.Panels)
            foreach (var (title, place) in layout.Windows.Where(w => w.Value.IsOpen)) Add(place.Layout ?? new(Docks.IdOf(screen, title)), place);
        // 画面ごとの窓。画面の名前を、その画面の並びに替える。
        foreach (var (id, place) in settings.Windows.Where(w => w.Value.IsOpen).ToList())
        {
            if (Expand(place.Layout ?? new(id)) is { } layout) Add(layout, place);
            settings.Windows.Remove(id);
        }
        // 元の窓に並べていた画面は、右側に重ねて出す。
        foreach (var name in settings.MainLayout?.Names.Where(n => n.Length > 0).ToList() ?? [])
            if (Expand(new(name)) is { } layout)
                floats.Add(new(layout, area.ActualWidth / 2 - 28 * floats.Count, 28 * floats.Count, area.ActualWidth / 2, area.ActualHeight * .9));
        settings.MainLayout = null;
        return floats;

        SplitLayout? Expand(SplitLayout at)
        {
            if (at.Leaf is { } leaf) return ScreenDef.All.FirstOrDefault(s => s.Id == leaf) is { } screen ? Docks.Default(screen, settings.Panels.GetValueOrDefault(leaf)) : null;
            var (first, second) = (at.First is null ? null : Expand(at.First), at.Second is null ? null : Expand(at.Second));
            return first is null || second is null ? first ?? second : at with { First = first, Second = second };
        }
    }
}
