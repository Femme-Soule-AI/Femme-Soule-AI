using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Companion.Core;

/// <summary>
/// Заглушка персонажа, чтобы приложение запускалось без ассетов.
/// Рисует простое существо с покачиванием, приседанием и «ртом».
/// </summary>
internal static class PlaceholderArt
{
    public static BitmapSource Render(int w, int h, string kind, int index, int count)
    {
        var visual = new DrawingVisual();

        using (var dc = visual.RenderOpen())
        {
            var phase = count <= 1 ? 0.0 : (double)index / count;

            var bob = Math.Sin(phase * Math.PI * 2) * (h * 0.012);
            var squash = 1.0;

            if (kind == "click")
                squash = 1.0 - 0.10 * Math.Sin(phase * Math.PI);

            if (kind == "talk")
                bob += Math.Sin(phase * Math.PI * 6) * (h * 0.004);

            var cx = w / 2.0;
            var cy = h * 0.66 + bob;
            var r = Math.Min(w, h) * 0.26 * squash;

            // тень
            dc.DrawEllipse(new SolidColorBrush(Color.FromArgb(55, 0, 0, 0)), null,
                new Point(cx, h * 0.93), r * 0.95, r * 0.16);

            // тело
            var body = new LinearGradientBrush(
                Color.FromRgb(0xFF, 0x5C, 0x7A),
                Color.FromRgb(0xA8, 0x25, 0x48),
                new Point(0, 0), new Point(0, 1));

            dc.DrawEllipse(body, null, new Point(cx, cy), r, r * 1.02);

            // голова
            var headY = cy - r * 0.88;
            dc.DrawEllipse(body, null, new Point(cx, headY), r * 0.80, r * 0.74);

            // глаза
            var eyeY = headY - r * 0.06;
            var eyeDx = r * 0.30;
            var blinking = kind == "idle" && index % 12 == 0;

            if (blinking)
            {
                var lidPen = new Pen(new SolidColorBrush(Color.FromRgb(0x2A, 0x0A, 0x12)), r * 0.055);
                dc.DrawLine(lidPen, new Point(cx - eyeDx - r * 0.14, eyeY), new Point(cx - eyeDx + r * 0.14, eyeY));
                dc.DrawLine(lidPen, new Point(cx + eyeDx - r * 0.14, eyeY), new Point(cx + eyeDx + r * 0.14, eyeY));
            }
            else
            {
                var white = new SolidColorBrush(Color.FromRgb(0xF6, 0xF2, 0xF4));
                var pupil = new SolidColorBrush(Color.FromRgb(0x24, 0x08, 0x10));

                dc.DrawEllipse(white, null, new Point(cx - eyeDx, eyeY), r * 0.17, r * 0.19);
                dc.DrawEllipse(white, null, new Point(cx + eyeDx, eyeY), r * 0.17, r * 0.19);

                var look = Math.Sin(phase * Math.PI * 2) * r * 0.03;
                dc.DrawEllipse(pupil, null, new Point(cx - eyeDx + look, eyeY + r * 0.02), r * 0.085, r * 0.11);
                dc.DrawEllipse(pupil, null, new Point(cx + eyeDx + look, eyeY + r * 0.02), r * 0.085, r * 0.11);
            }

            // рот
            var mouthBrush = new SolidColorBrush(Color.FromRgb(0x2A, 0x0A, 0x12));
            var mouthY = headY + r * 0.34;

            if (kind == "talk")
            {
                var open = 0.35 + 0.65 * Math.Abs(Math.Sin(phase * Math.PI * 5));
                dc.DrawEllipse(mouthBrush, null, new Point(cx, mouthY), r * 0.13, r * 0.07 * open + r * 0.02);
            }
            else
            {
                var pen = new Pen(mouthBrush, r * 0.05) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
                var geometry = new StreamGeometry();
                using (var ctx = geometry.Open())
                {
                    ctx.BeginFigure(new Point(cx - r * 0.16, mouthY), false, false);
                    ctx.ArcTo(
                        new Point(cx + r * 0.16, mouthY),
                        new Size(r * 0.16, r * 0.12),
                        0,
                        false,
                        SweepDirection.Clockwise,
                        true,
                        false);
                }

                geometry.Freeze();
                dc.DrawGeometry(null, pen, geometry);
            }
        }

        var target = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
        target.Render(visual);
        target.Freeze();
        return target;
    }
}
