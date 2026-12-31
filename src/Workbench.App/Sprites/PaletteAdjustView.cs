using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace Workbench.App.Sprites;

/// <summary>選んだ色を変える欄。1色なら色そのものを決め、何色もあればまとめて動かす。</summary>
public sealed class PaletteAdjustView : ContentControl
{
    private readonly PaletteSession _session;
    private readonly Border _swatch = new() { Width = 34, Height = 34, BorderThickness = new Thickness(1), Margin = new Thickness(0, 0, 10, 0) };
    private readonly TextBlock _chosen = Ui.Plain("PalChosen");
    private readonly ColorPicker _picker = Ui.Id(new ColorPicker { Margin = new Thickness(6, 4, 6, 10) }, "PalPicker");
    private readonly TextBox _code = Ui.Id(AppFonts.Wide(new TextBox { VerticalAlignment = VerticalAlignment.Center }, 74), "PalCode");
    /// <summary>1色なら値そのもの、何色もあれば増減する量。</summary>
    private readonly SliderBox[] _rgb, _hsv;
    private readonly RadioButton _rgbMode, _hsvMode;
    private readonly CheckBox _oneHue;
    private readonly WrapPanel _parts = new(), _others = new();
    private readonly StackPanel _body, _edits;
    private readonly TextBlock _how = Ui.Plain("PalHow"), _result = Ui.Plain("PalResult");
    private readonly NumberBox _place = Ui.Id(new NumberBox { Minimum = 1, Maximum = 255, Width = 46 }, "PalPlace");
    private readonly Button _blend, _reverse;
    /// <summary>1色を見せている時の値。灰色や黒にしても、色相と彩度を忘れない。</summary>
    private (int H, int S, int V) _one;
    private bool _isShowing, _wasMany;

    /// <param name="isBelowGrid">256色の表のすぐ下に置く。狭いので、色を変えるつまみを先に出す。</param>
    public PaletteAdjustView(PaletteSession session, bool isBelowGrid = false)
    {
        (_session, Focusable) = (session, false);
        _swatch.SetResourceReference(Border.BorderBrushProperty, "Line");
        _picker.Picked += session.SetColor;
        _picker.Released += session.EndStep;
        _code.KeyDown += (_, e) => { if (e.Key == Key.Enter) { SetCode(); e.Handled = true; } };
        _code.LostKeyboardFocus += (_, _) => SetCode();
        (_rgb, _hsv) = (Sliders("Pal_Red", "Pal_Green", "Pal_Blue"), Sliders("Pal_Hue", "Pal_Vivid", "Pal_Light"));
        (_rgbMode, _hsvMode) = (Mode("Pal_Rgb", true), Mode("Pal_Hsv", false));
        _oneHue = Ui.Check("Pal_OneHue", false, _ => ApplyShift(), "Pal_OneHueNote");
        _how.Margin = new Thickness(4, 0, 0, 6);
        var modes = Ui.Wrap(_rgbMode, _hsvMode, _how);
        modes.Margin = new Thickness(0, 4, 0, 0);
        _blend = Ui.Lead(Ui.Button("Pal_Blend", session.Blend, "Pal_BlendNote"));
        _reverse = Ui.Button("Pal_Reverse", session.Reverse);
        _place.Show(1);
        _edits = Ui.Stack(modes, Ui.Stack(_rgb), Ui.Stack(_hsv), _oneHue, _picker, Ui.Wrap(_blend, _reverse, Ui.Button("Edit_Copy", session.Copy, "Pal_CopyNote"), Ui.Button("Edit_Paste", session.Paste, "Pal_PasteNote")),
            Ui.Section("Pal_FromOther"), _others,
            Ui.Section("Pal_Places"), Ui.Wrap(Ui.Field("Pal_Place", _place), Ui.Button("Pal_MoveTo", () => { session.MoveTo(Place); _result.Text = ""; }, "Pal_MoveToNote"), Ui.Button("Pal_Swap", () => _result.Text = session.SwapWith(Place) ? "" : Loc.Current["Pal_CannotSwap"], "Pal_SwapNote")),
            Ui.Wrap(Ui.Button("Pal_Merge", () => Tell("Pal_Merged", session.MergeSame()), "Pal_MergeNote"), Ui.Button("Pal_Clear", () => Tell("Pal_Cleared", session.ClearUnused()), "Pal_ClearNote")), _result);
        var top = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
        DockPanel.SetDock(_swatch, Dock.Left);
        DockPanel.SetDock(_code, Dock.Right);
        _chosen.Margin = default;
        var parts = Ui.Stack(Ui.Section("Pal_Parts"), _parts, Ui.Wrap(Ui.Button("Pal_SelectUsed", session.ChooseUsed), Ui.Button("Pal_SelectAll", session.ChooseAll), Ui.Button("Pal_NamePart", NamePart, "Pal_NamePartNote")));
        var file = Ui.Stack(Ui.Section("Pal_File"), Ui.Wrap(Ui.Button("Pal_Import", session.Import, "Pal_ImportNote"), Ui.Button("Pal_Export", session.Export, "Pal_ExportNote")));
        UIElement[] order = isBelowGrid ? [_edits, parts, file] : [parts, _edits, file];
        _body = Ui.Stack([Ui.Fill(top, _swatch, _code, _chosen), .. order]);
        _body.Margin = new Thickness(10, 8, 8, 10);
        Content = Ui.Scroll(_body);
        session.Changed += Refresh;
        session.SelectionChanged += () => { _result.Text = ""; Refresh(); };
        session.ShiftEnded += ClearShift;
        Loc.Current.PropertyChanged += (_, _) => Refresh();
        Refresh();
    }

