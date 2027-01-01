using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using Workbench.Formats;

namespace Workbench.App.Sprites;

/// <summary>SFFの全部の絵を、画像と1枚の表 (CSV) に分け、表から並べ直す。</summary>
public static class SpriteTable
{
    private const string Head = "file,group,number,x,y,palette";

    public static bool IsTable(string path) => Path.GetExtension(path).Equals(".csv", StringComparison.OrdinalIgnoreCase);

    /// <summary>それぞれの絵のファイル名。写しは、元の絵と同じ名前。読めない絵は空。</summary>
    public static List<string> Files(IReadOnlyList<Sprite> items)
    {
        var known = new Dictionary<SpriteImage, string>();
        return [.. items.Select((s, i) => s.Image.IsBroken ? "" : s.IsCopy && known.TryGetValue(s.Image, out var name) ? name : known[s.Image] = $"{i:0000}_{s.Group}-{s.Number}.png")];
    }

    /// <summary>色はSFFの中のものを使う。表は、全部の画像を書き終えてから書く。</summary>
    public static void Write(string path, IReadOnlyList<Sprite> items)
    {
        SpritePalette? before = null;
        var (folder, files) = (Path.GetDirectoryName(Path.GetFullPath(path))!, Files(items));
        var text = new StringBuilder().AppendLine(Head);
        for (var i = 0; i < items.Count; i++)
        {
            var s = items[i];
            if (!s.IsCopy && files[i].Length > 0) ImageFiles.Save(Path.Combine(folder, files[i]), s, s.Palette);
            text.AppendLine($"{files[i]},{s.Group},{s.Number},{s.AxisX},{s.AxisY},{((s.IsCopy ? s.IsShared : ReferenceEquals(s.Palette, before)) ? "shared" : "own")}");
            if (!s.IsCopy) before = s.Palette;
        }
        // 表計算ソフトが文字コードを間違えないよう、BOMを付ける。
        SafeFile.Write(path, f => f.Write([.. Encoding.UTF8.Preamble, .. Encoding.UTF8.GetBytes(text.ToString())]), null);
    }

    /// <summary>読めない行があれば、何も作らずに理由を返す。</summary>
    public static (List<Sprite> Sprites, Message? Problem) Read(string path)
    {
        var folder = Path.GetDirectoryName(Path.GetFullPath(path))!;
        var lines = CharacterFiles.Split(TextFile.Decode(File.ReadAllBytes(path)));
        List<Sprite> sprites = [];
        var known = new Dictionary<string, Sprite>(StringComparer.OrdinalIgnoreCase);
        SpritePalette? before = null;
        for (var i = 0; i < lines.Length; i++)
        {
            // Excelは、欄を「"」で囲むことがある。
            var f = lines[i].Split(',').Select(x => x.Trim().Trim('"').Trim()).ToArray();
            if (f.All(x => x.Length == 0) || i == 0 && f[0].Equals("file", StringComparison.OrdinalIgnoreCase)) continue;
            var n = new short[4];
            if (f.Length < 6 || !Enumerable.Range(0, 4).All(k => short.TryParse(f[k + 1], out n[k])) || f[5].ToLowerInvariant() is not ("own" or "shared")) return ([], new("Spr_TableBad", i + 1, lines[i]));
            var made = new Sprite { Group = n[0], Number = n[1], AxisX = n[2], AxisY = n[3], Image = Blank, Palette = before ?? SpritePalette.Black, IsShared = before is not null };
            if (f[0].Length > 0 && known.TryGetValue(f[0], out var first)) { sprites.Add(made with { Image = first.Image, Palette = first.Palette, IsShared = first.IsShared, IsCopy = true }); continue; }
            if (f[0].Length > 0)
            {
                LoadedPicture p;
                try { p = ImageFiles.Load(Path.Combine(folder, f[0]))[0]; }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException or FileFormatException or InvalidDataException or OverflowException or ArgumentException or System.Runtime.InteropServices.COMException) { return ([], new("Spr_TableBad", i + 1, $"{f[0]}: {e.Message}")); }
                var isShared = f[5].Equals("shared", StringComparison.OrdinalIgnoreCase) && before is not null;
                var colors = isShared ? before! : p.Palette ?? ImageFiles.Reduce([p])!;
                // 画像を直して色の並びが変わった時は、共有する色の中の近い色に合わせる。
                var points = p.Palette is null || isShared && p.Colors is not null ? ImageFiles.Fit(p.Colors!, colors) : isShared && !p.Palette.IsSame(colors) ? SpriteEdits.Match(p.Indexes, p.Palette, colors) : p.Indexes;
                made = made with { Image = SpriteImage.Create(points, p.Width, p.Height), Palette = colors, IsShared = isShared };
                before = colors;
                known[f[0]] = made;
            }
            sprites.Add(made);
        }
        return sprites.Count == 0 ? ([], new("Spr_TableEmpty")) : (sprites, null);
    }

    /// <summary>SFF第2版では、同じ番号の絵が使っていた色の番号を引き継ぐ。</summary>
    public static List<Sprite> Placed(IReadOnlyList<Sprite> sprites, SpriteDocument doc)
    {
        var (known, taken) = (new Dictionary<SpritePalette, SpritePalette>(), new Dictionary<SpritePalette, SpritePalette>());
        foreach (var s in sprites)
        {
            if (known.ContainsKey(s.Palette)) continue;
            var old = doc.Find(s.Group, s.Number) is { Image.IsTrueColor: false } there ? there.Palette : null;
            if (old is null) known[s.Palette] = s.Palette;
            else if (taken.TryGetValue(old, out var first)) known[s.Palette] = first.IsSame(s.Palette) ? first : s.Palette;
            else known[s.Palette] = taken[old] = old.IsSame(s.Palette) ? old : old.Changed(s.Palette.Rgb);
        }
        return [.. sprites.Select(s => s with { Palette = known[s.Palette] })];
    }

    private static readonly SpriteImage Blank = SpriteImage.Create([0], 1, 1);
}

