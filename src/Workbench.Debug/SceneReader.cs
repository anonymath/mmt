using System.Globalization;
using static Workbench.Debug.WinMugenLayout;

namespace Workbench.Debug;

/// <summary>
/// 1フレームの画面を、MUGENが描いたのと同じ順に描き直す。値の場所と順番は、WinMUGENの描画の命令を読んで合わせてある。
/// screen がない時は描かずに読むだけで、再現に要る場所をすべて記録に残すために使う。
/// </summary>
internal sealed class SceneReader(MemoryView memory, SceneCanvas? screen = null, SceneFiles? files = null)
{
    private sealed record Image(uint Pool, Block PoolHead, Block Palettes, uint Override);

    private readonly Dictionary<uint, Image?> _images = [];
    private readonly Dictionary<uint, ushort[]?> _palettes = [];
    private readonly Dictionary<uint, SceneSource> _sources = [];
    private Block _g;
    private SceneCanvas? _canvas;

    /// <summary>細かい画面 (640×480) では、320×240 で決めた位置をすべて2倍にする。</summary>
    private int _scale;
    private int _width, _height;

    private int G(int at) => _g.I32(at);
    private uint P(int at) => _g.U32(at);

    /// <returns>画面の大きさ。試合中でなければ null。</returns>
    public static (int Width, int Height)? SizeOf(MemoryView memory)
    {
        if (memory.Read(Scene.Screen, Scene.ScreenHeight + 4) is not { } s || memory.Read(memory.Pointer(GamePointer) + Scene.Mode, 4)?.I32(0) is not { } mode) return null;
        // 背景を別の紙に描いている間は、その紙の大きさになっている。
        var (width, height) = mode == 4 ? (640, 480) : (s.I32(Scene.ScreenWidth), s.I32(Scene.ScreenHeight));
        return width is > 0 and <= 4096 && height is > 0 and <= 4096 ? (width, height) : null;
    }

    /// <summary>MUGENがこのフレームの描画を飛ばしたか。その間、画面は前のまま残る。</summary>
    public static bool IsSkipped(MemoryView memory) => memory.Read(memory.Pointer(GamePointer) + Scene.Skip, 4)?.I32(0) is not (null or 0);

    /// <summary>描き直すための値も残してある記録か。前の版の「値だけ」にはない。</summary>
    public static bool IsKept(MemoryView memory) => memory.Read(memory.Pointer(memory.Pointer(GamePointer) + Scene.SpriteList), 8) is not null;

    public void Draw()
    {
        if (SizeOf(memory) is not { } size || memory.Read(memory.Pointer(GamePointer), Scene.Size) is not { } g) return;
        _canvas = screen;
        (_g, _width, _height, _scale) = (g, size.Width, size.Height, g.I32(Scene.Mode) == 4 ? 2 : 1);
        FindSources();

        var stopped = G(Scene.Skip) != 0;
        var colored = G(Scene.EnvColorTime);
        var bars = G(Scene.HasBars) != 0 && g.U8(Scene.NoBars) == 0 && (G(Scene.Intro) == 0 || G(Scene.IntroShown) != 0);
        if (!stopped && colored == 0)
        {
            _canvas?.Fill(0);
            if (g.U8(Scene.NoBackground) == 0) Behind();
        }
        if (bars) Bars(0);
        if (!stopped)
        {
            if (colored == 0)
            {
                if (g.U8(Scene.NoShadow) == 0) Shadows();
                Sparks(2);
            }
            if (colored > 0 && G(Scene.EnvColorUnder) != 0) _canvas?.Fill((ushort)G(Scene.EnvColor));
            Sprites();
            Effects(P(Game.ExplodPool), 1);
        }
        if (bars) Bars(1);
        if (!stopped)
        {
            if (g.U8(Scene.NoForeground) == 0) Background(1);
            Effects(P(Scene.SystemPool), null);
            if (colored > 0 && G(Scene.EnvColorUnder) == 0) _canvas?.Fill((ushort)G(Scene.EnvColor));
            Sparks(1);
            Effects(P(Game.ExplodPool), 2);
        }
        if (bars) Bars(2);
        if (!stopped) for (var side = 0; side < 2; side++) Combo(side);
    }

    // ---- 絵と色 ----

    /// <summary>読み込まれている絵の束ごとに、どのファイルのものか。</summary>
    private void FindSources()
    {
        void Add(uint image, SceneSource source) { if (ImageAt(image) is { } i) _sources.TryAdd(i.Pool, source); }
        foreach (var (data, def) in new CharacterList(memory).Defs()) Add(memory.Pointer(data + Scene.CharacterImage), new(SceneKind.Character, def));
        // β8までの記録には、登録の多いMUGENで、DEFの場所と絵の束の見出しが残っていない。今のアニメから束をたどり、名前で探す。
        for (var slot = 0; screen is not null && slot < Game.EntitySlots; slot++)
            if (memory.Read(P(Game.EntityTable + slot * 4), Entity.Size) is { } e && e.I32(Entity.Exists) != 0 && memory.Read(e.U32(Entity.Character), Entity.NameLength) is { } name
                && (ImageAt(memory.Pointer(e.U32(Entity.Character) + Scene.CharacterImage)) ?? ImageAt(memory.Pointer(e.U32(Entity.Anim) + 4))) is { } own)
                _sources.TryAdd(own.Pool, new(SceneKind.Named, EngineText.Ansi.GetString(name.Data).Split('\0')[0], own.PoolHead.I32(Pool.Count)));
        Add(memory.Pointer(P(Scene.Background) + Scene.BackgroundImage), new(SceneKind.Stage, Text(Scene.StageDef)));
        var motif = Text(Scene.MotifDef);
        Add(P(Scene.FightImage), new(SceneKind.Fight, motif));
        Add(P(Scene.EffectImage), new(SceneKind.Effects, motif));
        for (var i = 0; i < 10; i++)
            if (P(Scene.Fonts + i * 4) is not 0 and var font) Add(memory.Pointer(font + Scene.FontImage), new(SceneKind.Font, motif, i));
    }