    private int Place => int.TryParse(_place.Text, out var v) ? Math.Clamp(v, 1, 255) : 1;
    private void Tell(string key, int count) => _result.Text = count > 0 ? Loc.Current.Format(key, count) : Loc.Current[key + "None"];

    private RadioButton Mode(string key, bool isOn)
    {
        var button = Ui.Id(new RadioButton { Style = (Style)Application.Current.Resources["ScreenButton"], Margin = Ui.Gap, IsChecked = isOn }, key);
        button.SetBinding(ContentControl.ContentProperty, Loc.Bind(key));
        button.Checked += (_, _) => { _session.EndShift(); Refresh(); };
        return button;
    }

    private SliderBox[] Sliders(params string[] keys) => [.. keys.Select(key =>
    {
        var slider = new SliderBox(key, 0, 255);
        slider.Moved += Moved;
        slider.Done += () => { if (IsOne) _session.EndStep(); };
        return slider;
    })];

    private bool IsOne => _session.Chosen.Count == 1;
    private bool IsHsv => _hsvMode.IsChecked == true;

    private void Moved()
    {
        if (!IsOne) { ApplyShift(); return; }
        if (!IsHsv) { _session.SetColor(((byte)_rgb[0].Value, (byte)_rgb[1].Value, (byte)_rgb[2].Value)); return; }
        _one = (_hsv[0].Value, _hsv[1].Value, _hsv[2].Value);
        _session.SetColor(ColorOf(_one));
    }

    private static (byte R, byte G, byte B) ColorOf((int H, int S, int V) c) => PaletteEdits.FromHsv(c.H, c.S / 100.0, c.V / 100.0);

    private void ApplyShift()
    {
        if (_isShowing) return;
        int[] r = [.. _rgb.Select(s => s.Value)], h = [.. _hsv.Select(s => s.Value)];
        _session.Shift(IsHsv ? new(h[0], h[1], h[2], IsOneHue: _oneHue.IsChecked == true) : new(Red: r[0], Green: r[1], Blue: r[2]));
    }

    private void ClearShift()
    {
        _isShowing = true;
        if (!IsOne) foreach (var slider in _rgb.Concat(_hsv)) slider.Show(0);
        _oneHue.IsChecked = false;
        _isShowing = false;
    }

    /// <summary>#4080c0 の形。</summary>
    private void SetCode()
    {
        if (_session.Chosen.Count == 1 && _code.Text.Trim().TrimStart('#') is { Length: 6 } t && int.TryParse(t, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var v)) _session.SetColor(((byte)(v >> 16), (byte)(v >> 8), (byte)v));
        Refresh();
    }

    private void NamePart()
    {
        var name = Ui.Id(new TextBox { Width = 220 }, "PartName");
        name.Loaded += (_, _) => name.Focus();
        Ui.Dialog("Pal_NamePart", Ui.Stack(Ui.Field("Pal_PartName", name), Ui.Text("Pal_PartExample")), "Pal_Name", () =>
        {
            if (name.Text.Trim() is not { Length: > 0 } text) return false;
            _session.NamePart(text);
            return true;
        }, 400, 180, this).ShowDialog();
    }

    private void Refresh()
    {
        var (colors, chosen) = (_session.Colors, _session.Chosen);
        _body.IsEnabled = colors is not null;
        _edits.IsEnabled = _session.CanEdit;
        if (colors is null) { _chosen.Text = ""; _swatch.Background = null; return; }
        var (r, g, b) = colors.ColorAt(chosen.First());
        _swatch.Background = IsOne ? new SolidColorBrush(Color.FromRgb(r, g, b)) : new LinearGradientBrush(new GradientStopCollection(chosen.Select((c, i) => { var (r, g, b) = colors.ColorAt(c); return new GradientStop(Color.FromRgb(r, g, b), i / (chosen.Count - 1.0)); })), 0);
        _chosen.Text = IsOne ? Loc.Current.Format(chosen.First() == 0 ? "Pal_IsClear" : "Pal_One", chosen.First()) : Loc.Current.Format("Pal_Many", chosen.Count, Ranges(chosen));
        // 何色もある時に1色を決めると全部同じ色になるので、使えないようにする。
        _picker.Visibility = _code.Visibility = IsOne ? Visibility.Visible : Visibility.Collapsed;
        _picker.Show((r, g, b));
        if (!_code.IsKeyboardFocused) _code.Text = $"#{r:x2}{g:x2}{b:x2}";
        ShowSliders((r, g, b));
        (_blend.IsEnabled, _reverse.IsEnabled) = (chosen.Count > 2, chosen.Count > 1);
        ShowOthers();
        ShowParts();
    }

