namespace Workbench.App;

/// <param name="Size">「大きさ か 比率*:最小」。列では幅、欄では高さ。</param>
/// <param name="Title">見出しの文字列の名前。</param>
public sealed record PanelDef(string Size, string Title);

public sealed record ColumnDef(string Size, params PanelDef[] Panels);

/// <summary>画面の区切り方。縦の列を左から並べ、列ごとに欄を上から積む。</summary>
public sealed record ScreenDef(string Id, params ColumnDef[] Columns)
{
    /// <summary>この画面へ飛んだ時に見せる欄。</summary>
    public string Main => Columns.First(c => c.Size.Contains('*')).Panels[0].Title;

    public static readonly ScreenDef[] All =
    [
        new("def", new("240", new PanelDef("*", "Panel_Items")), new("*:420", new("1.3*", "Panel_FormFields"), new("1*", "Panel_Text")), new("260", new("1.3*", "Panel_Appearance"), new("1*", "Panel_DefChecks"))),
        new("story", new("*:420", new("2*:300", "Panel_Story"), new("1*:90", "Panel_StoryText")), new("372", new("2.4*:300", "Panel_Scene"), new(".6*:90", "Panel_StoryChecks"))),
        new("spr", new("250", new("1.2*:150", "Panel_SpriteList"), new("1*:150", "Panel_Numbers")), new("*:420", new PanelDef("*", "Panel_Sprite")), new("290", new("2.4*:260", "Panel_SpritePalette"), new("1*:150", "Panel_Angle"))),
        new("pal", new("250", new PanelDef("*", "Panel_Palettes")), new("*:420", new("*", "Panel_Preview"), new("205", "Panel_Colors")), new("300", new PanelDef("*", "Panel_Adjust"))),
        new("air", new("300", new("1*:240", "Panel_Anims"), new("1*", "Panel_Frames")), new("*:460", new("*:240", "Panel_Anim"), new("205", "Panel_Boxes")), new("240", new("*", "Panel_SpriteList"), new("152", "Panel_Blend"))),
        new("code", new("230", new PanelDef("*", "Panel_States")), new("*:400", new("*", "Panel_Code"), new("190:120", "Panel_Problems")), new("170", new PanelDef("*", "Panel_Controllers"))),
        new("cmd", new("320", new PanelDef("*", "Panel_Commands")), new("*:400", new("1*", "Panel_Input"), new("1*", "Panel_CommandText")), new("350", new("1*", "Panel_Priority"), new("1*", "Panel_Conditions"))),
        new("snd", new("330", new PanelDef("*", "Panel_SoundList")), new("*:400", new("*", "Panel_Wave"), new("130", "Panel_Checks")), new("300", new PanelDef("*", "Panel_UsedIn"))),
        new("run", new("430", new PanelDef("*", "Panel_QuickVs")), new("*:300", new PanelDef("*", "Panel_AutoMatch")), new("400", new PanelDef("*", "Panel_Results"))),
        new("dbg", new("320", new PanelDef("*", "Panel_Lists")), new("*:380", new("*", "Panel_Match"), new("130", "Panel_MatchLog")), new("430", new PanelDef("*", "Panel_Variables"))),
        new("rep", new("320", new("1.3*:330", "Panel_Recordings"), new("1*:170", "Panel_Lists")), new("*:380", new("*:200", "Panel_Replay"), new("296:110", "Panel_ReplayBar")), new("430", new("1.4*:200", "Panel_Variables"), new("1*:200", "Panel_Search"))),
        new("err", new("300", new PanelDef("*", "Panel_Errors")), new("*:420", new("1.1*", "Panel_Location"), new("1*", "Panel_Cause")), new("340", new("1.1*", "Panel_Before"), new("1*", "Panel_Others"))),
    ];
}
