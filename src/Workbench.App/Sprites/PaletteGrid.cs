using System.Globalization;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Workbench.Formats;

namespace Workbench.App.Sprites;

/// <summary>256色の表。押して選び、Shift で範囲、Ctrl で足し引き。</summary>
public sealed class PaletteGrid : FrameworkElement
{
    private readonly int Across, Down;
    private readonly PaletteSession _session;
    private bool _isDragging;

    /// <param name="across">横に並べる数。</param>
    public PaletteGrid(PaletteSession session, int across = 32)
    {
        (_session, Focusable, FocusVisualStyle, Across, Down) = (session, true, null, across, 256 / across);
        // 欄を小さくしても、色を見分けて選べる大きさは残す。
        (MinWidth, MinHeight) = (Across * 6, Down * 6);
        session.Changed += InvalidateVisual;
        session.SelectionChanged += InvalidateVisual;
        IsKeyboardFocusedChanged += (_, _) => InvalidateVisual();
        ToolTipService.SetInitialShowDelay(this, 300);
    }

    protected override Size MeasureOverride(Size available) => new(0, 0);

    private (double W, double H) Cell => (Math.Floor(ActualWidth / Across), Math.Min(Math.Floor(ActualHeight / Down), 40));

    protected override void OnRender(DrawingContext dc)
    {
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize));
        if (_session.Colors is not { } colors || Cell is not { W: > 2, H: > 2 } cell) return;
        var used = _session.UsedColors();
        var (outer, inner, outside) = (new Pen((Brush)Application.Current.Resources["Accent"], 2), new Pen(Brushes.White, 1), new Pen((Brush)Application.Current.Resources[IsKeyboardFocused ? "Accent" : "Line"], 1));
        for (var i = 0; i < 256; i++)
        {
            var at = new Rect(i % Across * cell.W, i / Across * cell.H, cell.W, cell.H);
            var (r, g, b) = colors.ColorAt(i);
            dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(r, g, b)), null, new Rect(at.X, at.Y, at.Width - 1, at.Height - 1));
            // 見本の絵が使っている色の印。
            if (used[i]) dc.DrawEllipse(r * 3 + g * 6 + b > 1200 ? Brushes.Black : Brushes.White, null, new Point(at.X + 4, at.Y + 4), 1.5, 1.5);
            if (!_session.Chosen.Contains(i)) continue;
            dc.DrawRectangle(null, outer, new Rect(at.X + 1, at.Y + 1, at.Width - 3, at.Height - 3));
            if (cell is { W: > 6, H: > 6 }) dc.DrawRectangle(null, inner, new Rect(at.X + 2.5, at.Y + 2.5, at.Width - 6, at.Height - 6));
        }
        dc.DrawRectangle(null, outside, new Rect(-.5, -.5, Across * cell.W, Down * cell.H));
    }

    private int ColorAt(Point p, bool isInside = false)
    {
        var (w, h) = Cell;
        if (w < 1 || h < 1) return -1;
        var (x, y) = ((int)Math.Floor(p.X / w), (int)Math.Floor(p.Y / h));
        if (isInside && (x < 0 || x >= Across || y < 0 || y >= Down)) return -1;
        return Math.Clamp(y, 0, Down - 1) * Across + Math.Clamp(x, 0, Across - 1);
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        Focus();
        if (ColorAt(e.GetPosition(this), isInside: true) is >= 0 and var i)
        {
            if (Keyboard.Modifiers == ModifierKeys.Shift) _session.ChooseTo(i);
            else if (Keyboard.Modifiers == ModifierKeys.Control) _session.Toggle(i);
            else { _session.Choose([i]); _isDragging = CaptureMouse(); }
        }
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        var i = ColorAt(e.GetPosition(this), isInside: !_isDragging);
        if (_isDragging) { _session.ChooseTo(i); return; }
        var text = i >= 0 && _session.Colors is { } colors ? Describe(i, colors) : null;
        if (!Equals(ToolTip, text)) ToolTip = text;
    }

    internal static string Describe(int i, SpritePalette colors) { var (r, g, b) = colors.ColorAt(i); return $"{i}   RGB {r}, {g}, {b}"; }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e) { if (_isDragging) ReleaseMouseCapture(); }
    protected override void OnLostMouseCapture(MouseEventArgs e) => _isDragging = false;

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (Keyboard.Modifiers == ModifierKeys.Control)
        {
            if (e.Key == Key.A) _session.ChooseAll();
            else if (e.Key == Key.C) _session.Copy();
            else if (e.Key == Key.V) _session.Paste();
            else return;
            e.Handled = true;
            return;
        }
        var by = e.Key switch { Key.Left => -1, Key.Right => 1, Key.Up => -Across, Key.Down => Across, _ => 0 };
        if (by == 0) return;
        // 動く側の端は、Anchor の反対側。
        var edge = _session.Chosen.Count == 1 ? _session.Anchor : _session.Chosen.Max == _session.Anchor ? _session.Chosen.Min : _session.Chosen.Max;
        if (edge + by is >= 0 and < 256 and var next) { if (Keyboard.Modifiers == ModifierKeys.Shift) _session.ChooseTo(next); else _session.Choose([next]); }
        e.Handled = true;
    }

    protected override AutomationPeer OnCreateAutomationPeer() => new Peer(this);

    private sealed class Peer(PaletteGrid owner) : FrameworkElementAutomationPeer(owner)
    {
        protected override string GetClassNameCore() => nameof(PaletteGrid);
        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Image;
        protected override bool IsControlElementCore() => true;
        protected override string GetHelpTextCore()
        {
            var c = owner._session.Chosen;
            return string.Create(CultureInfo.InvariantCulture, $"chosen {c.Count} {c.Min()}-{c.Max()}") + (owner._session.Colors is { } colors ? " " + Describe(c.Min(), colors) : "");
        }
    }
}