    private string Text(int at)
    {
        var bytes = _g.Bytes(at, 260);
        var end = bytes.IndexOf((byte)0);
        return EngineText.Ansi.GetString(end < 0 ? bytes : bytes[..end]);
    }

    private Image? ImageAt(uint address)
    {
        if (_images.TryGetValue(address, out var known)) return known;
        return _images[address] = memory.Read(address, 0x18) is { } h && memory.Read(h.U32(0), Pool.Size) is { } pool && pool.I32(Pool.Stride) == Scene.PictureSize && memory.Read(h.U32(8), Pool.Size) is { } palettes
            ? new(h.U32(0), pool, palettes, h.U32(0x14)) : null;
    }

    private ushort[]? Palette(uint address)
    {
        if (_palettes.TryGetValue(address, out var known)) return known;
        return _palettes[address] = memory.Read(address + Scene.PaletteColors, 512) is { } b ? System.Runtime.InteropServices.MemoryMarshal.Cast<byte, ushort>(b.Data).ToArray() : null;
    }

    private uint PaletteOf(Image image, int number)
        => number >= 0 && number < image.Palettes.I32(Pool.Capacity) ? image.Palettes.U32(Pool.Items) + (uint)(number * image.Palettes.I32(Pool.Stride)) : 0;

    private Block? Picture(Image image, int index)
        => index >= 0 && index < image.PoolHead.I32(Pool.Capacity) ? memory.Read(image.PoolHead.U32(Pool.Items) + (uint)(index * Scene.PictureSize), Scene.PictureSize) : null;

    private void Sprite(uint handle, int index, float x, float y, float xs, float ys, float angle = 0, int blend = 0, int source = 256, int target = 256, uint palette = 0, bool opaque = false)
    {
        if (ImageAt(handle) is not { } image || Picture(image, index) is not { } p) return;
        var colors = Palette(palette != 0 ? palette : image.Override != 0 ? image.Override : PaletteOf(image, p.I32(0x30)));
        if (_canvas is null || colors is null) return;
        var (w, h) = (p.I32(0), p.I32(4));
        if (w is <= 0 or > 10000 || h is <= 0 or > 10000) return;
        if (blend is < 1 or > 3) blend = 0;
        if (files?.Pixels(_sources.GetValueOrDefault(image.Pool), index, w, h, image.PoolHead.I32(Pool.Count)) is { } pixels)
            _canvas.Sprite(pixels, p.I32(8), p.I32(12), colors, x, y, xs, ys, angle, (Blend)blend, source, target, 1, opaque);
        else if (blend == 0) _canvas.Sprite(SceneFiles.Frame(w, h), p.I32(8), p.I32(12), White, x, y, xs, ys, angle);
    }

    private static readonly ushort[] White = Colors(0xFFFF);
    private static ushort[] Colors(int color)
    {
        var colors = new ushort[256];
        Array.Fill(colors, (ushort)color);
        return colors;
    }

    /// <summary>グループと番号から、何枚目か。なければ -1。</summary>
    private int IndexOf(uint handle, int group, int number) => ImageAt(handle) is { } image ? IndexIn(image.PoolHead, group, number) : -1;

    private int IndexIn(Block pool, int first, int second)
    {
        var count = Math.Clamp(pool.I32(Pool.Capacity), 0, 65536);
        if (memory.Read(pool.U32(Pool.Index), count * Pool.EntrySize) is not { } keys) return -1;
        for (var at = 0; at < count * Pool.EntrySize; at += Pool.EntrySize)
            if (keys.I32(at) != 0 && keys.I32(at + 8) == first && keys.I32(at + 12) == second) return at / Pool.EntrySize;
        return -1;
    }

    private static int Sign(int flip, int bit) => (flip & bit) != 0 ? -1 : 1;
    private static int Round(double value) => (int)Math.Floor(value + 0.5);

    /// <summary>アニメの今のコマを描く。</summary>
    /// <param name="over">重ね方を差し替える時の、種類と濃さ。</param>
    private void Animation(uint address, int x, int y, float xs, float ys, int flip, (int Kind, int Source, int Target)? over = null)
    {
        if (memory.Read(address, 0x38) is { } a && a.I32(0x2C) >= 0 && memory.Read(a.U32(0x10), 0x28) is { } e)
            Frame(e, a.U32(4), a.I32(0x2C), x, y, xs, ys, flip, over ?? (a.I32(0x20), a.I32(0x24), a.I32(0x28)));
    }

    private void Frame(Block e, uint image, int index, int x, int y, float xs, float ys, int flip, (int Kind, int Source, int Target) over)
    {
        x += Round((double)Sign(flip, 1) * e.I32(0x10) * xs);
        y += Round((double)Sign(flip, 2) * e.I32(0x14) * ys);
        flip ^= e.I32(0x18) & 3;
        var (kind, source, target) = over;
        if (kind == -1) (kind, source, target) = (e.I32(0x1C), e.I32(0x20), e.I32(0x24));
        else (source, target) = (e.I32(0x20) * source >> 8, ((256 - target) * e.I32(0x24) >> 8) + target);
        Sprite(image, index, x, y, xs * Sign(flip, 1), ys * Sign(flip, 2), 0, kind, source, target);
    }

    // ---- キャラと飛び道具とexplod ----