    private void ShowSliders((byte R, byte G, byte B) color)
    {
        foreach (var s in _rgb) s.Visibility = IsHsv ? Visibility.Collapsed : Visibility.Visible;
        foreach (var s in _hsv) s.Visibility = IsHsv ? Visibility.Visible : Visibility.Collapsed;
        _oneHue.Visibility = IsHsv && !IsOne ? Visibility.Visible : Visibility.Collapsed;
        _how.Text = Loc.Current[!IsOne ? "Pal_HowMany" : IsHsv ? "Pal_HowHsv" : "Pal_HowRgb"];
        // まとめて増減している途中の量は、そのまま残す。
        if (!IsOne && _wasMany) return;
        _wasMany = !IsOne;
        int[] limits = [180, 100, 100];
        for (var k = 0; k < 3; k++)
        {
            _rgb[k].Limit(IsOne ? 0 : -255, 255);
            _hsv[k].Limit(IsOne ? 0 : -limits[k], IsOne && k == 0 ? 359 : limits[k]);
        }
        if (!IsOne) { ClearShift(); return; }
        if (ColorOf(_one) != color)
        {
            var (h, s, v) = PaletteEdits.ToHsv(color);
            _one = (s > 0 ? (int)Math.Round(h) % 360 : _one.H, v > 0 ? (int)Math.Round(s * 100) : _one.S, (int)Math.Round(v * 100));
        }
        foreach (var (slider, value) in _rgb.Zip([color.R, color.G, color.B])) slider.Show(value);
        foreach (var (slider, value) in _hsv.Zip([_one.H, _one.S, _one.V])) slider.Show(value);
    }

    /// <summary>1-16, 20 の形。</summary>
    private static string Ranges(IEnumerable<int> chosen)
    {
        List<(int From, int To)> runs = [];
        foreach (var c in chosen) if (runs.Count > 0 && runs[^1].To == c - 1) runs[^1] = (runs[^1].From, c); else runs.Add((c, c));
        var text = string.Join(", ", runs.Take(4).Select(r => r.From == r.To ? $"{r.From}" : $"{r.From}-{r.To}"));
        return runs.Count > 4 ? text + " …" : text;
    }

    private void ShowOthers()
    {
        var slots = (_session.Visual.Character?.Palettes ?? []).Where(p => p.Act is not null && p.Number != _session.Visual.Slot?.Number).ToList();
        // 試合では使われない、SFFの中の色も写せる。
        var keys = slots.ConvertAll(s => s.Name).Concat(_session.Act is null ? [] : [""]).ToList();
        if (_others.Tag is List<string> shown && shown.SequenceEqual(keys)) return;
        (_others.Tag, var children) = (keys, _others.Children);
        children.Clear();
        foreach (var name in keys)
        {
            var button = name.Length == 0 ? Ui.Button("Pal_SffColors", () => { if (_session.Sample is { } s) _session.CopyFrom(s.Palette); })
                : new Button { Content = name, Margin = Ui.Gap };
            if (name.Length > 0)
            {
                Ui.Id(button, "PalFrom_" + name);
                button.Click += (_, _) => { if (_session.Visual.Character?.Palettes.Find(p => p.Name == name)?.Act is { } act) _session.CopyFrom(act.Colors); };
            }
            children.Add(button);
        }
    }

    private void ShowParts()
    {
        var parts = _session.Parts;
        if (!ReferenceEquals(_parts.Tag, parts))
        {
            _parts.Tag = parts;
            _parts.Children.Clear();
            foreach (var part in parts)
            {
                var button = Ui.Id(new Button { Content = part.Name, Margin = Ui.Gap, Tag = part, ContextMenu = new ContextMenu() }, "PalPart_" + part.Name);
                button.SetBinding(ToolTipProperty, Loc.Bind("Pal_PartNote"));
                button.Click += (_, _) => _session.Choose(part.Colors);
                button.ContextMenu.Items.Add(Ui.Item("Pal_RemovePart", () => _session.RemovePart(part)));
                _parts.Children.Add(button);
            }
        }
        foreach (var button in _parts.Children.OfType<Button>())
            if (((PalettePart)button.Tag).Colors.Order().SequenceEqual(_session.Chosen)) button.SetResourceReference(BackgroundProperty, "Selected"); else button.ClearValue(BackgroundProperty);
    }
}
