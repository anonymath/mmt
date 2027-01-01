using System.Windows;
using System.Windows.Controls;
using Workbench.Formats;

namespace Workbench.App.Sprites;

/// <summary>番号、軸、色の持ち方。選んだ絵すべてに効く。</summary>
public sealed class SpriteInfoView : ContentControl
{
    private readonly VisualContext _visual;
    private readonly NumberBox _group = Ui.Id(new NumberBox(), "SpriteGroup"), _number = Ui.Id(new NumberBox(), "SpriteNumber"), _x = Ui.Id(new NumberBox(), "SpriteX"), _y = Ui.Id(new NumberBox(), "SpriteY");
    private readonly TextBlock _facts = Ui.Plain("SpriteFacts"), _colors = Ui.Plain("SpriteColors");
    private readonly StackPanel _body;

    public SpriteInfoView(VisualContext visual, SpriteCommands commands)
    {
        (_visual, Focusable) = (visual, false);
        _group.Entered += v => visual.Sprites?.Edit(s => s with { Group = v });
        _group.Stepped += d => visual.Sprites?.Edit(s => s with { Group = SpriteCommands.Short(s.Group + d) }, "group");
        _number.Entered += commands.NumberFrom;
        _number.Stepped += d => visual.Sprites?.Edit(s => s with { Number = SpriteCommands.Short(s.Number + d) }, "number");
        _number.SetBinding(ToolTipProperty, Loc.Bind("Spr_NumberNote"));
        _x.Entered += v => visual.Sprites?.Edit(s => s with { AxisX = v });
        _y.Entered += v => visual.Sprites?.Edit(s => s with { AxisY = v });
        _x.Stepped += d => commands.MoveAxis(d, 0);
        _y.Stepped += d => commands.MoveAxis(0, d);

        var places = new System.Windows.Controls.Primitives.UniformGrid { Columns = 3, Width = 96, HorizontalAlignment = HorizontalAlignment.Left, Margin = Ui.Gap };
        string[] marks = ["↖", "↑", "↗", "←", "・", "→", "↙", "↓", "↘"];
        for (var i = 0; i < 9; i++)
        {
            var (across, down) = (i % 3, i / 3);
            var button = Ui.Mark(marks[i], "Spr_AxisQuick", () => commands.PlaceAxis(across, down));
            button.Margin = new Thickness(1);
            button.Padding = new Thickness(0, 2, 0, 2);
            places.Children.Add(Ui.Id(button, $"Axis{across}{down}"));
        }

        _body = Ui.Stack(
            Ui.Wrap(Ui.Field("Spr_Group", _group), Ui.Field("Spr_Number", _number)),
            Ui.Section("Spr_Axis"), Ui.Wrap(Ui.Field("Spr_X", _x), Ui.Field("Spr_Y", _y)), places, _facts,
            Ui.Section("Spr_Tidy"), Ui.Wrap(Ui.Button("Spr_Import", () => new SpriteImport(visual, this).Start(), "Spr_ImportNote"), Ui.Button("Spr_Check", () => SpriteCheck.Show(visual, this)),
                Ui.Button("Spr_Regroup", () => Regroup.Show(visual, this)), Ui.Button("Spr_Sort", commands.Sort)),
            Ui.Section("Spr_Shape"), Ui.Wrap(Ui.Button("Spr_Pad", () => PadView.Show(visual, commands, this), "Spr_PadNote"), Ui.Button("Spr_Resize", () => SpriteShape.Resize(visual, commands, this), "Spr_ResizeNote")),
            Ui.Section("Spr_AddPictures"), Ui.Wrap(Ui.Lead(Ui.Button("Spr_AddLast", commands.AddLast)), Ui.Button("Spr_AddHere", commands.AddHere), Ui.Button("Spr_ReplacePicture", commands.ReplaceSelected, "Spr_ReplaceNote"),
                Ui.Button("Spr_ReplaceGroup", commands.ReplaceGroup, "Spr_ReplaceGroupNote"), Ui.Button("Spr_Export", () => commands.Export()),
                Ui.Button("Spr_ExportSame", () => commands.Export(true), "Spr_ExportSameNote"), Ui.Button("Spr_ExportTable", commands.ExportTable, "Spr_ExportTableNote"), Ui.Button("Spr_Build", commands.BuildFromTable, "Spr_BuildNote")),
            Ui.Section("Spr_Palette"), _colors, Ui.Wrap(Ui.Button("Spr_Share", commands.Share, "Spr_ShareNote"), Ui.Button("Spr_Unify", commands.Unify, "Spr_UnifyNote"), Ui.Button("Spr_Own", commands.MakeOwn, "Spr_OwnNote"),
                Ui.Button("Spr_LoadAct", commands.LoadAct, "Spr_LoadActNote"), Ui.Button("Spr_SaveAct", commands.SaveAct)));
        _body.Margin = new Thickness(10, 6, 8, 10);
        Content = Ui.Scroll(_body);
        visual.Switched += Refresh;
        visual.SpriteSelected += Refresh;
        visual.ActChanged += Refresh;
        Loc.Current.PropertyChanged += (_, _) => Refresh();
        Refresh();
    }

    private void Refresh()
    {
        _body.IsEnabled = _visual.Sprites is not null;
        var chosen = _visual.Sprites is { } doc ? doc.Selected.Select(i => doc.Items[i]).ToList() : [];
        int? Same(Func<Sprite, int> of) => chosen.Count > 0 && chosen.TrueForAll(s => of(s) == of(chosen[0])) ? of(chosen[0]) : null;
        _group.Show(Same(s => s.Group));
        _number.Show(Same(s => s.Number));
        _x.Show(Same(s => s.AxisX));
        _y.Show(Same(s => s.AxisY));
        if (_visual.Sprites?.CurrentSprite is not { } now) { _facts.Text = _colors.Text = ""; return; }
        _facts.Text = now.Image is { IsBroken: true, IsTrueColor: false } ? Loc.Current["Spr_Broken"] : Loc.Current.Format("Spr_Size", now.Image.Width, now.Image.Height, chosen.Count);
        _colors.Text = now.Image.IsTrueColor ? Loc.Current["Spr_TrueColor"] : (now.Palette.Place is { } place ? Loc.Current.Format("Spr_PaletteNo", place.Group, place.Number) + "\n" : "") + Loc.Current[now.IsCopy ? "Spr_IsCopy" : now.IsShared ? "Spr_IsShared" : "Spr_IsOwn"] + "\n" + Loc.Current[_visual.Sprites.ShowsAct(now) ? "Spr_Changes" : "Spr_Stays"];
    }
}