    /// <summary>奥から順に並べ終わった絵。</summary>
    private void Sprites()
    {
        if (memory.Read(P(Scene.SpriteList), 8) is not { } list || memory.Read(list.U32(0), Pool.Size) is not { } pool) return;
        var count = pool.I32(Pool.Count);
        var (capacity, stride) = (pool.I32(Pool.Capacity), pool.I32(Pool.Stride));
        if (count <= 0 || count > capacity || capacity > 100_000 || stride != Scene.EntrySize || memory.Read(list.U32(4), count * 4) is not { } order) return;
        for (var i = 0; i < count; i++)
        {
            var at = order.I32(i * 4);
            if (at < 0 || at >= capacity || memory.Read(pool.U32(Pool.Items) + (uint)(at * stride), stride) is not { } s) continue;
            var flip = s.I32(0x34);
            var mode = s.I32(0x18);
            var (xs, ys) = mode == 1 ? (1f, 1f) : (s.F32(0x28), s.F32(0x2C));
            Sprite(s.U32(4), s.I32(8), s.I32(0x10), s.I32(0x14), xs * Sign(flip, 1), ys * Sign(flip, 2), mode == 3 ? s.F32(0x30) : 0, s.I32(0x1C), s.I32(0x20), s.I32(0x24), s.U32(0xC));
        }
    }

    private IEnumerable<(int At, Block Data)> EffectsIn(uint address)
    {
        if (memory.Read(address, 12) is not { } pool) yield break;
        int count = pool.I32(Explod.PoolCount), capacity = pool.I32(Explod.PoolCapacity), found = 0;
        if (count <= 0 || count > capacity || capacity > 1_000_000) yield break;
        const int step = 64;
        for (var start = 0; start < capacity && found < count; start += step)
        {
            var n = Math.Min(step, capacity - start);
            if (memory.Read(pool.U32(Explod.PoolItems) + (uint)(start * Explod.Size), n * Explod.Size) is not { } items) yield break;
            for (var at = 0; at < n * Explod.Size; at += Explod.Size)
            {
                if (items.I32(at + Explod.Active) == 0) continue;
                found++;
                yield return (at, items);
            }
        }
    }

    /// <param name="layer">null なら、まだ描いていないものすべて。</param>
    private void Effects(uint pool, int? layer)
    {
        foreach (var (at, e) in EffectsIn(pool))
            if ((layer is null || e.I32(at + 0x64) == layer) && e.I32(at + 8) == 0) Effect(e, at);
    }

    private void Effect(Block e, int at)
    {
        float x = e.F32(at + Explod.X), y = e.F32(at + Explod.Y), xs = e.F32(at + 0x44), ys = e.F32(at + 0x48);
        if (e.I32(at + 0x6C) != 0) (x, y) = (x - G(Game.CameraWhole), y - G(Game.CameraWhole + 4));
        if (e.I32(at + 0x70) != 0) (x, y) = (x - G(Scene.Shake), y - G(Scene.Shake + 4));
        if (G(Scene.Screens) is 4 or 5 or 6) (x, y, xs, ys) = (x * 2, y * 2, xs * 2, ys * 2);
        if (e.I32(at + 0xE0) != -1) _canvas?.Clip(e.I32(at + 0xD4), e.I32(at + 0xDC), e.I32(at + 0xD8), e.I32(at + 0xE0));
        var flip = e.I32(at + 0x68);
        switch (e.I32(at + 4))
        {
            case 1: Animation(e.U32(at + Explod.Anim), (int)x, (int)y, xs, ys, flip, (e.I32(at + 0x84), e.I32(at + 0x88), e.I32(at + 0x8C))); break;
            case 2: Sprite(e.U32(at + 0x90), e.I32(at + 0x94), x, y, xs * Sign(flip, 1), ys * Sign(flip, 2)); break;
            case 3: Letters(e.Bytes(at + 0xA4, 48).ToArray(), e.U32(at + 0x98), (int)x, (int)y, e.I32(at + 0xA0), e.I32(at + 0x9C)); break;
        }
        if (e.I32(at + 0xE0) != -1) _canvas?.ClipAll();
    }

    /// <summary>ヒットの火花と土煙。</summary>
    private void Sparks(int layer)
    {
        foreach (var (key, item) in Items(memory.Pointer(P(Scene.SparkList)), 0x4C))
        {
            if ((key & layer) == 0) continue;
            var x = (item.I32(0) - G(Game.CameraWhole) - G(Scene.Shake)) * _scale;
            var y = (item.I32(4) - G(Game.CameraWhole + 4) - G(Scene.Shake + 4)) * _scale;
            if (item.I32(0x14 + 0x2C) >= 0 && memory.Read(item.U32(0x14 + 0x10), 0x28) is { } e)
                Frame(e, item.U32(0x14 + 4), item.I32(0x14 + 0x2C), x, y, item.F32(0xC) * _scale, item.F32(0x10) * _scale, item.I32(8), (item.I32(0x14 + 0x20), item.I32(0x14 + 0x24), item.I32(0x14 + 0x28)));
        }
    }

    /// <summary>使用中の要素と、その検索用の1つ目の番号。</summary>
    private IEnumerable<(int Key, Block Item)> Items(uint address, int size)
    {
        if (memory.Read(address, Pool.Size) is not { } p) yield break;
        int count = p.I32(Pool.Count), capacity = p.I32(Pool.Capacity), stride = p.I32(Pool.Stride);
        if (count <= 0 || count > capacity || capacity > 100_000 || stride < size || memory.Read(p.U32(Pool.Index), capacity * Pool.EntrySize) is not { } index) yield break;
        for (var i = 0; i < capacity; i++)
            if (index.I32(i * Pool.EntrySize) != 0 && memory.Read(p.U32(Pool.Items) + (uint)(i * stride), size) is { } item) yield return (index.I32(i * Pool.EntrySize + 8), item);
    }

    // ---- 影 ----

    private readonly record struct Shade(uint Image, int Index, float X, float ReflectY, float ShadeY, float Xs, float ReflectYs, float ShadeYs, float Angle, float PosY, int Color, int Blend, int Source, int Target);

