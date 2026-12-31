using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Workbench.App.Sprites;
using Workbench.Formats;

namespace Workbench.App;

/// <summary>見ている画面の作業の一覧。選んだ所まで戻せる。画面を替えると、中身も替わる。</summary>
public sealed class HistoryWindow : Window
{
    private sealed record Row(HistoryEntry? Entry, FileCopy? Copy, string Time, string Title, string Detail, string Mark)
    {
        // 読み上げで使われる。
        public override string ToString() => $"{Time} {Title} {Detail} {Mark}";
    }

    private readonly Func<IHistoried?> _target;
    private readonly Func<IHistoried, FileBackup?> _backup;
    private readonly Func<IHistoried, List<HistoryEntry>> _past;
    private readonly TextBlock _name = new() { FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 6), TextTrimming = TextTrimming.CharacterEllipsis }, _empty = Ui.Plain();
    private readonly ListBox _list = Ui.Id(new ListBox { HorizontalContentAlignment = HorizontalAlignment.Stretch }, "HistoryList");
    private readonly Button _back;
    private (IHistoried? Target, int Version, string Language) _shown = (null, -1, "");

    /// <param name="backup">そのファイルの、保存した版の置き場所。</param>
    /// <param name="past">前に開いていた時の作業。</param>
    public HistoryWindow(Func<IHistoried?> target, Func<IHistoried, FileBackup?> backup, Func<IHistoried, List<HistoryEntry>> past)
    {
        (_target, _backup, _past) = (target, backup, past);
        (Style, Width, Height, MinWidth, MinHeight, ShowInTaskbar) = ((Style)FindResource("DarkWindow"), 400, 560, 300, 260, false);
        SetBinding(TitleProperty, Loc.Bind("His_Title"));
        _back = Ui.Button("His_Return", Return);
        _back.HorizontalAlignment = HorizontalAlignment.Left;
        _list.ItemTemplate = Ui.Template(() =>
        {
            var row = new FrameworkElementFactory(typeof(StackPanel));
            row.SetValue(MarginProperty, new Thickness(0, 3, 0, 3));
            var top = new FrameworkElementFactory(typeof(DockPanel));
            var mark = Ui.TextCell("Mark", brush: "Accent");
            mark.SetValue(DockPanel.DockProperty, Dock.Right);
            top.AppendChild(mark);
            top.AppendChild(Ui.TextCell("Time", 88, "SubFore"));
            top.AppendChild(Ui.TextCell("Title"));
            row.AppendChild(top);
            var detail = Ui.TextCell("Detail", brush: "SubFore");
            detail.SetValue(MarginProperty, new Thickness(88, 0, 0, 0));
            row.AppendChild(detail);
            return row;
        });
        _list.ItemContainerStyle = (Style)FindResource("ListItem");
        ScrollViewer.SetHorizontalScrollBarVisibility(_list, ScrollBarVisibility.Disabled);
        _list.SelectionChanged += (_, _) => ShowButton();
        _list.MouseDoubleClick += (_, _) => Return();
        var note = Ui.Text("His_WindowNote");
        (note.TextWrapping, note.Margin) = (TextWrapping.Wrap, new Thickness(0, 8, 0, 8));
        var bottom = Ui.Stack(note, _back);
        DockPanel.SetDock(_name, Dock.Top);
        DockPanel.SetDock(bottom, Dock.Bottom);
        Content = Ui.Fill(new DockPanel { Margin = new Thickness(12) }, _name, bottom, Ui.Fill(new Grid(), _list, _empty));
        // 見せる相手は、画面、キャラ、ファイル、色のどれを替えても変わる。知らせを全部つなぐより、時々比べる方が漏れない。
        var timer = new DispatcherTimer(TimeSpan.FromMilliseconds(250), DispatcherPriority.Background, (_, _) => Refresh(), Dispatcher);
        Closed += (_, _) => timer.Stop();
        Refresh();
    }

    private void Refresh()
    {
        var target = _target();
        var now = (target, target?.History.Version ?? 0, Loc.Current.Language);
        if (now == _shown) return;
        var moved = target != _shown.Target;
        _shown = now;
        _name.Text = target?.Name ?? "";
        _name.ToolTip = target?.Path;
        _empty.Text = target is null ? Loc.Current["His_None"] : "";
        List<Row> rows = [];
        if (target is not null)
        {
            var items = target.History.Items;
            for (var i = items.Count - 1; i >= 0; i--)
                rows.Add(new(items[i], null, $"{items[i].Time:HH:mm:ss}", items[i].What.ToString(), items[i].Detail, i == items.Count - 1 ? Loc.Current["His_Now"] : items[i].IsSaved ? Loc.Current["His_Saved"] : ""));
            var past = _past(target).ConvertAll(e => (e.Time, Row: new Row(e, null, e.TimeText, e.What.ToString(), e.Detail, e.IsSaved ? Loc.Current["His_Saved"] : "")));
            foreach (var copy in _backup(target)?.CopiesOf(target.Path) ?? [])
                past.Add((copy.Time, new(null, copy, $"{copy.Time:MM/dd HH:mm}", Loc.Current["His_File"], Loc.Current.Format("His_FileNote", copy.Length / 1000.0), "")));
            rows.AddRange(past.OrderByDescending(p => p.Time).Select(p => p.Row));
        }
        var chosen = moved ? null : _list.SelectedItem as Row;
        _list.ItemsSource = rows;
        if (chosen is not null) _list.SelectedItem = rows.Find(r => r.Entry is not null ? r.Entry == chosen.Entry : r.Copy?.Time == chosen.Copy?.Time);
        if (moved && rows.Count > 0) _list.ScrollIntoView(rows[0]);
        ShowButton();
    }

    private void ShowButton() => _back.IsEnabled = _list.SelectedItem is Row row && row.Entry != _shown.Target?.History.Items[^1];

    private void Return()
    {
        if (!_back.IsEnabled || _list.SelectedItem is not Row row || _shown.Target is not { } target) return;
        try
        {
            if (row.Entry is { } entry) target.ReturnTo(entry);
            else target.ReturnToFile(row.Copy!);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or SpriteFileException or NotSupportedException) { App.ShowProblem(new Message("Code_OpenFailed", target.Name, e.Message)); }
        Refresh();
    }
}
