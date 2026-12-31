using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace Workbench.App.Sprites;

/// <summary>数の欄。打った数はその値に、上下のキーと車輪は今の値からの増減になる。</summary>
public sealed class NumberBox : TextBox
{
    private string _shown = "";

    public NumberBox()
    {
        SetResourceReference(StyleProperty, typeof(TextBox));
        AppFonts.Wide(this, 58);
        VerticalAlignment = VerticalAlignment.Center;
        GotKeyboardFocus += (_, _) => SelectAll();
        LostKeyboardFocus += (_, _) => Commit();
        TextChanged += (_, _) =>
        {
            if (!IsLive || Text == _shown || !TryRead(Text, out var value) || value < Minimum || value > Maximum) return;
            _shown = Text;
            Entered?.Invoke(value);
        };
    }

    public int Minimum { get; set; } = short.MinValue;
    public int Maximum { get; set; } = short.MaxValue;

    /// <summary>1に当たる値。100なら、値の150を「1.5」と見せる。</summary>
    public int Unit { get; init; } = 1;
    private bool TryRead(string text, out int value)
    {
        if (Unit == 1) return int.TryParse(text, out value);
        var isRead = decimal.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var typed) && Math.Abs(typed) < 1000;
        value = isRead ? (int)Math.Round(typed * Unit) : 0;
        return isRead;
    }
    private string Write(int value) => Unit == 1 ? value.ToString() : (value / (decimal)Unit).ToString("0.##", CultureInfo.InvariantCulture);

    /// <summary>決定を待たず、打っている途中の値も知らせる。</summary>
    public bool IsLive { get; set; }

    /// <summary>打った値。</summary>
    public event Action<int>? Entered;
    /// <summary>増減。</summary>
    public event Action<int>? Stepped;

    /// <summary>値が1つに決まらない時は null。</summary>
    public void Show(int? value)
    {
        // 「05」のように打っている途中の字を、書き直さない。
        if (IsLive && IsKeyboardFocused && TryRead(Text, out var typed) && typed == value) { _shown = Text; return; }
        _shown = value is { } v ? Write(v) : "";
        if (Text == _shown) return;
        Text = _shown;
        if (IsKeyboardFocused) SelectAll();
    }

    private void Commit()
    {
        if (Text == _shown) return;
        if (TryRead(Text.Trim(), out var value))
        {
            value = Math.Clamp(value, Minimum, Maximum);
            _shown = Write(value);
            Text = _shown;
            Entered?.Invoke(value);
        }
        else Text = _shown;
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        if (e.Key == Key.Enter) { Commit(); SelectAll(); e.Handled = true; }
        else if (e.Key == Key.Escape && Text != _shown) { Text = _shown; e.Handled = true; }
        else if (e.Key is Key.Up or Key.Down) { Step(e.Key == Key.Up); e.Handled = true; }
        base.OnPreviewKeyDown(e);
    }

    // 欄の上を通っただけで値が変わらないよう、入力中の欄だけが車輪を受ける。
    protected override void OnPreviewMouseWheel(MouseWheelEventArgs e)
    {
        if (IsKeyboardFocused) { Step(e.Delta > 0); e.Handled = true; }
        base.OnPreviewMouseWheel(e);
    }

    private void Step(bool isUp)
    {
        Commit();
        Stepped?.Invoke((isUp ? 1 : -1) * (Keyboard.Modifiers == ModifierKeys.Shift ? 10 : 1));
    }
}