    private void Shadows()
    {
        if (G(Scene.ShadowOn) == 0) return;
        var entities = new List<Block>();
        for (var slot = Game.EntitySlots - 1; slot >= 0; slot--)
            if (memory.Read(P(Game.EntityTable + slot * 4), Entity.Size) is { } e && e.I32(Entity.Exists) != 0) entities.Add(e);
        double ground = G(Game.GroundY), cameraY = G(Game.CameraWhole + 4), shakeX = G(Scene.Shake), shakeY = G(Scene.Shake + 4);
        var squash = _g.F32(Scene.Shadow + 8);

        foreach (var e in entities)
        {
            if (e.U8(Entity.Flags + 4) != 0 || e.I32(0x198) == 0) continue;
            if (memory.Read(e.U32(Entity.Anim), 0x38) is not { } a || a.I32(0x2C) < 0 || memory.Read(a.U32(0x10), 0x28) is not { } c) continue;
            var (facing, edge, posY) = (e.I32(Entity.Facing), e.F32(Entity.EdgeScale), e.F32(Entity.PosY));
            float xs = e.F32(0x7C) * e.F32(0x134C) * edge, ys = e.F32(0x80) * e.F32(0x1350) * edge, down = e.I32(0x1C4) + c.I32(0x14);
            var x = c.I32(0x10) * (double)xs * facing + e.F32(0x1354) - shakeX;
            if (e.I32(Entity.HitShakeTime) > 0) x += (e.I32(Entity.Time) & 1) * facing;
            var flip = (facing != 1 ? 1 : 0) ^ c.I32(0x18) & 3;
            var reflect = ground - (down + posY) * (double)e.F32(0x80) * edge - _g.F32(Game.CameraY) + e.F32(0x1A4) - shakeY + 2 * e.I32(0xB0);
            var shade = (ys + 1) * (double)e.I32(0xB0) + ground + e.F32(0x1A4) - (down + posY) * (double)squash * ys - shakeY - cameraY;
            var angle = e.I32(0x1380) != 0 ? (int)(-facing * e.F32(0x137C)) : 0;
            Shadow(new(a.U32(4), a.I32(0x2C), (int)(x * _scale), (int)(reflect * _scale), (int)(shade * _scale), xs * Sign(flip, 1) * _scale, -Sign(flip, 2) * ys * _scale, -Sign(flip, 2) * ys * _scale, angle, posY,
                G(Scene.Shadow + 4), e.I32(0x1388), e.I32(0x138C), e.I32(0x1390)), squash);
        }
        foreach (var e in entities)
        {
            foreach (var (_, p) in Items(memory.Pointer(e.U32(Entity.ProjectilePool)), Projectile.Size))
            {
                if (p.I32(Projectile.Active) is < 1 or > 4 || p.I32(0x40) is 0 and var color || p.I32(0x284 + 0x2C) < 0 || memory.Read(p.U32(0x284 + 0x10), 0x28) is not { } c) continue;
                color = p.I32(0x40);
                var (facing, posY, down) = (p.I32(Projectile.Facing), p.F32(Projectile.Y), c.I32(0x14));
                float xs = p.F32(0x54) * p.F32(0x50), ys = p.F32(0x50) * p.F32(0x58);
                var flip = (facing != 1 ? 1 : 0) ^ c.I32(0x18) & 3;
                var x = c.I32(0x10) * (double)xs * facing + p.F32(0x5C) - shakeX;
                var reflect = ground - (down + posY) - cameraY + p.F32(0x4C) - shakeY;
                var shade = ground - (down + posY) * (double)squash * ys - cameraY + p.F32(0x4C) - shakeY;
                Shadow(new(p.U32(0x284 + 4), p.I32(0x284 + 0x2C), (int)(x * _scale), (int)(reflect * _scale), (int)(shade * _scale), xs * Sign(flip, 1) * _scale, -Sign(flip, 2) * ys * _scale, -Sign(flip, 2) * ys * _scale, 0, posY,
                    color == -1 ? G(Scene.Shadow + 4) : color, 0, 256, 0), squash);
            }
        }
        foreach (var (at, e) in EffectsIn(P(Game.ExplodPool)))
        {
            var color = e.I32(at + 0x74);
            if (color == 0 || memory.Read(e.U32(at + Explod.Anim), 0x38) is not { } a || a.I32(0x2C) < 0 || memory.Read(a.U32(0x10), 0x28) is not { } c) continue;
            float xs = e.F32(at + 0x44), ys = e.F32(at + 0x48), posY = e.F32(at + Explod.Y);
            var (inStage, flip, down) = (e.I32(at + 0x6C) != 0, e.I32(at + 0x68), c.I32(0x14));
            var x = (double)e.F32(at + Explod.X) - (inStage ? G(Game.CameraWhole) : 0) - shakeX + c.I32(0x10) * (double)xs * Sign(flip, 1);
            flip ^= c.I32(0x18) & 3;
            var reflect = ground - (posY - ground + down) - (inStage ? cameraY : 0) - shakeY;
            var shade = inStage ? ground - (posY - ground + down) * squash * ys - cameraY - shakeY
                : ground - (posY + cameraY - ground + down) * squash * ys - shakeY - cameraY;
            Shadow(new(a.U32(4), a.I32(0x2C), (int)(x * _scale), (int)(reflect * _scale), (int)(shade * _scale), xs * Sign(flip, 1) * _scale, -Sign(flip, 2) * ys * _scale, -Sign(flip, 2) * ys * _scale, 0,
                (float)(posY + (inStage ? 0 : cameraY) - ground), color == -1 ? G(Scene.Shadow + 4) : color, e.I32(at + 0x84), e.I32(at + 0x88), e.I32(at + 0x8C)), squash);
        }
    }

