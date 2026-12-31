using System.Globalization;
using System.Text.RegularExpressions;

namespace Workbench.Formats;

/// <param name="Index">0〜9。大きいほど手前に出る。</param>
/// <param name="Anim">書かれていない、または数字でなければ null。何も出ない。</param>
public sealed record StoryLayer(int Index, int? Anim, int X, int Y, int Start);

/// <param name="IsWhite">本体は赤が128以上なら白、それより下なら黒にする。ほかの色は出せない (実測)。</param>
public sealed record StoryFade(int Time, bool IsWhite);

/// <summary>[Scene N] の1つ分。</summary>
public sealed partial class StoryScene
{
    /// <param name="before">1つ前の場面。layerall.pos と clearcolor は、書かれていなければ前の場面から続く (実測)。</param>
    internal StoryScene(CnsBlock block, string name, StoryScene? before)
    {
        (Block, Name) = (block, name);
        Title = CharacterFiles.SectionOf(block.Header)!["scene".Length..].Trim();
        Length = Whole("end.time");
        Position = Whole("layerall.pos") is { } x ? (x, Number("layerall.pos", 1)) : before?.Position ?? default;
        Back = Whole("clearcolor") is not null ? (Color(0), Color(1), Color(2)) : before?.Back ?? default;
        FadeIn = new(Math.Max(0, Whole("fadein.time") ?? 0), Number("fadein.col") >= 128);
        FadeOut = new(Math.Max(0, Whole("fadeout.time") ?? 0), Number("fadeout.col") >= 128);
        // layer10 より先は読まれない (実測)。
        Layers = [.. Enumerable.Range(0, MaxLayers).Where(i => block.Items.Exists(t => t.Key.StartsWith($"layer{i}.")))
            .Select(i => new StoryLayer(i, Whole($"layer{i}.anim"), Number($"layer{i}.offset"), Number($"layer{i}.offset", 1), Number($"layer{i}.starttime")))];

        byte Color(int at) => (byte)Math.Clamp(Number("clearcolor", at), 0, 255);
    }

    public const int MaxLayers = 10;

    public CnsBlock Block { get; }
    /// <summary>見出しの「scene」の後ろ。順番は、書かれた順で決まる (実測)。</summary>
    public string Title { get; }
    /// <summary>注釈から取った名前。</summary>
    public string Name { get; }
    /// <summary>end.time。null なら、このファイルは1場面も出ない (実測)。</summary>
    public int? Length { get; }
    public (int X, int Y) Position { get; }
    public (byte R, byte G, byte B) Back { get; }
    public StoryFade FadeIn { get; }
    public StoryFade FadeOut { get; }
    public IReadOnlyList<StoryLayer> Layers { get; }

    private int Number(string key, int at = 0) => Whole(key, at) ?? 0;
    private int? Whole(string key, int at = 0) => Block.Value(key)?.Split(',').ElementAtOrDefault(at) is { } text && Digits().Match(text) is { Success: true } m && int.TryParse(m.Value, CultureInfo.InvariantCulture, out var n) ? n : null;

    /// <summary>その項目の値が、数をコンマで並べたものか。空でもよい。</summary>
    public bool IsNumeric(string key) => Block.Value(key) is not { Length: > 0 } value || Array.TrueForAll(value.Split(','), v => Digits().IsMatch(v));

    [GeneratedRegex(@"^\s*[+-]?\d+")] private static partial Regex Digits();
}

