namespace Workbench.Formats;

/// <summary>
/// 新しいキャラの仮の絵。手足の角度から人形を描く。ほかの作者の絵は使わない。
/// 角度は度。手足は真下が0で前が正、胴は真上が0で前が正。
/// </summary>
internal static class Mannequin
{
    private sealed record Pose(int Group, int Number, double Torso, double Head, (double Upper, double Lower) FarArm, (double Upper, double Lower) NearArm, (double Upper, double Lower) FarLeg, (double Upper, double Lower) NearLeg, double Lift = 0);

    private const int Outline = 1, Near = 2, Far = 5, Skin = 8, Belt = 11;
    private static readonly (double, double) Up1 = (55, 125), Up2 = (35, 115), Fold1 = (100, -25), Fold2 = (85, -40);

    // spr.txt の決まった番号は、相手の投げ技からも呼ばれる。
    private static readonly Pose[] Poses =
    [
        new(0, 0, 6, 0, Up1, Up2, (22, -4), (-14, -26)), new(0, 1, 9, 2, (52, 120), (32, 110), (27, -8), (-12, -32)),
        new(5, 0, 0, 0, (20, 90), (-10, 60), (6, -8), (-4, -18)), new(10, 0, 14, 0, Up1, Up2, (60, -20), (30, -50)), new(11, 0, 18, 0, Up1, Up2, Fold1, Fold2),
        new(20, 0, 6, 0, Up1, Up2, (30, 14), (-20, -36)), new(20, 1, 5, 0, Up1, Up2, (8, -4), (6, -50)), new(20, 2, 6, 0, Up1, Up2, (-20, -36), (30, 14)), new(20, 3, 5, 0, Up1, Up2, (6, -50), (8, -4)),
        new(41, 0, 4, -8, (110, 140), (90, 130), (40, -40), (10, -50)), new(41, 1, 10, 8, (80, 120), (60, 100), (20, -10), (-10, -40)),
        new(100, 0, 28, -10, (70, 150), (-60, 20), (55, -10), (-35, -75)), new(100, 1, 26, -10, (20, 100), (0, 80), (20, -50), (10, -20)), new(100, 2, 28, -10, (-60, 20), (70, 150), (-35, -75), (55, -10)), new(100, 3, 26, -10, (0, 80), (20, 100), (10, -20), (20, -50)),
        new(105, 0, -12, 6, (60, 110), (40, 100), (50, 10), (30, -20)),
        new(120, 0, -6, 6, (75, 165), (60, 160), (24, -6), (-16, -30)), new(121, 0, 6, 6, (75, 165), (60, 160), Fold1, Fold2), new(122, 0, 0, 6, (75, 165), (60, 160), (60, -30), (35, -50)),
        new(170, 0, 30, 30, (10, 5), (5, 0), (8, -4), (-6, -14)), new(180, 0, -4, -6, (170, 175), (-30, 60), (14, 2), (-12, -18)), new(195, 0, 4, 0, (90, 100), (-30, 60), (16, 0), (-12, -20)),
        new(200, 0, 0, 0, (60, 120), (-50, 60), (24, -4), (-18, -32)), new(200, 1, 18, -8, (30, 110), (92, 90), (32, -4), (-30, -34)),
        new(230, 0, -8, 4, Up1, (20, 90), (4, -8), (70, -30)), new(230, 1, -24, 14, (40, 110), (-20, 30), (-2, -10), (98, 94)),
        new(400, 0, 26, -8, (40, 110), (92, 90), Fold1, Fold2), new(430, 0, -8, 6, Up1, (-20, 40), Fold2, (88, 84)),
        new(600, 0, 24, 0, (40, 110), (64, 60), (50, -40), (20, -60)), new(630, 0, -6, 6, (60, 110), (-20, 40), (30, -60), (64, 60)),
        new(5000, 0, -8, -12, (30, 70), (10, 60), (20, -2), (-14, -24)), new(5000, 10, -16, -20, (20, 50), (0, 40), (26, 0), (-10, -24)), new(5000, 20, -26, -30, (40, 60), (-10, 20), (34, 4), (-4, -24)),
        new(5010, 0, 18, 8, (40, 90), (30, 80), (24, -4), (-16, -28)), new(5010, 10, 32, 14, (30, 80), (20, 70), (28, -8), (-14, -32)), new(5010, 20, 50, 20, (10, 60), (0, 50), (34, -10), (-10, -36)),
        new(5020, 0, 2, -10, (40, 80), (20, 70), Fold1, Fold2), new(5020, 10, -8, -18, (40, 70), (10, 50), Fold1, Fold2), new(5020, 20, -18, -26, (50, 70), (0, 30), Fold1, Fold2),
        new(5030, 0, -20, -10, (60, 80), (30, 50), (30, 0), (10, -20), 8), new(5030, 10, -45, -15, (80, 100), (50, 70), (50, 20), (30, 0), 20), new(5030, 20, 70, 20, (60, 80), (40, 60), (80, 60), (60, 40), 35),
        new(5030, 30, -85, -10, (130, 150), (100, 120), (85, 60), (70, 40), 40), new(5030, 40, -115, -10, (150, 170), (120, 140), (75, 50), (60, 30), 35), new(5030, 50, -140, -10, (170, 190), (140, 160), (60, 40), (45, 20), 25),
        new(5040, 0, -100, -5, (120, 100), (80, 60), (100, 80), (85, 60)), new(5040, 10, -90, 0, (-80, -88), (-70, -85), (90, 90), (88, 88)), new(5040, 20, -80, -15, (60, 90), (30, 60), (100, 60), (90, 50)),
        new(5060, 0, 0, -20, (150, 170), (-150, -170), (8, -10), (-6, -20), 20), new(5060, 10, 180, 0, (190, 200), (160, 170), (176, 186), (190, 200), 10),
        new(5070, 0, 25, 10, (60, 90), (30, 60), (-10, -40), (-25, -60), 10), new(5070, 10, 55, 10, (80, 100), (50, 80), (-40, -60), (-55, -80), 25), new(5070, 20, 88, 0, (100, 110), (80, 90), (-80, -90), (-88, -95), 35),
    ];

