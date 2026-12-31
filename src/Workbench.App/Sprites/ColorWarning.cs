using System.Windows;
using System.Windows.Controls;
using Workbench.Formats;

namespace Workbench.App.Sprites;

/// <summary>スプライトを差し込む前に、色がおかしくなるものがないかを調べて、たずねる。</summary>
internal static class ColorWarning
{
    /// <param name="items">差し込んだ後の並び。</param>
    /// <param name="added">その中の、差し込むものの場所。</param>
    /// <param name="follows">差し込むもののうち、試合で pal1〜pal12 の色に替わるはずのもの。</param>
    /// <param name="reduced">近い色に置き換えた画像の数。</param>
    /// <returns>差し込んでよいか。</returns>
    public static bool MayPlace(VisualContext visual, IReadOnlyList<Sprite> items, IEnumerable<int> added, Func<int, bool> follows, int reduced = 0)
    {
        if (visual.Settings is not { WarnColors: true } settings || visual.Sprites is not { } doc) return true;
        var lines = Find(doc, items, [.. added], follows, reduced);
        if (lines.Count == 0) return true;
        var isYes = false;
        var body = Ui.Stack([.. lines.Select(l => new TextBlock { Text = l.ToString(), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 10) })]);
        var ask = Ui.Text("Warn_Ask", "Section");
        (ask.TextWrapping, ask.Margin) = (TextWrapping.Wrap, new Thickness(0, 2, 0, 10));
        Ui.Fill(body, ask, Ui.Check("Warn_On", true, on => { settings.WarnColors = on; visual.SaveSettings?.Invoke(); }));
        var window = Ui.Dialog("Warn_Title", body, "Warn_Go", () => isYes = true, 540, 0, Application.Current.MainWindow, "Settings_Cancel");
        window.SizeToContent = SizeToContent.Height;
        window.ShowDialog();
        return isYes;
    }

    internal static List<Message> Find(SpriteDocument doc, IReadOnlyList<Sprite> items, HashSet<int> added, Func<int, bool> follows, int reduced)
    {
        // 保存する形に直した後で比べる。前の絵と色が違ってしまった共有の絵は、ここで自分の色を持つようになる。
        var after = SpriteFile.Arrange(items);
        var replaced = SpriteFile.Replaced(after).ToHashSet();
        var (changed, alone) = (0, 0);
        for (var i = 0; i < after.Count; i++)
        {
            var isReplaced = replaced.Contains(after[i].Palette);
            if (added.Contains(i)) { if (!isReplaced && follows(i)) alone++; }
            else if (isReplaced != doc.IsReplaced(items[i])) changed++;
        }
        List<Message> lines = [];
        if (reduced > 0) lines.Add(new("Warn_Reduced", reduced));
        if (alone > 0) lines.Add(new("Warn_Alone", alone));
        if (changed > 0) lines.Add(new("Warn_Changed", changed));
        return lines;
    }
}
