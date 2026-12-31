using System.Windows;
using System.Windows.Controls;
using Workbench.Formats;

namespace Workbench.App.Sprites;

/// <summary>MUGENが決まった場面で使うアニメがそろっているかを調べ、足りないものを作る。</summary>
internal static class RequiredAnims
{
    /// <summary>番号と、場面の名前 (文字列の名前の後ろ)。</summary>
    private static readonly (int First, int Last, string Use)[] Needed =
    [
        (0, 0, "Stand"), (5, 6, "Turn"), (10, 12, "Crouch"), (20, 21, "Walk"), (40, 43, "Jump"), (47, 47, "Land"), (100, 100, "Run"), (105, 105, "Hop"), (120, 122, "GuardStart"), (130, 132, "Guard"), (140, 142, "GuardEnd"), (150, 152, "GuardHit"),
        (5000, 5002, "HitHigh"), (5005, 5007, "RecoverHigh"), (5010, 5012, "HitLow"), (5015, 5017, "RecoverLow"), (5020, 5022, "HitCrouch"), (5025, 5027, "RecoverCrouch"), (5030, 5030, "HitBack"), (5040, 5040, "AirRecover"), (5050, 5050, "Fall"), (5070, 5070, "Tripped"),
        (5080, 5080, "LieHit"), (5090, 5090, "LieBounce"), (5100, 5100, "GroundBounce"), (5110, 5110, "Lie"), (5120, 5120, "GetUp"), (5160, 5160, "Bounce"), (5170, 5170, "TripBounce"), (5200, 5200, "FallRecover"), (5210, 5210, "AirFallRecover"), (5300, 5300, "Dizzy"),
    ];

    private sealed record Row(int Number, string Use, string Result, bool IsMissing)
    {
        public override string ToString() => $"{Number} {Result}";
    }

    public static void Show(VisualContext visual, FrameworkElement owner)
    {
        if (visual.Anims is not { } anims) return;
        var list = Ui.Id(new ListBox(), "RequiredList");
        list.ItemTemplate = Ui.Template(() =>
        {
            var row = new FrameworkElementFactory(typeof(StackPanel));
            row.SetValue(StackPanel.OrientationProperty, Orientation.Horizontal);
            row.AppendChild(Ui.TextCell(nameof(Row.Number), 60, isBold: true));
            row.AppendChild(Ui.TextCell(nameof(Row.Use), 250));
            row.AppendChild(Ui.TextCell(nameof(Row.Result), 190, "Run"));
            return row;
        });
        List<Row> rows = [];
        var count = Ui.Plain("RequiredCount");
        void Check()
        {
            anims.Refresh();
            rows = [.. Needed.SelectMany(n => Enumerable.Range(n.First, n.Last - n.First + 1).Select(i => Look(i, n.Use)))];
            // 直すものを上に出す。
            list.ItemsSource = rows.OrderBy(r => r.Result.Length > 0 ? 0 : 1).ToList();
            count.Text = Loc.Current.Format("Req_Count", rows.Count(r => r.IsMissing), rows.Count(r => !r.IsMissing && r.Result.Length > 0));
        }
        Row Look(int number, string use)
        {
            var action = anims.Actions.Find(a => a.Number == number && !a.IsIgnored);
            var name = Loc.Current["Req_" + use];
            if (action is null) return new(number, name, Loc.Current["Req_Missing"], true);
            if (action.Frames.Count == 0) return new(number, name, Loc.Current["Req_Empty"], false);
            var lost = visual.Sprites is null ? 0 : action.Frames.Count(f => f.Element.Group >= 0 && visual.Sprites.Find(f.Element.Group, f.Element.Number) is null);
            return new(number, name, lost > 0 ? Loc.Current.Format("Req_NoPicture", lost) : "", false);
        }
        Check();
        list.SelectionChanged += (_, _) => { if (list.SelectedItem is Row { IsMissing: false } row) anims.SelectNumber(row.Number); };
        DockPanel.SetDock(count, Dock.Top);
        var note = Ui.Text("Req_Note");
        note.TextWrapping = TextWrapping.Wrap;
        note.Margin = new Thickness(0, 0, 0, 8);
        DockPanel.SetDock(note, Dock.Top);
        Ui.Dialog("Air_Required", Ui.Fill(new DockPanel(), note, count, list), "Req_Make", () =>
        {
            var missing = rows.Where(r => r.IsMissing).Select(r => r.Number).ToList();
            anims.AddAll([.. missing.Select(n => (n, Stand(anims), (string?)Needed.First(x => n >= x.First && n <= x.Last).Use))], anims.Actions.Count > 0 ? anims.Actions[^1].LastLine : anims.File.Document.LineCount);
            Check();
            return false; // 作った結果を見せる
        }, 600, 560, owner).ShowDialog();
    }

    /// <summary>作る時は、立ちアニメの1コマ目を仮の絵にする。</summary>
    private static IEnumerable<string> Stand(AirDocument anims)
    {
        var frame = anims.Actions.Find(a => a.Number == 0)?.Frames.FirstOrDefault();
        List<string> lines = [];
        if (frame?.Hurt is { Count: > 0 } hurt)
        {
            lines.Add($"Clsn2: {hurt.Count}");
            lines.AddRange(hurt.Select((b, i) => $" Clsn2[{i}] = {b.X1}, {b.Y1}, {b.X2}, {b.Y2}"));
        }
        lines.Add(AirBlock.Format((frame?.Element ?? new(0, 0, 0, 0, 1, "", "")) with { Time = 10 }));
        return lines;
    }
}