    private void Shadow(Shade s, float squash)
    {
        if (ImageAt(s.Image) is not { } image || Picture(image, s.Index) is not { } p) return;
        var own = Palette(image.Override != 0 ? image.Override : PaletteOf(image, p.I32(0x30)));
        if (_canvas is null || own is null || files?.Pixels(_sources.GetValueOrDefault(image.Pool), s.Index, p.I32(0), p.I32(4), image.PoolHead.I32(Pool.Count)) is not { } pixels) return;
        var reflection = G(Scene.Reflection);
        if (reflection > 0)
        {
            var (source, target) = (reflection, 256 - reflection);
            if (s.Blend == 3) (source, target) = (s.Source * source >> 8, target + (s.Target * (256 - target) >> 8));
            _canvas.Sprite(pixels, p.I32(8), p.I32(12), own, s.X, s.ReflectY, s.Xs, s.ReflectYs, s.Angle, Blend.AddAlpha, source, target);
        }
        var (strength, color, amount) = (G(Scene.Shadow), s.Color, s.Blend == 3 ? 256 - s.Target : 256);
        var (from, to) = (G(Scene.Shadow + 0xC), G(Scene.Shadow + 0x10));
        if (from < to)
        {
            if (s.PosY <= from) amount = 0;
            else if (s.PosY < to) amount = (int)((s.PosY - (double)from) * amount / (to - from));
        }
        if (amount < 256) (color, strength) = (SceneCanvas.Scale(color, amount), strength * amount >> 8);
        if (color == 0xFFFF || strength == 256)
        {
            _canvas.Sprite(pixels, p.I32(8), p.I32(12), Colors(0), s.X, s.ShadeY, s.Xs, s.ShadeYs, s.Angle, squash: squash);
            return;
        }
        if (color != 0) _canvas.Sprite(pixels, p.I32(8), p.I32(12), Colors(color), s.X, s.ShadeY, s.Xs, s.ShadeYs, s.Angle, Blend.Subtract, squash: squash);
        if (strength > 0) _canvas.Sprite(pixels, p.I32(8), p.I32(12), own, s.X, s.ShadeY, s.Xs, s.ShadeYs, s.Angle, Blend.AddAlpha, 0, 256 - strength, squash);
    }

    // ---- 背景 ----

    /// <summary>奥の背景は 320×240 の別の紙に描いてから、縦横2倍に写される。</summary>
    private void Behind()
    {
        if (_scale == 1 || memory.Read(Scene.DirectBackground, 4)?.I32(0) == 1) { Background(0); return; }
        var (width, height) = (_width, _height);
        (_width, _height) = (width / 2, height / 2);
        _canvas = screen is null ? null : new SceneCanvas(_width, _height);
        Background(0, 1);
        (_width, _height) = (width, height);
        if (_canvas is { } half) screen!.Double(half);
        _canvas = screen;
    }

    /// <param name="scale">決まった倍率で描く時に渡す。</param>
    private void Background(int layer, int? scale = null)
    {
        var address = P(Scene.Background);
        if (memory.Read(address, 0x60) is not { } bg) return;
        if (layer == 0 && bg.I32(0x48) != -1) _canvas?.Fill((ushort)((bg.I32(0x48) >> 3 & 31) << 11 | (bg.I32(0x4C) >> 2 & 63) << 5 | bg.I32(0x50) >> 3 & 31));
        foreach (var (_, e) in Items(bg.U32(0x30), 0xF8))
            if (e.I32(0x80) == layer && e.I32(0xB8) != 0 && e.I32(0xBC) != 0) Element(e, bg.U32(Scene.BackgroundImage), scale ?? e.I32(0x84));
        // 揺れで画面の外が見える所は黒くする。
        if (layer != 0 || G(Scene.Shake + 4) is 0 and var shake) return;
        shake = G(Scene.Shake + 4);
        if (shake > 0) _canvas?.Fill(0, _height - shake, _width - 1, _height - 1, 0);
        else _canvas?.Fill(0, 0, _width - 1, -1 - shake, 0);
    }

    private void Element(Block e, uint image, int scale)
    {
        if (e.I32(0x4C) != 0) _canvas?.Clip((e.I32(0x50) - e.I32(0x68)) * scale, (e.I32(0x58) - e.I32(0x6C)) * scale, (e.I32(0x54) - e.I32(0x68)) * scale, (e.I32(0x5C) - e.I32(0x6C)) * scale);
        var (x, y) = (_width / 2 + Round(e.F32(0x14) * scale), Round(e.F32(0x18) * scale));
        var type = e.I32(0);
        if (type == 1) { if (scale == 1) Floor(e, image); }
        else if (type is 0 or 3)
        {
            if (e.I32(0x2C) == 0 && e.I32(0x30) == 0) Piece(e, image, type, x, y, scale);
            else
            {
                (x, y) = (_width / 2 + e.I32(0xC) * scale, e.I32(0x10) * scale);
                var picture = type == 0 && ImageAt(image) is { } i ? Picture(i, e.I32(0xF4)) : null;
                var (ax, ay) = picture is { } p ? (p.I32(8) * scale, p.I32(12) * scale) : (0, 0);
                var (stepX, stepY) = type == 0 ? ((e.I32(0x3C) + e.I32(0x34)) * scale, (e.I32(0x40) + e.I32(0x34)) * scale) : (e.I32(0x34) * scale, e.I32(0x34) * scale);
                if (stepX <= 0) stepX = scale;
                if (stepY <= 0) stepY = scale;
                var (nx, ny) = (Tiles(e.I32(0x2C), ref x, ax, stepX), Tiles(e.I32(0x30), ref y, ay, stepY));
                for (var row = 0; row != ny && y - ay < _height; row++, y += stepY)
                    for (var (column, at) = (0, x); column != nx && at - ax < _width; column++, at += stepX) Piece(e, image, type, at, y, scale);
            }
        }
        _canvas?.ClipAll();
    }

