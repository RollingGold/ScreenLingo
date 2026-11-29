using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Drawing;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace ScreenLingo
{
    internal sealed class Overlay : NativeWindow, IDisposable
    {
        private readonly FontFamily font = new FontFamily("Segoe UI");
        private ScreenLine[] displayed = new ScreenLine[0];
        private Rectangle displayedArea;

        internal Overlay()
        {
            CreateHandle(new CreateParams
            {
                Caption = "ScreenLingo translation overlay",
                Style = unchecked((int)0x80000000), // WS_POPUP
                ExStyle = 0x00080000 | 0x00000020 | 0x08000000 | 0x00000080 | 0x00000008
                // WS_EX_LAYERED, TRANSPARENT, NOACTIVATE, TOOLWINDOW, TOPMOST
            });
            Native.SetWindowDisplayAffinity(Handle, 0x11); // WDA_EXCLUDEFROMCAPTURE
        }

        internal void Paint(Rectangle area, ScreenLine[] originals, Dictionary<string, string> translations,
            Rectangle controls, string target)
        {
            var captions = originals.Where(line => translations.ContainsKey(line.Text))
                .Select(line => new ScreenLine(translations[line.Text], line.Bounds)).ToArray();
            if (captions.Length == 0)
            {
                Hide();
                return;
            }

            // Include nearby original boxes and the controls bounds in the layout comparison.
            var layout = captions.Concat(originals).Concat(new[] { new ScreenLine("", controls) }).ToArray();
            if (area == displayedArea && SameLayout(displayed, layout))
                return;

            UpdateSurface(area, graphics =>
            {
                graphics.TranslateTransform(-area.X, -area.Y);
                graphics.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                using (var backdrop = new SolidBrush(Color.FromArgb(18, 13, 22)))
                using (var ink = new SolidBrush(Color.FromArgb(255, 250, 227, 243)))
                using (var format = new StringFormat(StringFormat.GenericTypographic))
                {
                    format.FormatFlags = StringFormatFlags.NoWrap;
                    if (IsRightToLeft(target))
                        format.FormatFlags |= StringFormatFlags.DirectionRightToLeft;
                    format.Trimming = StringTrimming.EllipsisCharacter;
                    format.LineAlignment = StringAlignment.Center;
                    foreach (var caption in captions)
                        DrawCaption(graphics, caption, area, originals, controls, backdrop, ink, format);
                }
            });
            displayedArea = area;
            displayed = layout;
        }

        internal void Hide()
        {
            if (displayed.Length == 0)
                return;
            Native.ShowWindow(Handle, 0); // SW_HIDE
            displayed = new ScreenLine[0];
        }

        private void DrawCaption(Graphics graphics, ScreenLine caption, Rectangle area, ScreenLine[] originals,
            Rectangle controls, Brush backdrop, Brush ink, StringFormat format)
        {
            var source = caption.Bounds;
            var plate = Rectangle.Intersect(area, Rectangle.Inflate(source, 3, 2));
            int rightLimit = Math.Min(area.Right, plate.Right + Math.Max(24, source.Width));
            foreach (var line in originals)
            {
                var neighbor = line.Bounds;
                if (neighbor.Left >= source.Right && neighbor.Bottom > source.Top && neighbor.Top < source.Bottom)
                    rightLimit = Math.Max(plate.Right, Math.Min(rightLimit, neighbor.Left - 3));
            }
            if (!controls.IsEmpty && controls.Left >= plate.Right && controls.Bottom > plate.Top && controls.Top < plate.Bottom)
                rightLimit = Math.Max(plate.Right, Math.Min(rightLimit, controls.Left));
            if (plate.Width < 4 || plate.Height < 4 || plate.IntersectsWith(controls))
                return;

            float lineHeight = (float)font.GetLineSpacing(FontStyle.Regular) / font.GetEmHeight(FontStyle.Regular);
            float size = Math.Max(7, Math.Min(source.Height * 0.90f, (plate.Height - 1) / lineHeight));
            using (var initialFont = new Font(font, size, FontStyle.Regular, GraphicsUnit.Pixel))
            {
                float width = graphics.MeasureString(caption.Text, initialFont, PointF.Empty, format).Width + 2;
                int desiredWidth = (int)Math.Ceiling(width) + 6;
                plate.Width = Math.Min(rightLimit - plate.Left, Math.Max(plate.Width, desiredWidth));
                float fit = Math.Max(7, size * Math.Min(1, (plate.Width - 5f) / width));
                if (plate.Width < 6)
                    return;
                graphics.FillRectangle(backdrop, plate);
                using (var fittedFont = new Font(font, fit, FontStyle.Regular, GraphicsUnit.Pixel))
                {
                    var textBox = RectangleF.Inflate(plate, -3, 0);
                    graphics.DrawString(caption.Text, fittedFont, ink, textBox, format);
                }
            }
        }

        private void UpdateSurface(Rectangle area, Action<Graphics> draw)
        {
            IntPtr screen = Native.GetDC(IntPtr.Zero);
            IntPtr dc = IntPtr.Zero;
            IntPtr bitmap = IntPtr.Zero;
            IntPtr original = IntPtr.Zero;
            try
            {
                dc = Native.CreateCompatibleDC(screen);
                var info = new Native.BitmapInfo
                {
                    Size = (uint)Marshal.SizeOf(typeof(Native.BitmapInfo)),
                    Width = area.Width, Height = -area.Height, Planes = 1, BitCount = 32
                };
                IntPtr pixels;
                bitmap = Native.CreateDIBSection(screen, ref info, 0, out pixels, IntPtr.Zero, 0);
                if (dc == IntPtr.Zero || bitmap == IntPtr.Zero)
                    throw new Win32Exception(Marshal.GetLastWin32Error());
                original = Native.SelectObject(dc, bitmap);
                using (var surface = new Bitmap(area.Width, area.Height, area.Width * 4, PixelFormat.Format32bppPArgb, pixels))
                using (var graphics = Graphics.FromImage(surface))
                {
                    graphics.Clear(Color.Transparent);
                    draw(graphics);
                }
                var origin = area.Location;
                var size = area.Size;
                var source = Point.Empty;
                var blend = new Native.BlendFunction { SourceConstantAlpha = 255, AlphaFormat = 1 };
                if (!Native.UpdateLayeredWindow(Handle, screen, ref origin, ref size, dc, ref source, 0, ref blend, 2))
                    throw new Win32Exception(Marshal.GetLastWin32Error());
                Native.ShowWindow(Handle, 4); // SW_SHOWNOACTIVATE
            }
            finally
            {
                if (original != IntPtr.Zero)
                    Native.SelectObject(dc, original);
                if (bitmap != IntPtr.Zero)
                    Native.DeleteObject(bitmap);
                if (dc != IntPtr.Zero)
                    Native.DeleteDC(dc);
                if (screen != IntPtr.Zero)
                    Native.ReleaseDC(IntPtr.Zero, screen);
            }
        }

        private static bool SameLayout(ScreenLine[] previous, ScreenLine[] next)
        {
            return previous.Length == next.Length &&
                previous.Zip(next, (left, right) => left.Text == right.Text && left.Bounds == right.Bounds).All(equal => equal);
        }

        private static bool IsRightToLeft(string code)
        {
            string language = code.Split('-')[0];
            return new[] { "ar", "fa", "he", "iw", "ur", "ps", "yi", "ckb", "sd", "ug", "dv" }.Contains(language)
                || code.EndsWith("-Arab", StringComparison.OrdinalIgnoreCase);
        }

        public void Dispose()
        {
            DestroyHandle();
            font.Dispose();
        }
    }

    internal static class Native
    {
        [StructLayout(LayoutKind.Sequential)]
        internal struct BitmapInfo
        {
            internal uint Size;
            internal int Width, Height;
            internal ushort Planes, BitCount;
            internal uint Compression, ImageSize;
            internal int XPixelsPerMeter, YPixelsPerMeter;
            internal uint ColorsUsed, ColorsImportant;
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct BlendFunction
        {
            internal byte Operation, Flags, SourceConstantAlpha, AlphaFormat;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct Rect
        {
            internal int Left, Top, Right, Bottom;
        }

        internal static Rectangle WindowBounds(IntPtr window)
        {
            Rect rectangle;
            return GetWindowRect(window, out rectangle)
                ? Rectangle.FromLTRB(rectangle.Left, rectangle.Top, rectangle.Right, rectangle.Bottom) : Rectangle.Empty;
        }

        internal static void DarkTitleBar(IntPtr window)
        {
            int enabled = 1;
            DwmSetWindowAttribute(window, 20, ref enabled, Marshal.SizeOf(typeof(int)));
        }

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);
        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool GetWindowRect(IntPtr window, out Rect rectangle);
        [DllImport("user32.dll", SetLastError = true)]
        internal static extern bool SetWindowDisplayAffinity(IntPtr window, uint affinity);
        [DllImport("user32.dll", SetLastError = true)]
        internal static extern bool RegisterHotKey(IntPtr window, int id, uint modifiers, uint key);
        [DllImport("user32.dll")]
        internal static extern bool UnregisterHotKey(IntPtr window, int id);
        [DllImport("user32.dll")]
        internal static extern bool ShowWindow(IntPtr window, int command);
        [DllImport("user32.dll")]
        internal static extern IntPtr WindowFromPoint(Point point);
        [DllImport("user32.dll")]
        internal static extern IntPtr GetDC(IntPtr window);
        [DllImport("user32.dll")]
        internal static extern int ReleaseDC(IntPtr window, IntPtr dc);
        [DllImport("gdi32.dll", SetLastError = true)]
        internal static extern IntPtr CreateCompatibleDC(IntPtr dc);
        [DllImport("gdi32.dll", SetLastError = true)]
        internal static extern IntPtr CreateDIBSection(IntPtr dc, ref BitmapInfo info, uint usage,
            out IntPtr pixels, IntPtr section, uint offset);
        [DllImport("gdi32.dll")]
        internal static extern IntPtr SelectObject(IntPtr dc, IntPtr obj);
        [DllImport("gdi32.dll")]
        internal static extern bool DeleteObject(IntPtr obj);
        [DllImport("gdi32.dll")]
        internal static extern bool DeleteDC(IntPtr dc);
        [DllImport("user32.dll", SetLastError = true)]
        internal static extern bool UpdateLayeredWindow(IntPtr window, IntPtr screen, ref Point origin, ref Size size,
            IntPtr source, ref Point sourceOrigin, uint colorKey, ref BlendFunction blend, uint flags);
    }
}