/// <summary>編集中の絵の色を、その場で変える欄。</summary>
public sealed class SpritePaletteView : DockPanel
{
    private readonly PaletteSession _session;
    private readonly ComboBox _target = Ui.Id(new ComboBox { MinWidth = 130, VerticalAlignment = VerticalAlignment.Center }, "PalTarget");
    private readonly TextBlock _note = Ui.Plain("PalTargetNote");
    private bool _isShowing;

    public SpritePaletteView(PaletteSession session)
    {
        _session = session;
        var grid = PaletteGridView.Menu(Ui.Id(new PaletteGrid(session, 16) { Height = 16 * 13, Margin = new Thickness(0, 0, 0, 2) }, "SpritePaletteGrid"), session);
        var head = Ui.Stack(Ui.Field("Pal_Target", _target), _note, grid);
        head.Margin = new Thickness(10, 6, 8, 0);
        Children.Add(Ui.Scroll(head));
        _target.SelectionChanged += (_, _) => { if (!_isShowing) session.Visual.UseAct((string?)((ComboBoxItem?)_target.SelectedItem)?.Tag); };
        session.Changed += Show;
        Loc.Current.PropertyChanged += (_, _) => Show();
        Show();
    }

    private void Show()
    {
        var (visual, act) = (_session.Visual, _session.Act);
        var slots = (visual.Character?.Palettes ?? []).Where(p => p.Act is not null).ToList();
        _isShowing = true;
        var names = slots.ConvertAll(p => $"{p.Name}  {p.Act!.Name}").Prepend(Loc.Current["Spr_ActNone"]).ToList();
        // 色を動かしている間は何度も呼ばれるので、変わった時だけ作り直す。
        if (!_target.Items.Cast<ComboBoxItem>().Select(i => (string)i.Content).SequenceEqual(names))
        {
            _target.Items.Clear();
            for (var i = 0; i < names.Count; i++) _target.Items.Add(new ComboBoxItem { Content = names[i], Tag = i == 0 ? null : slots[i - 1].Name });
        }
        _target.SelectedIndex = act is null ? 0 : 1 + slots.FindIndex(p => p.Number == visual.Slot!.Number);
        _isShowing = false;
        var isReplaced = _session.Sample is { } s && visual.Sprites!.ShowsAct(s);
        _target.IsEnabled = isReplaced && slots.Count > 0;
        _note.Text = _session.Sample is null ? "" : (_session.Sample.Palette.Place is { } place ? Loc.Current.Format("Spr_PaletteNo", place.Group, place.Number) + "\n" : "") + ( _session.Sample.Image.IsTrueColor ? Loc.Current["Spr_TrueColor"] : Loc.Current.Format("Pal_SharedCount", _session.SharedCount) + (act is null && slots.Count > 0 ? "\n" + Loc.Current[isReplaced ? "Pal_InMatch" : "Pal_FixedSprite"] : ""));
    }
}

/// <summary>256色の表と、その説明。</summary>
public sealed class PaletteGridView : DockPanel
{
    public PaletteGridView(PaletteSession session)
    {
        Margin = new Thickness(8, 6, 8, 6);
        var note = Ui.Plain("PalNote");
        note.Margin = new Thickness(0, 6, 0, 0);
        SetDock(note, Dock.Bottom);
        var grid = Menu(Ui.Id(new PaletteGrid(session), "PaletteGrid"), session);
        Ui.Fill(this, note, grid);
        void Show()
        {
            var sprites = session.Visual.Sprites;
            var own = sprites is null ? 0 : sprites.Items.Count - sprites.ReplacedCount;
            note.Text = Loc.Current["Pal_GridNote"] + (own > 0 ? "　" + Loc.Current.Format("Pal_OwnCount", own) : "");
        }
        session.Changed += Show;
        Loc.Current.PropertyChanged += (_, _) => Show();
        Show();
    }

    internal static PaletteGrid Menu(PaletteGrid grid, PaletteSession session)
    {
        grid.ContextMenu = new ContextMenu();
        foreach (var item in new object[] { Ui.Item("Edit_Copy", session.Copy, "Ctrl+C"), Ui.Item("Edit_Paste", session.Paste, "Ctrl+V"), new Separator(), Ui.Item("Pal_SelectAll", session.ChooseAll, "Ctrl+A"), Ui.Item("Pal_SelectUsed", session.ChooseUsed) }) grid.ContextMenu.Items.Add(item);
        return grid;
    }
}