    /// <returns>並べる数。画面の端まで続くなら -1。</returns>
    private static int Tiles(int tile, ref int at, int axis, int step)
    {
        if (tile != 1) return Math.Max(1, tile);
        at -= axis;
        if (at < -step || at > 0) at = at % step is > 0 and var over ? over - step : at % step;
        at += axis;
        return -1;
    }

    private void Piece(Block e, uint image, int type, int x, int y, int scale)
    {
        if (type == 3) Animation(e.U32(0xEC), x, y, scale, scale, 0);
        else if (e.I32(0x70) is 1) Sprite(image, e.I32(0xF4), x, y, scale, scale, 0, (int)Blend.Add);
        else if (e.I32(0x70) is 2) Sprite(image, e.I32(0xF4), x, y, 1, 1, 0, (int)Blend.Subtract);
        else if (e.I32(0x70) is 3) Sprite(image, e.I32(0xF4), x, y, scale, scale, 0, (int)Blend.AddAlpha, e.I32(0x74), e.I32(0x78));
        else if (e.I32(0x7C) == 1) Sprite(image, e.I32(0xF4), x, y, scale, scale);
        else Sprite(image, e.I32(0xF4), x, y, 1, 1, opaque: true);
    }

    /// <summary>奥行きに合わせて1行ずつ幅が変わる床。</summary>
    private void Floor(Block e, uint handle)
    {
        if (ImageAt(handle) is not { } image || Picture(image, e.I32(0xF4)) is not { } p || e.I32(0x90) is <= 0 and var squeeze) return;
        squeeze = e.I32(0x90);
        var colors = Palette(PaletteOf(image, p.I32(0x30)));
        var (w, h, tile) = (p.I32(0), p.I32(4), e.I32(0x2C) != 0);
        if (h is <= 0 or > 10000 || memory.Read(e.U32(0x9C), h * 4) is not { } widths || _canvas is null || colors is null
            || files?.Pixels(_sources.GetValueOrDefault(image.Pool), e.I32(0xF4), w, h, image.PoolHead.I32(Pool.Count)) is not { } pixels) return;
        var x = e.F32(0x14);
        if (tile && (x < -w || x > 0))
        {
            x = (int)x % w + (x - (int)x);
            if (x > 0) x -= w;
        }
        var opaque = e.I32(0x7C) != 1;
        if (opaque) colors = [.. colors];
        for (var (y, row, part) = (Round(e.F32(0x18) - p.I32(12) * 1000 / squeeze), 0, 500); y < _height && row < h; y++)
        {
            var width = widths.I32(row * 4);
            if (y >= 0 && width is > 0 and < 100_000)
            {
                var left = e.I32(0x88) == 0
                    ? (int)(((e.F32(0x98) - 1) * (row + 1) / h + 1) * x + (_width / 2 - p.I32(8)))
                    : (int)((x - widths.I32(0) / 2) * widths.I32(row * 4) / widths.I32(0) + _width / 2);
                var line = new byte[width];
                for (var i = 0; i < width; i++) line[i] = pixels.Data[row * w + (int)((long)i * w / width)];
                _canvas.Line(line, colors, left, y, tile ? width : 0, opaque);
            }
            part += squeeze;
            (row, part) = (row + part / 1000, part % 1000);
        }
    }

    // ---- 体力などの表示 ----

    private int L(int at) => at >= 0 && Scene.Layout + at <= Scene.Size - 4 ? _g.I32(Scene.Layout + at) : 0;

    /// <summary>1人の時、2人同時の時、勝ち抜きの時で、別々の決まりが並んでいる。</summary>
    private (int At, int Count) Team(int side, int single, int simul, int turns)
        => P(Game.EntityTable + 8 + side * 4) != 0 ? (simul, 3) : (G(Scene.TeamSize + side * Game.TeamStride) >= 2 ? turns : single, 1);

    private IEnumerable<(int Side, int Slot, int At)> Players(int single, int simul, int turns)
    {
        for (var side = 0; side < 2; side++)
        {
            var (at, count) = Team(side, single, simul, turns);
            for (var slot = side; slot < side + count; slot += 2) yield return (side, slot, at);
        }
    }

    private Block? Player(int slot) => memory.Read(P(Game.EntityTable + slot * 4), Entity.Size);

