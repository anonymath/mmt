using System.IO;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using Workbench.App.Sprites;

namespace Workbench.App;

/// <summary>名前を付けて保存した作業の状態。</summary>
/// <param name="Characters">開いていたキャラのDEF。</param>
/// <param name="Current">その中で見ていたもの。</param>
/// <param name="Screen">元の窓に出していた画面。</param>
/// <param name="Settings">AppSettings から写した、MUGENの指定先、配置、色、記録の設定。</param>
public sealed record Workspace(string Name, List<string> Characters, string? Current, string Screen, JsonObject Settings)
{
    // 記録の上限は入れない。呼び出しただけで古い記録が消えないようにする。
    public static readonly string[] Names =
    [
        nameof(AppSettings.Engine), nameof(AppSettings.Windows), nameof(AppSettings.MainLayout), nameof(AppSettings.Floats), nameof(AppSettings.Homes), nameof(AppSettings.ScreenOrder), nameof(AppSettings.Panels), nameof(AppSettings.CodeLayout),
        nameof(AppSettings.IsLight), nameof(AppSettings.Colors), nameof(AppSettings.LightColors), nameof(AppSettings.Recording), nameof(AppSettings.RecordingFolder),
    ];

    [System.Text.Json.Serialization.JsonIgnore]
    public string? Engine => (string?)Settings[nameof(AppSettings.Engine)];
}

/// <summary>プリセットを呼び出し、消し、今の状態を保存する窓。</summary>
internal static class WorkspacesWindow
{
    /// <param name="take">今の状態を、この名前で写し取る。</param>
    /// <returns>呼び出すもの。なければ null。</returns>
    public static Workspace? Show(AppSettings settings, Func<string, Workspace> take, Action save, FrameworkElement owner)
    {
        Workspace? chosen = null;
        Window window = null!;
        var rows = Ui.Id(new Grid(), "PresetRows");
        foreach (var width in new[] { new GridLength(1, GridUnitType.Star), new(1, GridUnitType.Star), new(1, GridUnitType.Star), GridLength.Auto }) rows.ColumnDefinitions.Add(new ColumnDefinition { Width = width });
        var none = Ui.Text("Preset_None");
        none.Margin = new Thickness(0, 0, 0, 8);

        void ShowRows()
        {
            rows.Children.Clear();
            rows.RowDefinitions.Clear();
            none.Visibility = settings.Workspaces.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            rows.Visibility = settings.Workspaces.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
            Add(Ui.Text("Preset_Name"), Ui.Text("Preset_Characters"), Ui.Text("Preset_Engine"), new TextBlock());
            foreach (var one in settings.Workspaces)
            {
                var use = Ui.Lead(Ui.Id(Ui.Button("Preset_Use", () => { chosen = one; window.Close(); }), "PresetUse_" + one.Name));
                var remove = Ui.Id(Ui.Button("Preset_Remove", () =>
                {
                    if (!App.Ask(new Message("Preset_ConfirmRemove", one.Name))) return;
                    settings.Workspaces.Remove(one);
                    save();
                    ShowRows();
                }), "PresetRemove_" + one.Name);
                (use.Margin, remove.Margin) = (new Thickness(0, 0, 6, 0), default);
                Add(Cell(one.Name, one.Name), Cell(string.Join(", ", one.Characters.Select(Path.GetFileNameWithoutExtension)), string.Join("\n", one.Characters)),
                    Cell(Path.GetFileName(Path.GetDirectoryName(one.Engine)) ?? "", one.Engine), Ui.Wrap(use, remove));
            }

            static TextBlock Cell(string text, string? tip) => new() { Text = text, ToolTip = string.IsNullOrEmpty(tip) ? null : tip, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
        }

        void Add(params FrameworkElement[] cells)
        {
            var row = rows.RowDefinitions.Count;
            rows.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var line = new Border { BorderBrush = AppColors.Brush("RowLine"), BorderThickness = new Thickness(0, 0, 0, 1) };
            Grid.SetColumnSpan(line, cells.Length);
            Grid.SetRow(line, row);
            rows.Children.Add(line);
            for (var i = 0; i < cells.Length; i++)
            {
                var place = new Border { Child = cells[i], Padding = new Thickness(0, 5, i < cells.Length - 1 ? 12 : 0, 5) };
                Grid.SetRow(place, row);
                Grid.SetColumn(place, i);
                rows.Children.Add(place);
            }
        }

        var name = Ui.Id(new TextBox { MaxLength = 60, Margin = new Thickness(0, 0, 6, 0) }, "PresetName");
        name.SetBinding(FrameworkElement.TagProperty, Loc.Bind("Preset_NameHint"));
        name.SetBinding(System.Windows.Automation.AutomationProperties.NameProperty, Loc.Bind("Preset_NameHint"));
        var keep = Ui.Lead(Ui.Button("Preset_Save", () =>
        {
            var typed = name.Text.Trim();
            if (typed.Length == 0) { name.Focus(); return; }
            var at = settings.Workspaces.FindIndex(w => w.Name.Equals(typed, StringComparison.CurrentCultureIgnoreCase));
            if (at >= 0 && !App.Ask(new Message("Preset_ConfirmReplace", settings.Workspaces[at].Name))) return;
            if (at >= 0) settings.Workspaces[at] = take(typed); else settings.Workspaces.Add(take(typed));
            save();
            name.Text = "";
            ShowRows();
        }));
        (keep.Margin, keep.IsDefault) = (default, true);
        DockPanel.SetDock(keep, Dock.Right);
        var note = Ui.Text("Preset_Note");
        (note.TextWrapping, note.Margin) = (TextWrapping.Wrap, new Thickness(0, 8, 0, 0));
        var bottom = Ui.Stack(Ui.Section("Preset_SaveNow"), Ui.Fill(new DockPanel(), keep, name), note);
        DockPanel.SetDock(bottom, Dock.Bottom);
        ShowRows();
        window = Ui.Dialog("Preset_Title", Ui.Fill(new DockPanel(), bottom, Ui.Scroll(Ui.Stack(none, rows))), null, null, 680, 460, owner);
        window.ShowDialog();
        return chosen;
    }
}
