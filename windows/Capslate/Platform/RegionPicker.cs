using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Threading.Tasks;
using WinForms = System.Windows.Forms;

namespace Capslate.Platform;

/// <summary>
/// Full-screen region selection, like the Mac's screencapture -i: the screens are frozen into one picture,
/// each monitor gets a dimmed overlay window, and the user drags a rectangle. Esc or right-click cancels.
/// The process is per-monitor DPI aware, so all coordinates here are real pixels.
/// </summary>
public static class RegionPicker
{
    private static bool _active;
    private static Action<Rectangle?>? _finish;

    /// <summary>Cancel an open picker (as if Esc was pressed).</summary>
    public static void CancelActive() => _finish?.Invoke(null);

    /// <summary>Returns the selected part of the screen, or null when cancelled.</summary>
    public static Task<Bitmap?> PickAsync()
    {
        if (_active) return Task.FromResult<Bitmap?>(null);
        _active = true;

        var vs = WinForms.SystemInformation.VirtualScreen;
        var full = new Bitmap(vs.Width, vs.Height, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(full))
            g.CopyFromScreen(vs.Left, vs.Top, 0, 0, vs.Size, CopyPixelOperation.SourceCopy);

        var tcs = new TaskCompletionSource<Bitmap?>();
        var forms = new List<OverlayForm>();

        void Finish(Rectangle? screenRect)
        {
            if (tcs.Task.IsCompleted) return;
            Bitmap? result = null;
            if (screenRect is Rectangle r && r.Width >= 2 && r.Height >= 2)
            {
                var src = new Rectangle(r.X - vs.X, r.Y - vs.Y, r.Width, r.Height);
                src.Intersect(new Rectangle(0, 0, full.Width, full.Height));
                if (src.Width >= 2 && src.Height >= 2) result = full.Clone(src, PixelFormat.Format32bppArgb);
            }
            foreach (var f in forms) f.Close(); // a closed modeless form disposes itself
            full.Dispose();
            _active = false;
            _finish = null;
            tcs.TrySetResult(result);
        }

        _finish = Finish;
        var cursor = WinForms.Cursor.Position;
        OverlayForm? underCursor = null;
        foreach (var screen in WinForms.Screen.AllScreens)
        {
            var f = new OverlayForm(full, vs.Location, screen.Bounds, Finish);
            forms.Add(f);
            f.Show();
            if (screen.Bounds.Contains(cursor)) underCursor = f;
        }
        (underCursor ?? forms[0]).Activate();
        return tcs.Task;
    }

    private sealed class OverlayForm : WinForms.Form
    {
        private readonly Bitmap _full;
        private readonly Point _virtualOrigin;
        private readonly Rectangle _screen;
        private readonly Action<Rectangle?> _done;
        private readonly Bitmap _dimmed;
        private Point? _start;
        private Rectangle _sel;           // in this form's client coordinates

        public OverlayForm(Bitmap full, Point virtualOrigin, Rectangle screen, Action<Rectangle?> done)
        {
            _full = full;
            _virtualOrigin = virtualOrigin;
            _screen = screen;
            _done = done;

            FormBorderStyle = WinForms.FormBorderStyle.None;
            StartPosition = WinForms.FormStartPosition.Manual;
            AutoScaleMode = WinForms.AutoScaleMode.None;
            Bounds = screen;
            ShowInTaskbar = false;
            TopMost = true;
            KeyPreview = true;
            Cursor = WinForms.Cursors.Cross;
            DoubleBuffered = true;
            Text = "Capslate 截图";

            // Pre-render this monitor's part of the picture, darkened.
            _dimmed = new Bitmap(screen.Width, screen.Height, PixelFormat.Format32bppPArgb);
            using var g = Graphics.FromImage(_dimmed);
            g.DrawImage(_full, new Rectangle(0, 0, screen.Width, screen.Height), SourceRect(new Rectangle(0, 0, screen.Width, screen.Height)), GraphicsUnit.Pixel);
            using var shade = new SolidBrush(Color.FromArgb(110, 0, 0, 0));
            g.FillRectangle(shade, 0, 0, screen.Width, screen.Height);
        }

