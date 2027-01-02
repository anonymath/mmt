using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;

namespace Workbench.App.Sprites;

/// <summary>Near は編集中の絵から数えた前後、Fixed は番号で決めた絵。</summary>
public enum OverlayKind { Current, Near, Fixed }

/// <summary>重ねる絵1枚。Near は A が前後の数、Fixed は A と B が番号 (絵ならグループと番号、アニメなら番号と何コマ目か)。</summary>
public sealed class Overlay(OverlayKind kind, int a = 0, int b = 0, int percent = 100)
{
    public OverlayKind Kind => kind;
    public int A => a;
    public int B => b;
    public int Percent { get; set; } = percent;
    public bool IsOn { get; set; } = true;
}

/// <summary>重ねる絵の並び。編集中の絵も1枚として入り、必ず1つある。</summary>
public sealed class Overlays
{
    /// <summary>手前から順。</summary>
    public List<Overlay> Items { get; set; } = [new(OverlayKind.Current), new(OverlayKind.Near, -1, percent: 35)];
    public bool IsOn { get; set; }

    /// <summary>設定ファイルが手で直されていても、編集中の絵が必ず1つある形にする。</summary>
    public void Repair()
    {
        Items = [.. (Items ?? []).Where(o => o is not null)];
        var current = Items.Find(o => o.Kind == OverlayKind.Current);
        Items.RemoveAll(o => o.Kind == OverlayKind.Current && o != current);
        if (current is null) Items.Insert(0, new(OverlayKind.Current));
        foreach (var o in Items) o.Percent = Math.Clamp(o.Percent, 0, 100);
    }

    /// <summary>奥から順に、描くもの。</summary>
    public IEnumerable<Overlay> ToDraw() => IsOn ? Items.Where(o => o.IsOn).Reverse() : [new(OverlayKind.Current)];

    /// <summary>まだ重ねていない、次に近い絵を足す。遠いほど薄くする。</summary>
    public Overlay AddNear(int way)
    {
        var step = 1;
        while (Items.Exists(o => o.Kind == OverlayKind.Near && o.A == way * step)) step++;
        return Put(new(OverlayKind.Near, way * step, percent: Math.Max(10, 43 - 8 * step)));
    }

    public Overlay AddFixed(int a, int b) => Items.Find(o => o.Kind == OverlayKind.Fixed && (o.A, o.B) == (a, b)) ?? Put(new(OverlayKind.Fixed, a, b, 50));

    private Overlay Put(Overlay item) { Items.Add(item); return item; }

    /// <param name="by">負なら手前へ。</param>
    public void Move(Overlay item, int by)
    {
        var from = Items.IndexOf(item);
        var to = Math.Clamp(from + by, 0, Items.Count - 1);
        Items.RemoveAt(from);
        Items.Insert(to, item);
    }

    public void Remove(Overlay item) { if (item.Kind != OverlayKind.Current) Items.Remove(item); }
}

