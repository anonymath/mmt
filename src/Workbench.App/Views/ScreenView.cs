using System.Windows;
using System.Windows.Controls;
using Workbench.App.Sprites;

namespace Workbench.App.Views;

/// <summary>1画面分の欄。下に、隠した欄とほかの所にある欄のボタンを出す。</summary>
public sealed class ScreenView : DockPanel
{
    private readonly Docks _docks;
    private readonly ScreenDef _screen;
    private readonly AppSettings _settings;
    private readonly WrapPanel _away = new() { Margin = new Thickness(6, 0, 6, 3) };
    private readonly StackPanel _empty;

    public ScreenView(ScreenDef screen, Docks docks, AppSettings settings)
    {
        (_screen, _docks, _settings) = (screen, docks, settings);
        var text = Ui.Text("Panel_AllOut");
        (text.TextWrapping, text.HorizontalAlignment, text.Margin) = (TextWrapping.Wrap, HorizontalAlignment.Center, new Thickness(0, 0, 0, 10));
        var reset = Ui.Button("Panel_Reset", () => _docks.Reset(_screen.Id));
        reset.HorizontalAlignment = HorizontalAlignment.Center;
        _empty = Ui.Stack(text, reset);
        _empty.VerticalAlignment = VerticalAlignment.Center;
        var scroll = docks.AddRoot(screen).Fit();
        scroll.Margin = new Thickness(3);
        SetDock(_away, Dock.Bottom);
        Ui.Fill(this, _away, Ui.Fill(new Grid(), scroll, _empty));
    }

    private IEnumerable<string> Titles => _screen.Columns.SelectMany(c => c.Panels).Select(p => p.Title);
    private bool IsHidden(string title) => _settings.Panels.GetValueOrDefault(_screen.Id)?.Hidden.Contains(title) == true;

    /// <summary>欄を出すかどうかの印と、並びを最初に戻す項目。</summary>
    public void FillMenu(ItemsControl menu)
    {
        menu.Items.Clear();
        foreach (var title in Titles)
        {
            var (id, isOut) = (Docks.IdOf(_screen.Id, title), _docks.IsOut(Docks.IdOf(_screen.Id, title)));
            var item = Ui.Id(Ui.Item(title, () => { if (isOut) _docks.Back(id); else if (IsHidden(title)) _docks.Reveal(id); else _docks.Hide(id); }), "Toggle_" + title);
            (item.IsChecked, item.InputGestureText) = (!IsHidden(title), isOut ? "⧉" : "");
            menu.Items.Add(item);
        }
        menu.Items.Add(new Separator());
        menu.Items.Add(Ui.Id(Ui.Item("Panel_Reset", () => _docks.Reset(_screen.Id)), "Panel_Reset"));
    }

    /// <summary>置き場所が変わった後に呼ぶ。</summary>
    public void Refresh()
    {
        _empty.Visibility = _docks.IsEmpty(_screen.Id) ? Visibility.Visible : Visibility.Collapsed;
        _away.Children.Clear();
        foreach (var title in Titles)
        {
            var id = Docks.IdOf(_screen.Id, title);
            var isOut = _docks.IsOut(id);
            if (!isOut && !IsHidden(title)) continue;
            var show = Ui.Id(Ui.Button(title, () => { if (isOut) _docks.Back(id); else _docks.Reveal(id); }, isOut ? "Panel_Return" : "Panel_Show"), "Show_" + title);
            (show.ContentStringFormat, show.Margin) = (isOut ? "⧉ {0}" : "＋ {0}", new Thickness(0, 0, 6, 0));
            _away.Children.Add(show);
        }
        _away.Visibility = _away.Children.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }
}