/// <summary>オープニングとエンディングのファイル (ストーリーボード)。決まりは WinMUGEN で実測した (m0/tools/survey_story.py)。</summary>
public sealed class StoryFile
{
    public StoryFile(string[] lines)
    {
        CnsBlock? now = null;
        List<(CnsBlock Block, string Name)> scenes = [];
        for (var i = 0; i < lines.Length; i++)
        {
            if (CharacterFiles.SectionOf(lines[i]) is { } section)
            {
                Sections.Add(section);
                now = null;
                // 区画は1つ目だけが読まれる。
                if (section == "scenedef") { if (Head is null) Head = now = new(i + 1, false, null, lines[i], []); }
                else if (section.StartsWith("scene")) scenes.Add((now = new(i + 1, false, null, lines[i], []), CharacterMap.NameOf(lines, i)));
            }
            else if (now is not null && CharacterFiles.Code(lines[i]) is var code && code.IndexOf('=') is > 0 and var at) now.Items.Add(new(i + 1, code[..at].Trim().ToLowerInvariant(), code[(at + 1)..].Trim()));
        }
        foreach (var (block, name) in scenes) Scenes.Add(new(block, name, Scenes.LastOrDefault()));
        Actions = AirFile.Read(lines);
    }

    /// <summary>[SceneDef]</summary>
    public CnsBlock? Head { get; }
    /// <summary>書かれた順。本体もこの順に流す。</summary>
    public List<StoryScene> Scenes { get; } = [];
    public List<AirAction> Actions { get; }
    public HashSet<string> Sections { get; } = [];
    /// <summary>絵のファイル。この場面のファイルから見た名前。</summary>
    public string? Sprites => Head?.Value("spr")?.Split(' ', '\t')[0] is { Length: > 0 } name ? name : null;
    /// <summary>始まる場面。[Scene] の番号ではなく、上から数えた順番 (実測)。</summary>
    public int Start => int.TryParse(Head?.Value("startscene"), out var n) ? n : 0;

    public AirAction? Action(int number) => Actions.Find(a => a.Number == number && !a.IsIgnored);

    /// <param name="Rule">文の名前。画面側で Story_ を付ける。</param>
    /// <param name="Stops">MUGENが止まるか落ちる。</param>
    public sealed record Problem(int? Line, string Rule, bool Stops, params object[] Values);

    /// <summary>本体で止まる書き方と、出なくなる書き方。</summary>
    public List<Problem> Check()
    {
        List<Problem> found = [];
        if (Sprites is null) found.Add(new(Head?.Line, "NoSprites", false));
        if (Scenes.Count == 0) { found.Add(new(null, "NoScenes", false)); return found; }
        if (Start < 0 || Start >= Scenes.Count) found.Add(new(Head!.Item("startscene")!.Line, "BadStart", true, Start, Scenes.Count - 1));
        foreach (var scene in Scenes)
        {
            var items = scene.Block.Items;
            if (scene.Block.Item("end.time") is not { } end) found.Add(new(scene.Block.Line, "NoLength", false, scene.Title));
            else if (scene.Length is null) found.Add(new(end.Line, "BadLength", true, end.Value));
            foreach (var item in items.Where(i => (i.Key is "clearcolor" or "layerall.pos" || i.Key.StartsWith("layer") && i.Key.EndsWith(".offset")) && !scene.IsNumeric(i.Key))) found.Add(new(item.Line, "NotNumber", true, item.Key, item.Value));
            foreach (var again in items.GroupBy(i => i.Key).Where(g => g.Count() > 1)) found.Add(new(again.ElementAt(1).Line, "Twice", false, again.Key, again.First().Line));
            foreach (var item in items.Where(i => Regex.IsMatch(i.Key, @"^layer\d{2,}\."))) found.Add(new(item.Line, "TooManyLayers", false, item.Key));
            foreach (var layer in scene.Layers)
            {
                if (layer.Anim is not { } anim) continue;
                if (Action(anim) is not { } action) found.Add(new(scene.Block.Item($"layer{layer.Index}.anim")!.Line, "NoAnim", false, layer.Index, anim));
                else if (action.Frames.Count == 0) found.Add(new(action.Line, "EmptyAnim", false, anim));
            }
            if (scene.Block.Value("bg.name") is { Length: > 0 } back && !Sections.Contains(back.ToLowerInvariant() + "def")) found.Add(new(scene.Block.Item("bg.name")!.Line, "NoBack", false, back));
        }
        return [.. found.DistinctBy(p => (p.Line, p.Rule))];
    }
}

