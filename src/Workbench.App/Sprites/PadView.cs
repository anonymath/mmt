using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Workbench.Formats;

namespace Workbench.App.Sprites;

/// <summary>余白を足す窓。今のふちと、足した後のふちを、線で見せる。</summary>
internal static class PadView
{
    private const int Most = 4000;

    public static void Show(VisualContext visual, SpriteCommands commands, FrameworkElement owner)
    {
        if (visual.Sprites is not { CurrentSprite: { Image.IsBroken: false } now } doc) return;
        int[] added = new int[4];
        var picture = Ui.Id(new Picture(now, visual) { Margin = new Thickness(0, 4, 0, 8) }, "PadPicture");
        var (before, after) = (Ui.Plain("PadBefore"), Ui.Plain("PadAfter"));
        var (left, top, right, bottom) = SpriteEdits.Seen(now.Image);
        int[] empty = [left, top, now.Image.Width - 1 - right, now.Image.Height - 1 - bottom];
        void Refresh()
        {
            picture.Set(added);
            before.Text = Loc.Current.Format("Pad_Before", empty[0], empty[1], empty[2], empty[3], now.Image.Width, now.Image.Height);
            after.Text = Loc.Current.Format("Pad_After", empty[0] + added[0], empty[1] + added[1], empty[2] + added[2], empty[3] + added[3], now.Image.Width + added[0] + added[2], now.Image.Height + added[1] + added[3]);
        }
        var boxes = new NumberBox[4];
        NumberBox Box(string id, params int[] sides)
        {
            var box = Ui.Id(new NumberBox { Minimum = 0, Maximum = Most, IsLive = true }, id);
            box.Entered += v => Set(v);
            box.Stepped += by => Set(Math.Clamp(added[sides[0]] + by, 0, Most));
            void Set(int v) { foreach (var i in sides) { added[i] = v; boxes[i].Show(v); } if (sides.Length > 1) box.Show(v); Refresh(); }
            return box;
        }
        foreach (var (i, name) in new[] { "PadLeft", "PadTop", "PadRight", "PadBottom" }.Index()) (boxes[i] = Box(name, i)).Show(0);
        var all = Box("PadAll", 0, 1, 2, 3);
        Refresh();
        var top4 = Ui.Stack(Ui.Wrap(Ui.Field("Spr_Left", boxes[0]), Ui.Field("Spr_Top", boxes[1]), Ui.Field("Spr_Right", boxes[2]), Ui.Field("Spr_Bottom", boxes[3]), Ui.Field("Pad_All", all)), before, after);
        var note = Ui.Plain();
        note.Text = Loc.Current["Pad_Lines"] + "\n" + Loc.Current["Spr_PadNote"] + (doc.Selected.Length > 1 ? "\n" + Loc.Current.Format("Pad_Many", doc.Selected.Length) : "");
        DockPanel.SetDock(top4, Dock.Top);
        DockPanel.SetDock(note, Dock.Bottom);
        Ui.Dialog("Spr_Pad", Ui.Fill(new DockPanel(), top4, note, picture), "Spr_Apply", () => commands.Pad(added[0], added[1], added[2], added[3]), 620, 620, owner).ShowDialog();
    }

    /// <summary>実線は今のふち、破線は足した後のふち、点線は見えている所。</summary>
    internal sealed class Picture : FrameworkElement
    {
        private readonly Sprite _sprite;
        private readonly BitmapSource? _picture;
        private readonly Color _back;
        private int[] _added = new int[4];

        public Picture(Sprite sprite, VisualContext visual)
        {
            (_sprite, _picture, _back, ClipToBounds) = (sprite, Pictures.Of(sprite.Image, visual.ColorsOf(sprite)), visual.Look.Back, true);
            RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.NearestNeighbor);
        }

        public void Set(int[] added) { _added = [.. added]; InvalidateVisual(); }

        protected override void OnRender(DrawingContext dc)
        {
            dc.DrawRectangle(new SolidColorBrush(_back), null, new Rect(RenderSize));
            var (w, h) = (_sprite.Image.Width, _sprite.Image.Height);
            var (width, height) = (w + _added[0] + _added[2], h + _added[1] + _added[3]);
            const double Around = 26;
            var zoom = Math.Min((ActualWidth - Around * 2) / width, (ActualHeight - Around * 2) / height);
            if (zoom <= 0) return;
            // 1点の大きさがそろうよう、拡大は整数倍にする。
            zoom = zoom >= 1 ? Math.Min(8, Math.Floor(zoom)) : zoom;
            var outer = new Rect(Math.Round((ActualWidth - width * zoom) / 2), Math.Round((ActualHeight - height * zoom) / 2), width * zoom, height * zoom);
            var inner = new Rect(outer.X + _added[0] * zoom, outer.Y + _added[1] * zoom, w * zoom, h * zoom);
            var accent = AppColors.Of("Accent");
            dc.DrawGeometry(new SolidColorBrush(Color.FromArgb(90, accent.R, accent.G, accent.B)), null, new CombinedGeometry(GeometryCombineMode.Exclude, new RectangleGeometry(outer), new RectangleGeometry(inner)));
            if (_picture is not null) dc.DrawImage(_picture, inner);
            var (left, top, right, bottom) = SpriteEdits.Seen(_sprite.Image);
            Line(dc, new Rect(inner.X + left * zoom, inner.Y + top * zoom, (right - left + 1) * zoom, (bottom - top + 1) * zoom), new DashStyle([1, 3], 0), 1);
            Line(dc, inner, DashStyles.Solid, 1);
            if (outer != inner) Line(dc, outer, new DashStyle([5, 4], 0), 2);
            Point Middle(double x, double y) => new(x, y);
            Point[] at = [Middle((outer.X + inner.X) / 2, inner.Y + inner.Height / 2), Middle(inner.X + inner.Width / 2, (outer.Y + inner.Y) / 2), Middle((inner.Right + outer.Right) / 2, inner.Y + inner.Height / 2), Middle(inner.X + inner.Width / 2, (inner.Bottom + outer.Bottom) / 2)];
            for (var i = 0; i < 4; i++)
            {
                if (_added[i] == 0) continue;
                var text = new FormattedText("+" + _added[i], CultureInfo.InvariantCulture, FlowDirection.LeftToRight, new Typeface("Segoe UI"), 12, Brushes.White, VisualTreeHelper.GetDpi(this).PixelsPerDip);
                var box = new Rect(at[i].X - text.Width / 2 - 4, at[i].Y - text.Height / 2 - 1, text.Width + 8, text.Height + 2);
                dc.DrawRoundedRectangle(new SolidColorBrush(Color.FromArgb(200, 0, 0, 0)), null, box, 3, 3);
                dc.DrawText(text, new Point(box.X + 4, box.Y + 1));
            }
        }

        /// <summary>どんな色の上でも見えるよう、黒い線の上に白い線を引く。</summary>
        private static void Line(DrawingContext dc, Rect r, DashStyle dash, double thick)
        {
            r = new Rect(r.X - .5, r.Y - .5, r.Width + 1, r.Height + 1);
            dc.DrawRectangle(null, new Pen(new SolidColorBrush(Color.FromArgb(150, 0, 0, 0)), thick + 1), r);
            dc.DrawRectangle(null, new Pen(Brushes.White, thick) { DashStyle = dash, DashCap = PenLineCap.Flat }, r);
        }
    }
}
