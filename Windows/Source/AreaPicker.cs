using System;
using System.Drawing;
using System.Windows.Forms;

namespace ScreenLingo
{
    internal sealed class AreaPicker : Form
    {
        private Point anchor;
        private Point cursor;
        private bool dragging;
        internal Rectangle Selection { get; private set; }

        internal AreaPicker(Rectangle monitor)
        {
            AutoScaleMode = AutoScaleMode.None;
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            ShowInTaskbar = false;
            TopMost = true;
            KeyPreview = true;
            Cursor = Cursors.Cross;
            BackColor = Color.FromArgb(14, 11, 17);
            Opacity = 0.47;
            Bounds = monitor;
            DoubleBuffered = true;
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (e.KeyCode == Keys.Escape)
                DialogResult = DialogResult.Cancel;
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (e.Button != MouseButtons.Left) return;
            anchor = cursor = e.Location;
            dragging = Capture = true;
            Invalidate();
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            if (!dragging) return;
            cursor = e.Location;
            Invalidate();
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            if (!dragging || e.Button != MouseButtons.Left) return;
            cursor = e.Location;
            dragging = Capture = false;
            Rectangle selection = DragBounds();
            if (selection.Width >= 40 && selection.Height >= 20)
            {
                Selection = RectangleToScreen(selection);
                DialogResult = DialogResult.OK;
            }
            else
                Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            if (dragging)
            {
                Rectangle selection = DragBounds();
                using (var pen = new Pen(Color.FromArgb(255, 183, 228), 3))
                    e.Graphics.DrawRectangle(pen, selection);
                return;
            }
            using (var font = new Font("Segoe UI", 16, FontStyle.Bold))
                TextRenderer.DrawText(e.Graphics, "Drag over the text to translate  ·  Esc to cancel", font,
                    new Rectangle(0, 32, ClientSize.Width, 46), Color.White,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
        }

        private Rectangle DragBounds()
        {
            return Rectangle.Intersect(ClientRectangle, Rectangle.FromLTRB(
                Math.Min(anchor.X, cursor.X), Math.Min(anchor.Y, cursor.Y),
                Math.Max(anchor.X, cursor.X), Math.Max(anchor.Y, cursor.Y)));
        }
    }
}
