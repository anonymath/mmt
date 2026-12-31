using ICSharpCode.AvalonEdit.Document;
using Workbench.Formats;

namespace Workbench.App;

/// <summary>場面のファイルの書き換え。触らない行と注釈は、そのまま残す。</summary>
public static class StoryEdits
{
    /// <param name="value">null なら行を消す。</param>
    public static void Set(TextDocument document, CnsBlock block, string key, string? value)
    {
        if (value is null) { Remove(document, block, i => i.Key == key); return; }
        if (block.Item(key) is not null) { CommandEdits.Set(document, block, key, value); return; }
        // 同じ層の項目は並べて書く。
        var group = key.Split('.')[0] + ".";
        CommandEdits.Insert(document, block.Items.FindLast(i => i.Key.StartsWith(group))?.Line ?? block.LastLine, $"{key} = {value}");
    }

    /// <summary>重なっている行も含めて消す。1つ目だけを消すと、次の行が使われてしまう。</summary>
    private static void Remove(TextDocument document, CnsBlock block, Predicate<CnsItem> which)
    {
        foreach (var item in block.Items.FindAll(which).OrderByDescending(i => i.Line))
        {
            var line = document.GetLineByNumber(item.Line);
            document.Remove(line.Offset, line.TotalLength);
        }
    }

    public static void RemoveLayer(TextDocument document, StoryScene scene, int layer) => Remove(document, scene.Block, i => i.Key.StartsWith($"layer{layer}."));

    public static void AddLayer(TextDocument document, StoryScene scene, int layer, int anim, int x, int y)
    {
        var after = scene.Block.Items.FindLast(i => i.Key.StartsWith("layer"))?.Line ?? scene.Block.LastLine;
        CommandEdits.Insert(document, after, $"layer{layer}.anim = {anim}\nlayer{layer}.offset = {x},{y}");
    }

    /// <summary>場面を消す。次の場面が、消す場面の位置や背景色を引き継いでいた時は、次の場面に書き足して見え方を保つ。</summary>
    public static void RemoveScene(TextDocument document, StoryFile story, int at)
    {
        var scene = story.Scenes[at];
        if (at + 1 < story.Scenes.Count)
            foreach (var key in new[] { "clearcolor", "layerall.pos" })
                if (story.Scenes[at + 1].Block is var next && next.Item(key) is null && scene.Block.Value(key) is { Length: > 0 } value) CommandEdits.Insert(document, next.Line, $"{key} = {value}");
        CommandEdits.Remove(document, scene.Block.Line, scene.Block.LastLine);
    }

    /// <summary>場面の後ろに、新しい場面を足す。</summary>
    /// <param name="like">写す元。null なら空の場面。</param>
    public static void AddScene(TextDocument document, StoryFile story, int after, StoryScene? like)
    {
        var number = story.Scenes.Select(s => int.TryParse(s.Title, out var n) ? n : -1).DefaultIfEmpty(-1).Max() + 1;
        var body = "fadein.time = 15\nfadein.col = 0,0,0\nfadeout.time = 15\nfadeout.col = 0,0,0\nend.time = 120";
        if (like is not null)
        {
            var start = document.GetLineByNumber(like.Block.Line).EndOffset;
            body = document.GetText(start, document.GetLineByNumber(like.Block.LastLine).EndOffset - start).TrimStart('\r', '\n');
        }
        var line = after < story.Scenes.Count ? story.Scenes[after].Block.LastLine : story.Head?.LastLine ?? document.LineCount;
        CommandEdits.Insert(document, line, $"\n[Scene {number}]\n{body}");
    }

    /// <summary>絵1枚だけのアニメ。同じものがあれば、それを使う。</summary>
    public static int AnimOf(TextDocument document, StoryFile story, Sprite sprite)
    {
        if (story.Actions.Find(a => !a.IsIgnored && a.Frames is [{ Element: { X: 0, Y: 0, Flip.Length: 0, Blend.Length: 0 } e }] && (e.Group, e.Number) == (sprite.Group, sprite.Number)) is { } same) return same.Number;
        var number = story.Actions.Select(a => a.Number).DefaultIfEmpty(-1).Max() + 1;
        CommandEdits.Insert(document, document.LineCount, $"\n[Begin Action {number}]\n{sprite.Group},{sprite.Number}, 0,0, -1");
        return number;
    }

    /// <summary>新しい場面のファイルの中身。</summary>
    public static string NewFile(string sprites, Sprite? first) => $"[SceneDef]\nspr = {sprites}\nstartscene = 0\n\n[Scene 0]\nfadein.time = 15\nfadein.col = 0,0,0\nfadeout.time = 15\nfadeout.col = 0,0,0\nclearcolor = 0,0,0\nlayerall.pos = 0,0\n"
        .ReplaceLineEndings("\r\n") + (first is null ? "" : $"layer0.anim = 0\r\nlayer0.offset = {first.AxisX + (StoryPicture.Width - first.Image.Width) / 2},{first.AxisY + (StoryPicture.Height - first.Image.Height) / 2}\r\n") + "end.time = 180\r\n"
        + (first is null ? "" : $"\r\n[Begin Action 0]\r\n{first.Group},{first.Number}, 0,0, -1\r\n");
}
