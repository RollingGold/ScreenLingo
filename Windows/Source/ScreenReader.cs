using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Threading;
using System.Threading.Tasks;

namespace ScreenLingo
{
    internal sealed class ScreenLine
    {
        internal readonly string Text;
        internal readonly Rectangle Bounds;

        internal ScreenLine(string text, Rectangle bounds)
        {
            Text = text;
            Bounds = bounds;
        }
    }

    internal interface IScreenOcr : IDisposable
    {
        Task<ScreenLine[]> RecognizeAsync(Bitmap bitmap, Rectangle area, CancellationToken token);
    }

    internal static class ScreenReader
    {
        internal static Bitmap Capture(Rectangle area)
        {
            var bitmap = new Bitmap(area.Width, area.Height, PixelFormat.Format32bppRgb);
            try
            {
                using (var graphics = Graphics.FromImage(bitmap))
                    graphics.CopyFromScreen(area.Location, Point.Empty, area.Size, CopyPixelOperation.SourceCopy);
                return bitmap;
            }
            catch
            {
                bitmap.Dispose();
                throw;
            }
        }

        internal static Size LimitSize(Size size, int maxSide)
        {
            double scale = Math.Min(1.0, (double)maxSide / Math.Max(size.Width, size.Height));
            return new Size(Math.Max(1, (int)(size.Width * scale)), Math.Max(1, (int)(size.Height * scale)));
        }

        internal static Bitmap Resize(Bitmap bitmap, Size size)
        {
            var resized = new Bitmap(size.Width, size.Height, PixelFormat.Format32bppRgb);
            using (var graphics = Graphics.FromImage(resized))
            {
                graphics.InterpolationMode = InterpolationMode.HighQualityBilinear;
                graphics.DrawImage(bitmap, new Rectangle(Point.Empty, size));
            }
            return resized;
        }

        internal static Rectangle MapBounds(double left, double top, double right, double bottom, Rectangle area, Size size)
        {
            double scaleX = (double)area.Width / size.Width;
            double scaleY = (double)area.Height / size.Height;
            return Rectangle.Intersect(area, Rectangle.FromLTRB(
                area.X + (int)Math.Floor(left * scaleX), area.Y + (int)Math.Floor(top * scaleY),
                area.X + (int)Math.Ceiling(right * scaleX), area.Y + (int)Math.Ceiling(bottom * scaleY)));
        }
    }
}
