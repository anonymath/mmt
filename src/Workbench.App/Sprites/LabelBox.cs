using System.Windows.Controls;
using System.Windows.Input;

namespace Workbench.App.Sprites;

/// <summary>ラベルの欄。Enter か、ほかへ移った時に決まる。</summary>
public sealed class LabelBox : TextBox
{
    private string _shown = "";

    public LabelBox()
    {
        SetResourceReference(StyleProperty, typeof(TextBox));
        AppFonts.Wide(this, 190);
        VerticalAlignment = System.Windows.VerticalAlignment.Center;
        LostKeyboardFocus += (_, _) => Commit();
    }

    /// <summary>打ったラベル。消した時は空。</summary>
    public event Action<string>? Entered;

    public void Show(string label) { _shown = label; if (Text != label) Text = label; }

    public void Edit() { Focus(); SelectAll(); }

    private void Commit()
    {
        var text = Text.Trim();
        if (text == _shown) return;
        _shown = text;
        Entered?.Invoke(text);
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        if (e.Key == Key.Enter) { Commit(); SelectAll(); e.Handled = true; }
        else if (e.Key == Key.Escape && Text != _shown) { Text = _shown; e.Handled = true; }
        base.OnPreviewKeyDown(e);
    }
}
