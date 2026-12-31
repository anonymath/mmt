using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;

namespace Workbench.App.Sprites;

/// <summary>名前とつまみと数の欄。どちらを変えても、もう一方がそろう。</summary>
public sealed class SliderBox : DockPanel
{
    private readonly Slider _slider;
    private readonly NumberBox _box;
    private int _home;
    private bool _isShowing;

    /// <param name="unit">1に当たる値 (NumberBox.Unit)。</param>
    /// <param name="step">つまみと、上下のキーで動く量。</param>
    public SliderBox(string key, int minimum, int maximum, int home = 0, int unit = 1, int step = 1)
    {
        var name = Ui.Text(key);
        name.Width = 74;
        _box = Ui.Id(new NumberBox { Unit = unit, Width = 46, Margin = new Thickness(6, 0, 0, 0) }, key + "Value");
        _slider = Ui.Id(new Slider { IsSnapToTickEnabled = true, TickFrequency = step, SmallChange = step, LargeChange = step * 10, VerticalAlignment = VerticalAlignment.Center }, key);
        _slider.SetBinding(AutomationProperties.NameProperty, Loc.Bind(key));
        _box.SetBinding(AutomationProperties.NameProperty, Loc.Bind(key));
        Limit(minimum, maximum, home);
        Show(home);
        _slider.ValueChanged += (_, _) => { _box.Show(Value); if (!_isShowing) Moved?.Invoke(); };
        // 二度押しで最初の値に戻す。
        _slider.MouseDoubleClick += (_, _) => _slider.Value = _home;
        _slider.AddHandler(Thumb.DragCompletedEvent, new DragCompletedEventHandler((_, _) => Done?.Invoke()));
        _slider.PreviewMouseLeftButtonUp += (_, _) => Done?.Invoke();
        _box.Entered += v => { _slider.Value = v; Done?.Invoke(); };
        _box.Stepped += d => _slider.Value += d * step;
        Margin = new Thickness(0, 0, 4, 5);
        SetDock(name, Dock.Left);
        SetDock(_box, Dock.Right);
        Ui.Fill(this, name, _box, _slider);
    }

    public int Value => (int)Math.Round(_slider.Value);

    /// <summary>利用者が値を変えた。</summary>
    public event Action? Moved;
    /// <summary>つまみを離したか、数を打ち終えた。</summary>
    public event Action? Done;

    public void Limit(int minimum, int maximum, int home = 0)
    {
        _isShowing = true;
        (_slider.Minimum, _slider.Maximum, _box.Minimum, _box.Maximum, _home) = (minimum, maximum, minimum, maximum, home);
        _isShowing = false;
    }

    public void Show(int value)
    {
        _isShowing = true;
        _slider.Value = value;
        _box.Show(Value);
        _isShowing = false;
    }
}
