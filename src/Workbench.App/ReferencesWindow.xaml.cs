using System.Windows;
using System.Windows.Controls;
using Workbench.Formats;

namespace Workbench.App;

/// <summary>ステート、アニメ、絵、音の番号を使っている行を探す。</summary>
public partial class ReferencesWindow : Window
{
    private readonly CodeWorkspace _code;
    private readonly Action? _open;
    private int _search;

    public ReferencesWindow(CodeWorkspace code, int? state) : this(code, ReferenceKind.State, state?.ToString() ?? "") { }

    /// <param name="open">行を見せる前に、編集画面へ移る。</param>
    public ReferencesWindow(CodeWorkspace code, ReferenceKind kind, string number, Action? open = null)
    {
        InitializeComponent();
        PlaceRow.Prepare(List);
        (_code, _open) = (code, open);
        code.MapChanged += Refresh;
        Closed += (_, _) => code.MapChanged -= Refresh;
        (kind switch { ReferenceKind.Anim => KindAnim, ReferenceKind.Sprite => KindSprite, ReferenceKind.Sound => KindSound, _ => KindState }).IsChecked = true;
        Number.Text = number;
        Loaded += (_, _) => { Number.Focus(); Number.SelectAll(); };
    }

    private async void Refresh()
    {
        if (_code is null || Count is null) return;
        var parts = Number.Text.Split(',', StringSplitOptions.TrimEntries);
        int? second = null;
        if (parts.Length > 2 || !int.TryParse(parts[0], out var first) || (parts.Length == 2 && !TrySecond(parts[1], out second)) || _code.Map is not { } map)
        {
            (List.ItemsSource, Count.Text) = (null, "");
            return;
        }
        var kind = KindState.IsChecked == true ? ReferenceKind.State : KindAnim.IsChecked == true ? ReferenceKind.Anim : KindSprite.IsChecked == true ? ReferenceKind.Sprite : ReferenceKind.Sound;
        var turn = ++_search;
        var found = await Task.Run(() => map.References(kind, first, second));
        if (turn != _search) return; // あとから打った番号の結果を、前の番号の結果で消さない
        List.ItemsSource = PlaceRow.List(found);
        Count.Text = Loc.Current.Format("Code_Found", found.Count);
    }

    private static bool TrySecond(string text, out int? number)
    {
        number = int.TryParse(text, out var n) ? n : null;
        return number is not null || text.Length == 0;
    }

    private void OnChanged(object sender, RoutedEventArgs e) => Refresh();
    private void OnSelect(object sender, SelectionChangedEventArgs e) { if (List.SelectedItem is PlaceRow { Place: { } place }) { _open?.Invoke(); _code.GoToNamed(place.File, place.Line, focus: false); } }
}
