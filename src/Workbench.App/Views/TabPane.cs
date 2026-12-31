using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Workbench.App.Sprites;

namespace Workbench.App.Views;

/// <summary>重ねた欄。見出しを押すと切り替わり、引くと動く。中身は、見えるまで作らない。</summary>
public sealed class TabPane : Border
{
    private readonly Docks _docks;
    private readonly ContentControl _holder = new() { Focusable = false };
    private readonly Border _head;
    private readonly WrapPanel _tabs = new() { VerticalAlignment = VerticalAlignment.Center };
    private readonly StackPanel _buttons = new() { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Top };
    private readonly List<string> _ids;

    public TabPane(Docks docks, IEnumerable<string> ids, string? current = null)
    {
        (_docks, _ids) = (docks, [.. ids]);
        Current = current is not null && _ids.Contains(current) ? current : _ids[0];
        (Background, BorderThickness, CornerRadius) = (AppColors.Brush("PanelBack"), new Thickness(1), new CornerRadius(5));
        SetResourceReference(BorderBrushProperty, "PanelLine");
        _head = new Border { CornerRadius = new CornerRadius(4, 4, 0, 0), Padding = new Thickness(10, 5, 10, 5) };
        _head.SetResourceReference(BackgroundProperty, "PanelHead");
        _head.SetResourceReference(System.Windows.Documents.TextElement.ForegroundProperty, "PanelText");
        DockPanel.SetDock(_buttons, Dock.Right);
        _head.Child = Ui.Fill(new DockPanel(), _buttons, _tabs);
        DockPanel.SetDock(_head, Dock.Top);
        Child = Ui.Fill(new DockPanel(), _head, _holder);
        docks.LetDrag(_head, IdUnder);
        _head.ContextMenu = new ContextMenu();
        _head.ContextMenuOpening += (_, e) => docks.FillMenu(_head.ContextMenu, IdUnder((DependencyObject)e.OriginalSource) ?? Current);
        IsVisibleChanged += (_, _) => Fill();
        PreviewMouseDown += (_, _) => docks.Touch(Current);
        GotKeyboardFocus += (_, _) => docks.Touch(Current);
    }

    public IReadOnlyList<string> Ids => _ids;
    public double HeadHeight => _head.IsVisible ? _head.ActualHeight : 0;
    public string Current { get; private set; }
    public SplitLayout Layout => new(Current, Tabs: _ids.Count > 1 ? [.. _ids] : null);

    /// <summary>押した所の欄。ボタンの上なら null。</summary>
    private string? IdUnder(DependencyObject? at)
    {
        for (; at is not null && at != _head; at = VisualTreeHelper.GetParent(at))
        {
            if (at is Button) return null;
            if (at is FrameworkElement { Tag: string id } && _ids.Contains(id)) return id;
        }
        return Current;
    }

    public void Add(string id)
    {
        if (!_ids.Contains(id)) _ids.Add(id);
        Select(id);
    }

    /// <summary>この欄を外す。中身は、次の置き場所で使える。</summary>
    public void Remove(string id)
    {
        var at = _ids.IndexOf(id);
        _ids.RemoveAt(at);
        if (Current != id) return;
        _holder.Content = null;
        if (_ids.Count > 0) Select(_ids[Math.Min(at, _ids.Count - 1)]);
    }

    public void Select(string id)
    {
        Current = id;
        Fill();
        ShowHead();
    }

    private void Fill()
    {
        if (!IsVisible || _ids.Count == 0) return;
        var view = _docks.ViewOf(Current);
        if (_holder.Content != view) _holder.Content = view;
    }

    public void Empty() => _holder.Content = null;

    /// <summary>見出しを、今の並びと置き場所に合わせる。</summary>
    public void ShowHead()
    {
        if (_ids.Count == 0) return;
        _head.Visibility = _docks.HasOwnBar(this) ? Visibility.Collapsed : Visibility.Visible;
        _tabs.Children.Clear();
        foreach (var id in _ids)
        {
            var name = new TextBlock { Text = _docks.NameOf(id, this), FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis };
            if (_ids.Count == 1) { name.Tag = id; _tabs.Children.Add(Ui.Id(name, "Tab_" + id)); break; }
            var tab = Ui.Id(new RadioButton { Style = (Style)FindResource("PanelTab"), Content = name, Tag = id, GroupName = "pane" + GetHashCode(), IsChecked = id == Current }, "Tab_" + id);
            System.Windows.Automation.AutomationProperties.SetName(tab, name.Text);
            tab.Checked += (_, _) => { Select(id); _docks.Settle(); _docks.Touch(id); };
            _tabs.Children.Add(tab);
        }
        System.Windows.Automation.AutomationProperties.SetName(this, _docks.NameOf(Current, this));
        _buttons.Children.Clear();
        var title = Docks.TitleOf(Current);
        if (_docks.CanFloat(this)) Mark("⧉", "Panel_Out", "Out_" + title, () => _docks.Float(Current));
        if (_docks.IsHome(Current)) Mark("×", "Panel_Hide", "Hide_" + title, () => _docks.Hide(Current));
        else Mark("×", Docks.IsFile(Current) ? "Panel_CloseFile" : "Panel_Back", "Back_" + Current, () => _docks.Back(Current));

        void Mark(string mark, string key, string automation, Action press)
        {
            var button = Ui.Id(Ui.Mark(mark, key, press), automation);
            (button.Margin, button.Padding) = (new Thickness(6, -3, _buttons.Children.Count > 0 ? -6 : 0, -3), new Thickness(6, 0, 6, 1));
            _buttons.Children.Add(button);
        }
    }
}