/// <summary>場面の、ある時の画面を作る。WinMUGEN の画面と比べて確かめた (m0/tools/verify_story.py)。</summary>
public sealed class StoryPicture(IReadOnlyList<Sprite> sprites)
{
    public const int Width = 320, Height = 240;
    private readonly Dictionary<(int, int), (Sprite Sprite, byte[] Pixels)?> _known = [];

    /// <summary>青、緑、赤、空きの順。</summary>
    public byte[] Screen { get; } = new byte[Width * Height * 4];

    /// <returns>出ている層と、その絵の場所。奥から手前の順。</returns>
    public List<(int Layer, int X, int Y, int Width, int Height)> Draw(StoryFile story, StoryScene scene, int tick)
    {
        List<(int, int, int, int, int)> shown = [];
        // フェードは、画面全体ではなく絵ごとの色に掛かり、その後で重なる。重なった時はフェードアウトだけが効く (実測)。
        var (fade, left) = scene.Length - tick is { } rest && rest < scene.FadeOut.Time ? (scene.FadeOut, Math.Max(0, rest)) : (scene.FadeIn, tick);
        var lights = new byte[256];
        for (var i = 0; i < 256; i++) lights[i] = (byte)(left >= fade.Time ? i : fade.IsWhite ? Math.Min(255, i + 255 * (fade.Time - left) / fade.Time) : i * left / fade.Time);
        for (var i = 0; i < Screen.Length; i += 4) (Screen[i], Screen[i + 1], Screen[i + 2]) = (lights[scene.Back.B], lights[scene.Back.G], lights[scene.Back.R]);
        foreach (var layer in scene.Layers)
        {
            if (tick < layer.Start || layer.Anim is not { } number || story.Action(number) is not { Frames.Count: > 0 } action) continue;
            var e = action.Frames[action.FrameAt(tick - layer.Start)].Element;
            if (Find(e.Group, e.Number) is not { } found) continue;
            var (sprite, pixels) = found;
            var (w, h) = (sprite.Image.Width, sprite.Image.Height);
            // 裏返す時は軸の点の真ん中で返る (survey_sprites.py)。
            var x = scene.Position.X + layer.X + e.X - (e.FlipX ? w - 1 - sprite.AxisX : sprite.AxisX);
            var y = scene.Position.Y + layer.Y + e.Y - (e.FlipY ? h - 1 - sprite.AxisY : sprite.AxisY);
            shown.Add((layer.Index, x, y, w, h));
            var (source, below, isSubtract) = e.Mix;
            var rgb = sprite.Palette.Rgb;
            for (var row = Math.Max(0, -y); row < h && y + row < Height; row++)
                for (var column = Math.Max(0, -x); column < w && x + column < Width; column++)
                {
                    var color = pixels[(e.FlipY ? h - 1 - row : row) * w + (e.FlipX ? w - 1 - column : column)] * 3;
                    if (color == 0) continue;
                    var to = ((y + row) * Width + x + column) * 4;
                    for (var c = 0; c < 3; c++)
                    {
                        ref var under = ref Screen[to + 2 - c];
                        under = (byte)Math.Clamp(isSubtract ? under - lights[rgb[color + c]] : (lights[rgb[color + c]] * source + under * below) / 256, 0, 255);
                    }
                }
        }
        return shown;
    }

    private (Sprite Sprite, byte[] Pixels)? Find(int group, int number)
    {
        if (_known.TryGetValue((group, number), out var known)) return known;
        var sprite = sprites.FirstOrDefault(s => s.Group == group && s.Number == number);
        return _known[(group, number)] = sprite is { Image.IsBroken: false } ? (sprite, sprite.Image.Pixels()) : null;
    }
}