    public static List<Sprite> Sprites(SpritePalette palette)
    {
        List<Sprite> sprites = [];
        foreach (var pose in Poses)
        {
            var (pixels, size, axis) = Draw(pose, 1);
            var (left, top, right, bottom) = (size, size, 0, 0);
            for (var i = 0; i < pixels.Length; i++)
                if (pixels[i] != 0) (left, top, right, bottom) = (Math.Min(left, i % size), Math.Min(top, i / size), Math.Max(right, i % size + 1), Math.Max(bottom, i / size + 1));
            Add(pose.Group, pose.Number, pixels, size, left, top, right - left, bottom - top, axis.X - left, axis.Y - top);
        }
        // 顔の絵は、立ち姿の頭のあたりを切り取る。
        foreach (var (number, scale, width, height, headY) in new[] { (0, 1.2, 25, 25, 14), (1, 4.5, 120, 140, 60) })
        {
            var (pixels, size, axis) = Draw(Poses[0], scale);
            Add(9000, number, pixels, size, axis.X + (int)(4 * scale) - width / 2, axis.Y - (int)(90 * scale) - headY, width, height, 0, 0);
        }
        return sprites;

        void Add(int group, int number, byte[] pixels, int size, int left, int top, int width, int height, int axisX, int axisY)
        {
            var part = new byte[width * height];
            for (var y = 0; y < height; y++) Array.Copy(pixels, (top + y) * size + left, part, y * width, width);
            sprites.Add(new() { Group = group, Number = number, AxisX = axisX, AxisY = axisY, Image = SpriteImage.Create(part, width, height), Palette = palette, IsShared = sprites.Count > 0 });
        }
    }

