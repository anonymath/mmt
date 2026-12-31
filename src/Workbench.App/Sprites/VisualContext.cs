using System.Windows;
using Workbench.Formats;

namespace Workbench.App.Sprites;

/// <summary>スプライトとアニメの画面が共有するもの。どちらの画面で選んでも、同じ絵と同じアニメを指す。</summary>
public sealed class VisualContext
{
    private SpriteDocument? _sprites;
    private AirDocument? _anims;
    private OpenCharacter? _character, _fitted;

    public VisualContext(CodeWorkspace code, Action<string> go)
    {
        (Code, Go) = (code, go);
        code.VisualsChanged += Connect;
        code.ActsChanged += RefreshLook;
    }

    public CodeWorkspace Code { get; }
    /// <summary>画面を替える。</summary>
    public Action<string> Go { get; }
    public StageLook Look { get; } = new();
    public SpriteDocument? Sprites => _sprites;
    public AirDocument? Anims => _anims;
    public OpenCharacter? Character => Code.Current;
    public List<Sprite> Clipboard { get; } = [];
    /// <summary>コピーしたアニメ。行は見出しの次から。</summary>
    public List<(int Number, string[] Lines, string? Name)> CopiedAnims { get; } = [];
    public AppSettings? Settings { get; init; }
    public Action? SaveSettings { get; init; }

    /// <summary>選んでいる pal1〜pal12。null ならSFFの中の色。</summary>
    public PaletteSlot? Slot { get; private set; }
    public (string Name, SpritePalette Colors)? Act => Slot is { Act: { } act } ? (Slot.Name, act.Colors) : null;

    /// <summary>別のキャラになった、または読み終えた。</summary>
    public event Action? Switched;
    public event Action? SpritesChanged;
    public event Action? SpriteSelected;
    public event Action? AnimsChanged;
    public event Action? AnimSelected;
    public event Action? ActChanged;

    /// <summary>絵まで読み終えるのを待つ。読めなければ理由を出す。</summary>
    public async Task<bool> Ready()
    {
        Code.OpenVisuals();
        var character = Character;
        while (character is { IsReadingSprites: true }) await Task.Delay(50);
        if (character != Character || character is null) return false;
        Connect();
        if (character.Sprites is not null && character.Anims is not null) return true;
        if ((character.SpriteProblem ?? character.AnimProblem) is { } problem) App.ShowProblem(problem);
        return false;
    }

    private void Connect()
    {
        if (_sprites is not null) { _sprites.Changed -= OnSprites; _sprites.SelectionChanged -= OnSprite; }
        if (_anims is not null) { _anims.Changed -= OnAnims; _anims.SelectionChanged -= OnAnim; }
        (_sprites, _anims) = (Code.Current?.Sprites, Code.Current?.Anims);
        if (_sprites is not null) { _sprites.Changed += OnSprites; _sprites.SelectionChanged += OnSprite; }
        if (_anims is not null) { _anims.Changed += OnAnims; _anims.SelectionChanged += OnAnim; }
        // 開いた時は、試合で1Pが使う色で見せる。
        if (Code.Current is { Palettes.Count: > 0 } now)
        {
            if (now != _character) (_character, Slot) = (now, now.Palettes.Find(p => p.Act is not null));
            else if (Slot is not null) Slot = now.Palettes.Find(p => p.Number == Slot.Number) ?? now.Palettes[^1];
        }
        else (_character, Slot) = (null, null);
        if (_sprites is not null && Code.Current != _fitted)
        {
            _fitted = Code.Current;
            // 立ちの1コマ目に合わせる。
            var stand = _anims?.Actions.FirstOrDefault(a => a.Number == 0)?.Frames.FirstOrDefault()?.Element;
            if ((stand is null ? _sprites.Find(0, 0) : _sprites.Find(stand.Group, stand.Number)) is { } sprite) Look.FitHeight = sprite.AxisY - (stand?.Y ?? 0);
        }
        Switched?.Invoke();
    }

    /// <summary>背景かACTの色が変わった。加算の見え方も変わる。</summary>
    public void RefreshLook() => ActChanged?.Invoke();

    private void OnSprites() => SpritesChanged?.Invoke();
    private void OnSprite() => SpriteSelected?.Invoke();
    private void OnAnims() => AnimsChanged?.Invoke();
    private void OnAnim() => AnimSelected?.Invoke();

    public void UseAct(string? name)
    {
        Slot = Character?.Palettes.Find(p => p.Name == name);
        ActChanged?.Invoke();
    }

    /// <summary>一度に変わることがある、このキャラの絵と色。</summary>
    public IReadOnlyCollection<ITurned> Editable => [.. new ITurned?[] { _sprites }.Concat(Character?.Acts ?? []).OfType<ITurned>()];
    /// <param name="near">今の画面で変えられるもの。</param>
    public void Undo(params ITurned?[] near) => Turns.Undo(near.OfType<ITurned>(), Editable);
    public void Redo(params ITurned?[] near) => Turns.Redo(near.OfType<ITurned>(), Editable);

    public SpritePalette ColorsOf(Sprite sprite) => _sprites?.ColorsOf(sprite, Act?.Colors) ?? sprite.Palette;

    /// <summary>コマ1つ分の絵。その番号の絵がなければ null。</summary>
    public StageLayer? LayerOf(AirElement e, double opacity = 1, bool? withBlend = null, AngleLook? look = null)
    {
        if (_sprites?.Find(e.Group, e.Number) is not { } sprite) return null;
        var colors = ColorsOf(sprite);
        if (withBlend ?? Look.ShowsBlend) colors = Pictures.Mix(colors, e.Mix, Look.Back);
        if (look is { IsOn: true } && Turned(sprite, colors, look, e.FlipX, e.FlipY) is { } turned) return turned with { X = e.X, Y = e.Y, Opacity = opacity };
        return Pictures.Of(sprite.Image, colors) is { } picture ? new(picture, e.X, e.Y, sprite.AxisX, sprite.AxisY, e.FlipX, e.FlipY, opacity) : null;
    }

    /// <summary>AngleDraw で変えた絵。大きくなりすぎる時は null。</summary>
    public static StageLayer? Turned(Sprite sprite, SpritePalette colors, AngleLook look, bool flipX = false, bool flipY = false) =>
        !sprite.Image.IsBroken && SpriteEdits.Turn(sprite, look, flipX, flipY) is { } t && Pictures.Of(t.Image, colors) is { } picture ? new(picture, 0, 0, t.AxisX, t.AxisY) : null;

    public void ShowSprite(int group, int number)
    {
        if (_sprites?.IndexOf(group, number) is >= 0 and var at) _sprites.Select([at], at);
    }

    /// <summary>アニメの画面へ移って、その番号を出す。まだ読んでいなければ読む。</summary>
    public void ShowAnim(int number)
    {
        Code.OpenVisuals();
        Connect();
        if (_anims is null) { if (Character?.AnimProblem is { } problem) App.ShowProblem(problem); return; }
        Go("air");
        if (!_anims.SelectNumber(number)) App.ShowProblem(new Message("Air_NoSuch", number));
    }

    /// <summary>AIRの本文を、編集画面で開く。</summary>
    public void ShowText()
    {
        if (_anims is not { } anims) return;
        anims.Refresh();
        Go("code");
        Code.GoTo(anims.File.Path, anims.Frame?.Line ?? anims.Current?.Line ?? 1);
    }

    public static void Say(string key, params object?[] values) => App.ShowProblem(new Message(key, values));
}