/// <summary>重ねる絵の一覧。上にあるものほど手前に出る。</summary>
public sealed class OverlayPanel : DockPanel
{
    private readonly Overlays _overlays;
    private readonly Func<Overlay, (string Name, bool IsThere)> _describe;
    private readonly Action _changed;
    private readonly ListBox _list = Ui.Id(new ListBox { BorderThickness = default, HorizontalContentAlignment = HorizontalAlignment.Stretch, Margin = new Thickness(0, 0, 0, 6) }, "OverlayList");
    private readonly Slider _slider = Ui.Id(new Slider { Width = 62, Maximum = 100, SmallChange = 1, LargeChange = 10, IsMoveToPointEnabled = true, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 6) }, "OverlaySlider");
    private readonly NumberBox _percent = Ui.Id(new NumberBox { Minimum = 0, Maximum = 100, Width = 40 }, "OverlayPercent");
    private readonly Button _up, _down, _remove;
    private bool _isShowing;
    private readonly bool _isPane;

    /// <param name="describe">一覧に出す名前と、今その絵が出ているか。</param>
    /// <param name="chosen">一覧で選んでいる絵かコマの番号。</param>
    /// <param name="changed">描き直す。その中で Show を呼ぶ。</param>
    /// <param name="isPane">独立した欄に置く。重ねていない間も消さない。</param>
    public OverlayPanel(Overlays overlays, string addChosen, Func<Overlay, (string, bool)> describe, Func<IEnumerable<(int, int)>> chosen, Action changed, bool isPane = false)
    {
        (_overlays, _describe, _changed, _isPane) = (overlays, describe, changed, isPane);
        (Width, Margin) = (isPane ? double.NaN : 234, new Thickness(8, 6, 8, 2));
        _up = Ui.Mark("↑", "Over_Front", () => Move(-1));
        _down = Ui.Mark("↓", "Over_Back", () => Move(1));
        _remove = Ui.Mark("×", "Over_Remove", () => { if (Selected is { } o) { overlays.Remove(o); Rebuild(null); } });
        var add = Ui.Wrap(Ui.Button("Over_AddBefore", () => Rebuild(overlays.AddNear(-1))), Ui.Button("Over_AddAfter", () => Rebuild(overlays.AddNear(1))), Ui.Button(addChosen, () =>
        {
            Overlay? last = null;
            foreach (var (a, b) in chosen().ToList()) last = overlays.AddFixed(a, b);
            if (last is not null) Rebuild(last);
        }, "Over_AddChosenNote"));
        // 小さい窓でも一覧が見えるよう、2段に収める。
        foreach (var input in new FrameworkElement[] { _slider, _percent })
        {
            input.SetBinding(ToolTipProperty, Loc.Bind("Over_OpacityNote"));
            input.SetBinding(AutomationProperties.NameProperty, Loc.Bind("Over_Opacity"));
        }
        foreach (Button button in add.Children) button.Padding = new Thickness(8, 2, 8, 2);
        _percent.Margin = new Thickness(0, 0, 0, 6);
        var tools = Ui.Stack(Ui.Wrap(_up, _down, _remove, _slider, _percent), add);
        SetDock(tools, Dock.Bottom);
        var note = Ui.Text("Over_Note");
        note.TextWrapping = TextWrapping.Wrap;
        note.Margin = new Thickness(0, 0, 0, 4);
        SetDock(note, Dock.Top);
        Ui.Fill(this, note, tools, _list);
        ScrollViewer.SetHorizontalScrollBarVisibility(_list, ScrollBarVisibility.Disabled);
        _list.SelectionChanged += (_, _) => ShowTools();
        _slider.ValueChanged += (_, e) => SetPercent((int)Math.Round(e.NewValue));
        _percent.Entered += SetPercent;
        _percent.Stepped += d => SetPercent(Math.Clamp((Selected?.Percent ?? 0) + d, 0, 100));
        Loc.Current.PropertyChanged += (_, _) => Show();
        Rebuild(overlays.Items[^1]);
    }

    private Overlay? Selected => (_list.SelectedItem as ListBoxItem)?.Tag as Overlay;

    private void Move(int by)
    {
        if (Selected is not { } o) return;
        _overlays.Move(o, by);
        Rebuild(o);
    }

    private void SetPercent(int percent)
    {
        if (_isShowing || Selected is not { } o) return;
        o.Percent = percent;
        ShowTools();
        _changed();
    }

    private void Rebuild(Overlay? select)
    {
        _list.Items.Clear();
        foreach (var o in _overlays.Items)
        {
            var check = new CheckBox { IsChecked = o.IsOn, IsEnabled = o.Kind != OverlayKind.Current, Margin = new Thickness(0, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center };
            check.SetBinding(AutomationProperties.NameProperty, Loc.Bind("Over_Visible"));
            var percent = new TextBlock { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 0, 0) };
            SetDock(percent, Dock.Right);
            var item = new ListBoxItem { Tag = o, Content = Ui.Fill(new DockPanel(), check, percent, new TextBlock { VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis }) };
            check.Click += (_, _) => { o.IsOn = check.IsChecked == true; item.IsSelected = true; _changed(); };
            _list.Items.Add(item);
            if (o == select) item.IsSelected = true;
        }
        if (_list.SelectedItem is { } row) _list.ScrollIntoView(row);
        Show();
        ShowTools();
        _changed();
    }

    /// <summary>編集中の絵が変わったので、名前と濃さを出し直す。</summary>
    public void Show()
    {
        Opacity = _overlays.IsOn ? 1 : .5; // 使えなくすると、一覧の背景が白くなる
        Visibility = _isPane || _overlays.IsOn ? Visibility.Visible : Visibility.Collapsed;
        if (Visibility != Visibility.Visible) return;
        foreach (ListBoxItem item in _list.Items)
        {
            var o = (Overlay)item.Tag;
            var parts = ((DockPanel)item.Content).Children;
            var (name, isThere) = _describe(o);
            var (text, percent) = ((TextBlock)parts[2], (TextBlock)parts[1]);
            (text.Text, percent.Text) = (name, $"{o.Percent}%");
            text.Foreground = percent.Foreground = (Brush)Application.Current.Resources[isThere && o.IsOn ? "Fore" : "SubFore"];
            item.ToolTip = isThere ? null : Loc.Current["Over_Missing"];
            AutomationProperties.SetName(item, $"{name} {o.Percent}%");
        }
    }

    private void ShowTools()
    {
        _isShowing = true;
        var (o, at) = (Selected, _list.SelectedIndex);
        _slider.IsEnabled = _percent.IsEnabled = o is not null;
        _slider.Value = o?.Percent ?? 0;
        _percent.Show(o?.Percent);
        (_up.IsEnabled, _down.IsEnabled, _remove.IsEnabled) = (at > 0, at >= 0 && at < _list.Items.Count - 1, o is { Kind: not OverlayKind.Current });
        _isShowing = false;
    }
}