        private Rectangle SourceRect(Rectangle client) =>
            new(client.X + _screen.X - _virtualOrigin.X, client.Y + _screen.Y - _virtualOrigin.Y, client.Width, client.Height);

        protected override void WndProc(ref WinForms.Message m)
        {
            // Moving between monitors with different scaling must not resize the overlay.
            if (m.Msg == Win32.WM_DPICHANGED) { m.Result = IntPtr.Zero; return; }
            base.WndProc(ref m);
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            Bounds = _screen; // re-apply in case Windows adjusted it while creating the window
        }

        protected override void OnPaintBackground(WinForms.PaintEventArgs e) { /* everything is drawn in OnPaint */ }

        protected override void OnPaint(WinForms.PaintEventArgs e)
        {
            var g = e.Graphics;
            g.CompositingMode = CompositingMode.SourceCopy;
            g.InterpolationMode = InterpolationMode.NearestNeighbor;
            g.DrawImage(_dimmed, e.ClipRectangle, e.ClipRectangle, GraphicsUnit.Pixel);
            if (_sel.Width <= 0 || _sel.Height <= 0) return;

            g.DrawImage(_full, _sel, SourceRect(_sel), GraphicsUnit.Pixel);
            g.CompositingMode = CompositingMode.SourceOver;
            using var pen = new Pen(Color.FromArgb(255, 0, 120, 215), 2);
            g.DrawRectangle(pen, _sel.X, _sel.Y, _sel.Width - 1, _sel.Height - 1);

            var label = $"{_sel.Width} × {_sel.Height}";
            using var font = new Font("Segoe UI", 9f * DeviceDpi / 96f, FontStyle.Regular, GraphicsUnit.Point);
            var size = g.MeasureString(label, font);
            float lx = _sel.X, ly = _sel.Y - size.Height - 6;
            if (ly < 0) ly = _sel.Y + 6;
            using var bg = new SolidBrush(Color.FromArgb(200, 32, 32, 32));
            g.FillRectangle(bg, lx, ly, size.Width + 8, size.Height + 2);
            g.DrawString(label, font, Brushes.White, lx + 4, ly + 1);
        }

        private Rectangle Norm(Point a, Point b) =>
            Rectangle.FromLTRB(Math.Min(a.X, b.X), Math.Min(a.Y, b.Y), Math.Max(a.X, b.X), Math.Max(a.Y, b.Y));

        private void SetSelection(Rectangle r)
        {
            var old = _sel;
            _sel = r;
            var dirty = Rectangle.Union(old, r);
            dirty.Inflate(4, 60); // include the size label
            Invalidate(dirty);
        }

        protected override void OnMouseDown(WinForms.MouseEventArgs e)
        {
            if (e.Button == WinForms.MouseButtons.Right) { _done(null); return; }
            if (e.Button != WinForms.MouseButtons.Left) return;
            _start = e.Location;
            Capture = true;
            SetSelection(Rectangle.Empty);
        }

        protected override void OnMouseMove(WinForms.MouseEventArgs e)
        {
            if (_start is Point s) SetSelection(Norm(s, e.Location));
        }

        protected override void OnMouseUp(WinForms.MouseEventArgs e)
        {
            if (e.Button != WinForms.MouseButtons.Left || _start is not Point s) return;
            _start = null;
            Capture = false;
            var r = Norm(s, e.Location);
            if (r.Width < 4 || r.Height < 4) { SetSelection(Rectangle.Empty); return; } // a click: keep waiting
            r.Offset(_screen.Location);
            _done(r);
        }

        protected override void OnKeyDown(WinForms.KeyEventArgs e)
        {
            if (e.KeyCode == WinForms.Keys.Escape) { e.Handled = true; _done(null); }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) _dimmed.Dispose();
            base.Dispose(disposing);
        }
    }
}