    private void Bars(int layer)
    {
        if (G(Scene.BarsHidden) != 0) return;
        for (var part = 0; part < 3; part++)
            foreach (var (_, slot, at) in Players(0x38, 0x498, 0xD58))
                Item(at + slot * 0x230 + 0x14 + part * 0x6C, L(at + slot * 0x230), L(at + slot * 0x230 + 4), layer);
        foreach (var (_, slot, at) in Players(0x38, 0x498, 0xD58))
        {
            if (Player(slot) is not { } e || e.I32(Entity.LifeMax) is 0 and var most) continue;
            most = e.I32(Entity.LifeMax);
            var o = at + slot * 0x230;
            var (left, right, back) = Range(o);
            var (life, lost) = (e.I32(0x168), e.I32(0x16C));
            var (now, before) = ((int)((long)(right - left) * life / most), (int)((long)(right - left) * lost / most));
            var start = Math.Min(life == 0 ? 0 : now + 1, before);
            if (lost > life)
            {
                if (back) _canvas?.Clip(right - before, 0, right - start, _height - 1);
                else _canvas?.Clip(left + start, 0, left + before, _height - 1);
                Item(o + 0x158, L(o), L(o + 4), layer);
            }
            if (life > 0)
            {
                if (back) _canvas?.Clip(right - now, 0, right, _height - 1);
                else _canvas?.Clip(left, 0, left + now, _height - 1);
                Item(o + 0x1C4, L(o), L(o + 4), layer);
            }
            _canvas?.ClipAll();
        }

        for (var part = 0; part < 3; part++)
            for (var side = 0; side < 2; side++) Item(0x162C + side * 0x230 + part * 0x6C, L(0x1618 + side * 0x230), L(0x161C + side * 0x230), layer);
        for (var side = 0; side < 2; side++)
        {
            var o = 0x1618 + side * 0x230;
            if (Player(side) is not { } e || (memory.Read(e.U32(Entity.PowerMaxPointer), 4)?.I32(0) ?? 0) is 0 and var most) continue;
            most = memory.Read(e.U32(Entity.PowerMaxPointer), 4)!.Value.I32(0);
            var (left, right, back) = Range(o);
            var width = (int)((long)(right - left + 1) * e.I32(0x180) / most);
            if (width <= 0) continue;
            if (back) _canvas?.Clip(right - width + 1, 0, right, _height - 1);
            else _canvas?.Clip(left, 0, left + width - 1, _height - 1);
            Item(o + 0x1C4, L(o), L(o + 4), layer);
            _canvas?.ClipAll();
        }
        for (var side = 0; side < 2; side++)
            Item(0x1A78 + side * 0x6C, L(0x1618 + side * 0x230), L(0x161C + side * 0x230), layer, text: Number((Player(side)?.I32(0x180) ?? 0) / 1000));

        for (var side = 0; side < 2; side++) Waiting(side, 0x2798 - 0x148, G(Scene.TeamSize + side * Game.TeamStride) - 1, layer);
        foreach (var (_, slot, at) in Players(0x1BA0, 0x1F30, 0x22C0)) Item(at + slot * 0xD8, L(at + 0x360 + slot * 4), L(at + 0x370 + slot * 4), layer);
        foreach (var (_, slot, at) in Players(0x1BA0, 0x1F30, 0x22C0).Reverse())
            if (Player(slot) is { } e) Item(at + slot * 0xD8 + 0x6C, L(at + 0x360 + slot * 4), L(at + 0x370 + slot * 4), layer, e.U32(0x13AC));
        for (var side = 0; side < 2; side++) Waiting(side, 0x2798 - 0xDC, G(Scene.TeamSize + side * Game.TeamStride), layer, faces: true);
        for (var side = 0; side < 2; side++) Waiting(side, 0x2798 - 0x70, G(Scene.TeamSize - 4 + side * Game.TeamStride), layer, always: true);

        foreach (var (_, slot, at) in Players(0x2900, 0x2C80, 0x3000)) Item(at + slot * 0x6C, L(at + 0x360 + slot * 4), L(at + 0x370 + slot * 4), layer);
        foreach (var (_, slot, at) in Players(0x2900, 0x2C80, 0x3000))
            if (Player(slot) is { } e && memory.Read(e.U32(Entity.Character) + 0x30, 47) is { } name) Item(at + 0x1B0 + slot * 0x6C, L(at + 0x360 + slot * 4), L(at + 0x370 + slot * 4), layer, text: name.Data);

        Item(0x3380, L(0x3458), L(0x345C), layer);
        Item(0x33EC, L(0x3458), L(0x345C), layer, text: G(Game.RoundTimeLeft) == -1 ? "o"u8.ToArray() : Number(G(Game.RoundTimeLeft) / Math.Max(1, L(0x3460))));

        const int icons = 0x3D1C, place = icons + 0x880;
        for (var side = 0; side < 2; side++)
        {
            var (wins, at) = (G(Game.Wins + side * 4), place + side * 4);
            if (wins > L(icons + 0x890)) { Item(icons + side * 0x6C, L(at - 0x10), L(at - 8), layer, text: Number(wins)); continue; }
            foreach (var kinds in new[] { Scene.WinIcons, Scene.WinIcons + 0x50 })
                for (var i = 0; i < Math.Min(wins, 10); i++)
                    if (G(kinds + side * 0x28 + i * 4) is not -1 and var kind) Item(icons + (kind + side * 9 + 2) * 0x6C, L(at - 0x10) + L(at) * i, L(at - 8) + L(at + 8) * i, layer);
        }
    }

    /// <summary>連続ヒット数。</summary>
    private void Combo(int side)
    {
        const int c = Scene.Combo - Scene.Layout;
        var state = Scene.ComboState + side * 0x18;
        var (left, hits, x, y) = (G(state), G(state + 0xC), G(state + 0x10), L(c + 4) * _scale);
        if (hits < 2) return;
        var (countFont, textFont, shake) = (P(Scene.Fonts + L(c + 0x10) * 4), P(Scene.Fonts + L(c + 0x1C) * 4), 0);
        if (L(c + 0x18) != 0) shake = (L(c + 0xC) - left) switch { 2 => 2, 1 or 3 or 5 or 7 => 1, _ => 0 };
        var words = _g.Bytes(Scene.Combo + 0x2C, 60).ToArray();
        words = EngineText.Ansi.GetBytes(EngineText.Ansi.GetString(words, 0, Math.Max(0, Array.IndexOf(words, (byte)0))).Replace("%i", hits.ToString(CultureInfo.InvariantCulture)).Replace("%d", hits.ToString(CultureInfo.InvariantCulture)));
        var number = Number(hits);
        var counted = L(c + 0x10) != -1;
        if (side == 0)
        {
            var width = counted ? number.Length * (memory.Read(countFont, 0x10)?.I32(8) ?? 0) : 0;
            Letters(words, textFont, x + width + L(c + 0x24), y + L(c + 0x28), 1, L(c + 0x20));
            if (counted) Letters(number, countFont, x + shake, y, 1, L(c + 0x14));
            return;
        }
        x = _width - x - 1;
        Letters(words, textFont, x, y + L(c + 0x28), -1, L(c + 0x20));
        if (counted && memory.Read(textFont, 0x81C) is { } f) Letters(number, countFont, x - WidthOf(f, words) - L(c + 0x24) - shake, y, -1, L(c + 0x14));
    }

