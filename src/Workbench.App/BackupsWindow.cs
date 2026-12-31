using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using Microsoft.Win32;
using Workbench.App.Sprites;
using Workbench.Formats;

namespace Workbench.App;

/// <summary>キャラのバックアップの、たずねる窓と一覧の窓。</summary>
internal static class BackupsWindow
{
    /// <summary>「次からたずねない」は、どちらのボタンで閉じても効く。</summary>
    /// <returns>残すか。</returns>
    public static bool Ask(string name, BackupState state, AppSettings settings, Window owner)
    {
        var (isYes, never) = (false, false);
        Window window = null!;
        static TextBlock Line(string text, double under, bool isBold = false) => new() { Text = text, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, under), FontWeight = isBold ? FontWeights.SemiBold : FontWeights.Normal };
        var note = Ui.Plain("BackupNote");
        note.Text = (state.Last is { } last ? Loc.Current.Format("Bak_Last", $"{last:yyyy/MM/dd HH:mm}", state.Changed) : Loc.Current["Bak_First"]) + "\n" + Loc.Current.Format("Bak_Size", state.Count, state.Bytes / 1e6);
        note.Margin = new Thickness(0, 0, 0, 12);
        var yes = Ui.Lead(Ui.Button("Bak_Yes", () => { isYes = true; window.Close(); }));
        var no = Ui.Button("Bak_No", () => window.Close());
        (yes.IsDefault, no.IsCancel, yes.Margin, no.Margin) = (true, true, new Thickness(0, 0, 6, 0), default);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 10, 0, 0) };
        var body = Ui.Stack(Line(Loc.Current.Format("Bak_Opened", name), 4, true), Line(Loc.Current["Bak_Question"], 10), note, Ui.Check("Bak_Never", false, on => never = on), Ui.Fill(buttons, yes, no));
        body.Margin = new Thickness(18, 16, 18, 14);
        window = new Window { Style = (Style)Application.Current.Resources["DarkWindow"], Content = body, Width = 480, SizeToContent = SizeToContent.Height, ResizeMode = ResizeMode.NoResize, ShowInTaskbar = false, Owner = owner, WindowStartupLocation = WindowStartupLocation.CenterOwner };
        window.SetBinding(Window.TitleProperty, Loc.Bind("Bak_Title"));
        window.ShowDialog();
        if (never)
        {
            settings.AskBackup = false;
            try { settings.Save(); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } // 次に設定を書く時に入る
        }
        return isYes;
    }

    /// <param name="Def">今の状態を残す時に使うDEF。</param>
    private sealed record Place(string Name, string Def, string? Data, CharacterBackup Pack) { public override string ToString() => Name; }
    private sealed record Row(BackupEntry Entry, string Time, string Title, string Detail, string Mark) { public override string ToString() => $"{Time} {Title} {Detail} {Mark}"; }

    /// <param name="open">開いているキャラ。先頭を最初に見せる。</param>
    public static void Show(CharacterBackups backups, BackupLibrary library, string root, IReadOnlyList<OpenCharacter> open, Window owner)
    {
        var who = Ui.Id(new ComboBox { MinWidth = 200, Margin = Ui.Gap }, "BackupCharacter");
        var list = Ui.Id(new ListBox { HorizontalContentAlignment = HorizontalAlignment.Stretch, ItemContainerStyle = (Style)Application.Current.Resources["ListItem"] }, "BackupList");
        ScrollViewer.SetHorizontalScrollBarVisibility(list, ScrollBarVisibility.Disabled);
        list.ItemTemplate = Ui.Template(() =>
        {
            var row = new FrameworkElementFactory(typeof(StackPanel));
            row.SetValue(FrameworkElement.MarginProperty, new Thickness(0, 3, 0, 3));
            var top = new FrameworkElementFactory(typeof(DockPanel));
            var mark = Ui.TextCell("Mark", brush: "SubFore");
            mark.SetValue(DockPanel.DockProperty, Dock.Right);
            top.AppendChild(mark);
            top.AppendChild(Ui.TextCell("Time", 140));
            top.AppendChild(Ui.TextCell("Title"));
            row.AppendChild(top);
            var detail = Ui.TextCell("Detail", brush: "SubFore");
            detail.SetValue(FrameworkElement.MarginProperty, new Thickness(140, 0, 0, 0));
            detail.SetBinding(FrameworkElement.ToolTipProperty, new Binding("Detail") { Mode = BindingMode.OneWay });
            row.AppendChild(detail);
            return row;
        });
        var (empty, status) = (Ui.Text("Bak_None"), Ui.Plain("BackupStatus"));
        status.Margin = new Thickness(0, 8, 0, 0);
        var showsFiles = false;
        var version = 0;

        Button save = null!, take = null!, back = null!;
        save = Ui.Lead(Ui.Button("Bak_SaveNow", async () => { if (who.SelectedItem is Place p && await backups.Save(p.Def, p.Data)) ShowRows(); }));
        take = Ui.Button("Bak_TakeOut", async () =>
        {
            if (who.SelectedItem is not Place p || list.SelectedItem is not Row row) return;
            var dialog = new OpenFolderDialog { Title = Loc.Current["Bak_TakeOut"] };
            if (dialog.ShowDialog(owner) == true) await backups.TakeOut(p.Pack, row.Entry, dialog.FolderName);
        }, "Bak_TakeOutNote");
        back = Ui.Button("Bak_Return", async () => { if (who.SelectedItem is Place p && list.SelectedItem is Row row) { await backups.PutBack(p.Pack, row.Entry); ShowRows(); } }, "Bak_ReturnNote");
        var folder = Ui.Button("Bak_Folder", () => { Directory.CreateDirectory(root); App.Explore($"\"{root}\""); }, "Bak_FolderNote");

        void ShowState()
        {
            status.Text = backups.Status?.ToString() ?? "";
            who.IsEnabled = !backups.IsWorking;
            save.IsEnabled = !backups.IsWorking && who.SelectedItem is Place p && File.Exists(p.Def);
            take.IsEnabled = back.IsEnabled = !backups.IsWorking && list.SelectedItem is Row;
        }

        async void ShowRows()
        {
            var now = ++version;
            if (who.SelectedItem is not Place place) { empty.Visibility = Visibility.Visible; ShowState(); return; }
            List<BackupEntry> entries = [];
            try { entries = await Task.Run(place.Pack.Entries); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { App.ShowProblem(new Message("Bak_ReadFailed", e.Message)); }
            if (now != version) return;
            List<Row> rows = [];
            BackupEntry? before = null;
            foreach (var entry in entries)
            {
                var size = Loc.Current.Format("Bak_Count", entry.Files.Count, entry.Files.Sum(f => f.Length) / 1e6);
                if (entry.Kind == BackupKind.BeforeSave) { if (showsFiles) rows.Add(new(entry, $"{entry.Time:yyyy/MM/dd HH:mm:ss}", Loc.Current.Format("Bak_BeforeSave", Path.GetFileName(entry.Files[0].Name)), "", size)); continue; }
                var changed = before is null ? [] : entry.Files.Where(f => before.Find(f.Name)?.HasSame(f) != true).Concat(before.Files.Where(f => entry.Find(f.Name) is null)).ToList();
                rows.Add(new(entry, $"{entry.Time:yyyy/MM/dd HH:mm:ss}", Loc.Current["Bak_Whole"], before is null ? "" : Loc.Current.Format("Bak_Changed", CharacterBackups.Names(changed)), size));
                before = entry;
            }
            rows.Reverse();
            var chosen = (list.SelectedItem as Row)?.Entry.Time;
            list.ItemsSource = rows;
            empty.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            if (rows.Count > 0) list.SelectedIndex = Math.Max(0, rows.FindIndex(r => r.Entry.Time == chosen));
            ShowState();
        }

        async void ShowPlaces()
        {
            List<Place> places = [.. open.Select(c => new Place(c.Title, c.DefPath, c.DataFolder, backups.BackupOf(c.DefPath).Pack))];
            Fill();
            try
            {
                places.AddRange(await Task.Run(() => library.Packs().Where(k => !places.Exists(p => CodeWorkspace.Same(Path.GetFullPath(p.Pack.Path), Path.GetFullPath(k.Path))))
                    .Select(k => (Pack: k, Last: k.Entries().LastOrDefault())).Where(k => k.Last is not null)
                    .Select(k => new Place(Path.GetFileName(k.Last!.Folder), Path.Combine(k.Last.Folder, k.Last.Def), null, k.Pack)).OrderBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase).ToList()));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { App.ShowProblem(new Message("Bak_ReadFailed", e.Message)); }
            Fill();

            void Fill()
            {
                var chosen = who.SelectedItem;
                who.ItemsSource = places.ToList();
                who.SelectedItem = chosen ?? places.FirstOrDefault();
            }
        }

        who.SelectionChanged += (_, _) => { who.ToolTip = (who.SelectedItem as Place)?.Def; ShowRows(); };
        list.SelectionChanged += (_, _) => ShowState();
        var top = Ui.Wrap(Ui.Field("Bak_Character", who), Ui.Check("Bak_ShowFiles", false, on => { showsFiles = on; ShowRows(); }));
        var bottom = Ui.Stack(Ui.Wrap(save, take, back, folder), status);
        bottom.Margin = new Thickness(0, 10, 0, 0);
        DockPanel.SetDock(top, Dock.Top);
        DockPanel.SetDock(bottom, Dock.Bottom);
        (empty.HorizontalAlignment, empty.VerticalAlignment) = (HorizontalAlignment.Center, VerticalAlignment.Center);
        var window = Ui.Dialog("Bak_Title", Ui.Fill(new DockPanel(), top, bottom, Ui.Fill(new Grid(), list, empty)), null, null, 760, 520, owner);
        // 戻している途中で閉じて、書きかけのキャラを使わないようにする。
        window.Closing += (_, e) => e.Cancel = backups.IsWorking;
        backups.Changed += ShowState;
        window.Closed += (_, _) => backups.Changed -= ShowState;
        ShowPlaces();
        ShowState();
        window.ShowDialog();
    }
}
