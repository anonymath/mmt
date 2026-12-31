using System.Windows;
using System.Windows.Controls;
using Workbench.App.Sprites;

namespace Workbench.App.Views;

/// <summary>複数の画面で同じ1つの欄を使う。あとから表示された画面へ欄が移り、その画面が消えたら、残っている画面へ戻る。</summary>
public sealed class SharedPanel : ContentControl
{
    /// <summary>欄を持っていた画面が消えた。</summary>
    private static event Action<FrameworkElement>? Freed;

    private readonly FrameworkElement _view;
    private readonly Action? _moved;

    public SharedPanel(FrameworkElement view, Action? moved = null)
    {
        (_view, _moved, Focusable) = (view, moved, false);
        Loaded += (_, _) =>
        {
            Freed -= OnFreed;
            Freed += OnFreed;
            Take();
        };
        Unloaded += (_, _) =>
        {
            Freed -= OnFreed;
            if (Content == _view) Freed?.Invoke(_view);
        };
    }

    private void OnFreed(FrameworkElement view) { if (view == _view && Content != _view) Take(); }

    private void Take()
    {
        if (Content != _view)
        {
            if (_view.Parent is SharedPanel other) other.ShowElsewhere();
            Content = _view;
        }
        _moved?.Invoke();
    }

    /// <summary>別の窓で使っている間の案内。</summary>
    private void ShowElsewhere()
    {
        var text = Ui.Text("Panel_Elsewhere");
        (text.HorizontalAlignment, text.Margin) = (HorizontalAlignment.Center, new Thickness(0, 0, 0, 8));
        var here = Ui.Button("Panel_Here", Take);
        here.HorizontalAlignment = HorizontalAlignment.Center;
        var note = Ui.Stack(text, here);
        note.VerticalAlignment = VerticalAlignment.Center;
        Content = note;
    }
}