    /// <summary>伸び縮みする範囲。back なら、右の端から減る向き。</summary>
    private (int Left, int Right, bool Back) Range(int at)
    {
        var (a, b) = ((L(at) + L(at + 8)) * _scale, (L(at) + L(at + 12)) * _scale);
        return a > b ? (b, a, true) : (a, b, false);
    }

    /// <summary>勝ち抜き戦で控えている人の顔。</summary>
    private void Waiting(int side, int item, int count, int layer, bool faces = false, bool always = false)
    {
        var team = side * Game.TeamStride;
        if (G(Scene.TeamSize + team) < 2 || !always && G(Scene.TeamKind) == 2 - side) return;
        var o = side * 0x158;
        var (x, y) = (L(0x2794 + o), L(0x2798 + o));
        for (var i = 0; i < Math.Min(count, 8); i++)
        {
            if (faces && i == G(Scene.TeamSize - 4 + team)) continue;
            var image = faces ? _g.U32(Scene.Layout + 0x45B0 + side * 16 + i * 4) : 0;
            if (!faces) Item(item + o, x, y, layer);
            else if (image != 0) Item(item + o, x, y, layer, image);
            (x, y) = (x + L(0x27A0 + o), y + L(0x27A4 + o));
        }
    }

    private static byte[] Number(int value) => System.Text.Encoding.ASCII.GetBytes(value.ToString(CultureInfo.InvariantCulture));

    /// <summary>fight.def に書かれた1つ分。</summary>
    private void Item(int at, int x, int y, int layer, uint image = 0, byte[]? text = null)
    {
        if (L(at + 0x20) != layer) return;
        var type = L(at);
        var scale = G(Scene.Screens) is 4 or 5 or 6 ? 2 : 1;
        (x, y) = (x + L(at + 0x18), y + L(at + 0x1C));
        if (type == 1)
        {
            // コマ送りの途中は、表示の一覧の方にある。
            foreach (var (i, e) in EffectsIn(P(Scene.SystemPool)))
                if (e.I32(i + Explod.OwnerId) == L(at + 0x24) && e.I32(i + Explod.Id) == L(at + 0x28)) { Effect(e, i); return; }
            // 1フレームで終わる絵は、描くたびに作り直されるので一覧に残らない。
            if (memory.Read(memory.Pointer(P(Scene.FightAnims)), Pool.Size) is not { } anims || IndexIn(anims, 0, L(at + 4)) is < 0 and var n) return;
            n = IndexIn(anims, 0, L(at + 4));
            if (memory.Read(memory.Pointer(anims.U32(Pool.Items) + (uint)(n * anims.I32(Pool.Stride))), Pool.Size) is not { } frames || memory.Read(frames.U32(Pool.Items), 0x28) is not { } first) return;
            if (image == 0) image = P(Scene.FightImage);
            Frame(first, image, IndexOf(image, first.I32(8), first.I32(0xC)), x * scale, y * scale, _g.F32(Scene.Layout + at + 0x34) * scale, _g.F32(Scene.Layout + at + 0x38) * scale, (L(at + 0x2C) == -1 ? 1 : 0) | (L(at + 0x30) == -1 ? 2 : 0), (-1, 256, 0));
            return;
        }
        if (type == 2)
        {
            if (image == 0) image = P(Scene.FightImage);
            Sprite(image, IndexOf(image, L(at + 4), L(at + 8)), x * scale, y * scale, _g.F32(Scene.Layout + at + 0x34) * scale * (L(at + 0x2C) == -1 ? -1 : 1), _g.F32(Scene.Layout + at + 0x38) * scale * (L(at + 0x30) == -1 ? -1 : 1));
        }
        else if (type == 3 && L(at + 4) is >= 0 and < 10 and var font)
            Letters(text ?? _g.Bytes(Scene.Layout + at + 0x3C, 47).ToArray(), P(Scene.Fonts + font * 4), x * scale, y * scale, L(at + 0xC), L(at + 8));
    }

    private static int WidthOf(Block font, byte c) => c == ' ' ? font.I32(8) : c < 128 ? font.I32(0x41C + c * 4) : 0;
    private static int WidthOf(Block font, byte[] text) => Math.Max(0, text.Sum(c => WidthOf(font, c) + font.I32(0x14)) - font.I32(0x14));

    /// <param name="align">0 は中央、1 は右へ、-1 は左へ伸びる。</param>
    /// <param name="bank">色の組。-1 なら既定。</param>
    private void Letters(byte[] text, uint font, int x, int y, int align, int bank)
    {
        if (memory.Read(font, 0x81C) is not { } f || ImageAt(f.U32(Scene.FontImage)) is not { } image || Picture(image, 0) is not { } p) return;
        var colors = Palette(PaletteOf(image, bank < 0 ? p.I32(0x30) : bank));
        if (_canvas is null || colors is null || files?.Pixels(_sources.GetValueOrDefault(image.Pool), 0, p.I32(0), p.I32(4), image.PoolHead.I32(Pool.Count)) is not { } pixels) return;
        var end = Array.IndexOf(text, (byte)0);
        if (end >= 0) text = text[..end];
        var (height, gap) = (f.I32(0xC), f.I32(0x14));
        var width = WidthOf(f, text);
        x += f.I32(0) + (align == 0 ? -(width >> 1) : align == -1 ? 1 - width : 0);
        y += 1 - height - f.I32(4);
        foreach (var c in text)
        {
            if (c is not (byte)' ' and < 128)
                for (var row = 0; row < Math.Min(height, pixels.Height); row++)
                {
                    var from = Math.Clamp(f.I32(0x20 + c * 4), 0, pixels.Width);
                    _canvas.Line(pixels.Data.AsSpan(row * pixels.Width + from, Math.Clamp(WidthOf(f, c), 0, pixels.Width - from)), colors, x, y + row, 0);
                }
            x += WidthOf(f, c) + gap;
        }
    }
}