    private static (byte[] Pixels, int Size, (int X, int Y) Axis) Draw(Pose pose, double scale)
    {
        var size = (int)(280 * scale);
        var pixels = new byte[size * size];
        List<(double X1, double Y1, double X2, double Y2, double Radius, int Color)> parts = [];
        var (neckX, neckY) = Go(0, 0, 180 - pose.Torso, 32);
        var (chestX, chestY) = Go(0, 0, 180 - pose.Torso, 27);
        void Limb(double x, double y, (double Upper, double Lower) bend, double length, double radius, int color, int end)
        {
            var (jointX, jointY) = Go(x, y, bend.Upper, length);
            var (endX, endY) = Go(jointX, jointY, bend.Lower, length);
            parts.Add((x, y, jointX, jointY, radius, color));
            parts.Add((jointX, jointY, endX, endY, radius - 0.8, color));
            var (tipX, tipY) = Go(endX, endY, end == Skin ? bend.Lower : bend.Lower + 80, end == Skin ? 1 : 5);
            parts.Add((endX, endY, tipX, tipY, radius - 0.5, end));
        }
        Limb(chestX, chestY, pose.FarArm, 17, 4, Far, Skin);
        Limb(0, 0, pose.FarLeg, 23, 5.5, Far, Belt);
        parts.Add((0, 0, chestX, chestY, 8, Near));
        parts.Add((0, 0, 0, 0, 7, Belt));
        Limb(0, 0, pose.NearLeg, 23, 6, Near, Belt);
        var (headX, headY) = Go(neckX, neckY, 180 - pose.Torso - pose.Head, 9);
        parts.Add((neckX, neckY, headX, headY, 3.5, Skin));
        parts.Add((headX, headY, headX, headY, 8.5, Skin));
        Limb(chestX, chestY, pose.NearArm, 17, 4.5, Near, Skin);

        // 一番低い所を地面に合わせる。
        var (centerX, floor) = (size / 2, (int)(220 * scale));
        var drop = floor / scale - pose.Lift - parts.Max(p => Math.Max(p.Y1, p.Y2) + p.Radius + 1);
        foreach (var part in parts) Capsule(part);
        // 目。向きがわかるようにする。
        var (eyeX, eyeY) = Go(headX, headY, 90 - pose.Torso - pose.Head, 4.5);
        Capsule((eyeX, eyeY - 1, eyeX, eyeY + 1, 0, Outline));
        return (pixels, size, (centerX, floor));

        static (double, double) Go(double x, double y, double angle, double length) => (x + Math.Sin(angle * Math.PI / 180) * length, y + Math.Cos(angle * Math.PI / 180) * length);

        void Capsule((double X1, double Y1, double X2, double Y2, double Radius, int Color) p)
        {
            for (var y = 0; y < size; y++)
                for (var x = 0; x < size; x++)
                {
                    var (px, py) = ((x + 0.5 - centerX) / scale, (y + 0.5) / scale - drop);
                    var (dx, dy) = (p.X2 - p.X1, p.Y2 - p.Y1);
                    var along = dx == 0 && dy == 0 ? 0 : Math.Clamp(((px - p.X1) * dx + (py - p.Y1) * dy) / (dx * dx + dy * dy), 0, 1);
                    var (nx, ny) = (px - p.X1 - dx * along, py - p.Y1 - dy * along);
                    var distance = Math.Sqrt(nx * nx + ny * ny);
                    if (distance > p.Radius + 1) continue;
                    var light = p.Radius == 0 ? 0 : (nx - ny) / p.Radius;
                    pixels[y * size + x] = (byte)(distance > p.Radius || p.Radius == 0 ? Outline : p.Color + (light > 0.35 ? 0 : light > -0.45 ? 1 : 2));
                }
        }
    }

    /// <summary>1〜15番は人形の色、16番からは、絵を描き足す時に使える色の見本。</summary>
    /// <param name="hue">服の色相。</param>
    public static SpritePalette Palette(double hue)
    {
        var rgb = new byte[SpritePalette.Size];
        void Set(int at, double h, double s, double v)
        {
            for (var i = 0; i < 3; i++)
            {
                var k = (new[] { 5, 3, 1 }[i] + h / 60) % 6;
                rgb[at * 3 + i] = (byte)Math.Round(255 * (v - v * s * Math.Clamp(Math.Min(k, 4 - k), 0, 1)));
            }
        }
        Set(0, 300, 1, 1);
        Set(Outline, 240, 0.4, 0.12);
        for (var i = 0; i < 3; i++)
        {
            Set(Near + i, hue, 0.55 + 0.12 * i, 0.95 - 0.2 * i);
            Set(Far + i, hue, 0.6 + 0.12 * i, 0.7 - 0.15 * i);
            Set(Skin + i, 28, 0.28 + 0.1 * i, 1 - 0.13 * i);
            Set(Belt + i, 220, 0.03 + 0.05 * i, 0.97 - 0.18 * i);
        }
        for (var i = 14; i < 16; i++) Set(i, 0, 0, i == 14 ? 1 : 0);
        for (var i = 0; i < 240; i++)
        {
            var (row, step) = (i / 10, i % 10);
            if (row == 23) Set(16 + i, 0, 0, (step + 0.5) / 10);
            else Set(16 + i, row * 360.0 / 23, step < 5 ? 1 : 1 - (step - 4) * 0.17, step < 5 ? (step + 1.5) / 6.5 : 1);
        }
        return new(rgb);
    }
}