/// <summary>判定の枠の倍率と角度を、数で決める窓。</summary>
internal static class BoxShape
{
    public static void Show(VisualContext visual, AnimCommands commands, FrameworkElement owner)
    {
        if (!commands.HasTarget) return;
        int[] values = [100, 100, 0];
        NumberBox Value(int at, string id, int minimum, int maximum, int unit)
        {
            var box = Ui.Id(new NumberBox { Minimum = minimum, Maximum = maximum, Unit = unit }, id);
            box.Show(values[at]);
            box.Entered += v => values[at] = v;
            box.Stepped += by => box.Show(values[at] = Math.Clamp(values[at] + by * (unit == 1 ? 1 : 10), minimum, maximum));
            return box;
        }
        var around = Ui.Combo("ReshapeAround", ["Box_AroundAxis", "Box_AroundSelf"], 0);
        var note = Ui.Plain();
        note.SetBinding(TextBlock.TextProperty, Loc.Bind("Box_ReshapeNote"));
        Ui.Dialog("Box_Reshape", Ui.Stack(Ui.Wrap(Ui.Field("Angle_X", Value(0, "ReshapeX", 1, 1000, 100)), Ui.Field("Angle_Y", Value(1, "ReshapeY", 1, 1000, 100)), Ui.Field("Air_Angle", Value(2, "ReshapeAngle", -360, 360, 1))), Ui.Field("Box_Around", around), note), "Spr_Apply", () =>
        {
            commands.Reshape(values[0] / 100.0, values[1] / 100.0, values[2], around.SelectedIndex == 0);
            return true;
        }, 480, 230, owner).ShowDialog();
    }
}

/// <summary>大きさを、数で決める窓。</summary>
internal static class SpriteShape
{
    public static void Resize(VisualContext visual, SpriteCommands commands, FrameworkElement owner)
    {
        if (visual.Sprites is not { CurrentSprite.Image: { IsBroken: false } image } doc) return;
        NumberBox Side(string id, int value) { var box = Ui.Id(new NumberBox { Minimum = 1, Maximum = ushort.MaxValue }, id); box.Show(value); return box; }
        var (across, down, isKept, note) = (Side("ResizeWidth", image.Width), Side("ResizeHeight", image.Height), true, Ui.Plain("ResizeWay"));
        (int Width, int Height) size = (image.Width, image.Height);
        void Set(int width, int height)
        {
            size = (Math.Clamp(width, 1, ushort.MaxValue), Math.Clamp(height, 1, ushort.MaxValue));
            across.Show(size.Width);
            down.Show(size.Height);
            note.Text = Loc.Current.Format("Spr_ResizeWay", doc.Selected.Length, size.Width, size.Height);
        }
        void Wide(int v) => Set(v, isKept ? (int)Math.Round(v * (double)image.Height / image.Width) : size.Height);
        void Tall(int v) => Set(isKept ? (int)Math.Round(v * (double)image.Width / image.Height) : size.Width, v);
        across.Entered += Wide;
        down.Entered += Tall;
        across.Stepped += by => Wide(size.Width + by);
        down.Stepped += by => Tall(size.Height + by);
        Set(image.Width, image.Height);
        Ui.Dialog("Spr_Resize", Ui.Stack(Ui.Wrap(Ui.Field("Spr_Width", across), Ui.Field("Spr_Height", down), Ui.Check("Spr_KeepRatio", true, on => { isKept = on; if (on) Wide(size.Width); })), note), "Spr_Apply",
            () => commands.Resize(size.Width / (double)image.Width, size.Height / (double)image.Height), 460, 200, owner).ShowDialog();
    }
}
