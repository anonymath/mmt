using System.Windows;
using System.Windows.Controls;

namespace Workbench.App.Sprites;

/// <summary>AngleDraw の角度と倍率を確かめて、その形の絵を作る欄。</summary>
public sealed class AngleView : ContentControl
{
    public AngleView(VisualContext visual, SpriteCommands commands, AngleLook look)
    {
        Focusable = false;
        SliderBox[] all = [new("Air_Angle", -360, 360), new("Angle_X", 10, 400, 100, 100, 10), new("Angle_Y", 10, 400, 100, 100, 10)];
        foreach (var slider in all) slider.Moved += () => look.Set(all[0].Value, all[1].Value, all[2].Value);
        Button add = Ui.Lead(Ui.Button("Angle_New", () => commands.Turn(look, true), "Angle_NewNote")), replace = Ui.Lead(Ui.Button("Angle_Replace", () => commands.Turn(look, false), "Angle_ReplaceNote")), reset = Ui.Button("Angle_Reset", look.Reset);
        var note = Ui.Plain();
        note.SetBinding(TextBlock.TextProperty, Loc.Bind("Angle_Note"));
        var body = Ui.Stack([.. all, Ui.Wrap(add, replace, reset), note]);
        body.Margin = new Thickness(10, 8, 8, 6);
        Content = Ui.Scroll(body);
        look.Changed += Show;
        visual.Switched += Show;
        Show();

        void Show()
        {
            foreach (var (slider, value) in all.Zip([look.Angle, look.ScaleX, look.ScaleY])) slider.Show(value);
            body.IsEnabled = visual.Sprites is not null;
            add.IsEnabled = replace.IsEnabled = reset.IsEnabled = look.IsOn;
        }
    }
}
