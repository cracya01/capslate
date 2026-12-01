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
            using var shade = new SolidBrush(Color.FromArgb(120, 0, 0, 0));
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

        private const string Hint = "拖动鼠标框选要识别的区域  ·  Esc 或右键取消";
        private static readonly Color Accent = Color.FromArgb(255, 76, 194, 255);   // Fluent accent, readable on the dimmed screen

        private float Px(float dip) => dip * DeviceDpi / 96f;

        private static GraphicsPath Pill(RectangleF r, float radius)
        {
            var p = new GraphicsPath();
            float d = Math.Min(radius * 2, Math.Min(r.Width, r.Height));
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }

        /// <summary>A dark rounded label like the Windows 11 tooltips.</summary>
        private RectangleF Label(Graphics g, string text, PointF at, bool centered)
        {
            // Microsoft YaHei UI has both the Chinese hint and Latin digits (Segoe UI has no Chinese).
            using var useFont = new Font("Microsoft YaHei UI", 13f * DeviceDpi / 96f, FontStyle.Regular, GraphicsUnit.Pixel);
            var size = g.MeasureString(text, useFont);
            var r = new RectangleF(centered ? at.X - (size.Width + Px(20)) / 2 : at.X, at.Y, size.Width + Px(20), size.Height + Px(10));
            using var path = Pill(r, r.Height / 2);
            using var bg = new SolidBrush(Color.FromArgb(225, 32, 32, 32));
            using var border = new Pen(Color.FromArgb(60, 255, 255, 255), 1);
            g.FillPath(bg, path);
            g.DrawPath(border, path);
            g.DrawString(text, useFont, Brushes.White, r.X + Px(10), r.Y + Px(5));
            return r;
        }

        private Rectangle HintRect => new(0, 0, Width, (int)Px(80));

        protected override void OnPaint(WinForms.PaintEventArgs e)
        {
            var g = e.Graphics;
            g.CompositingMode = CompositingMode.SourceCopy;
            g.InterpolationMode = InterpolationMode.NearestNeighbor;
            g.DrawImage(_dimmed, e.ClipRectangle, e.ClipRectangle, GraphicsUnit.Pixel);
            g.CompositingMode = CompositingMode.SourceOver;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;

            if (_start == null && (_sel.Width <= 0 || _sel.Height <= 0))
            {
                // Only on the monitor with the mouse, so the hint isn't repeated on every screen.
                if (_screen.Contains(WinForms.Cursor.Position)) Label(g, Hint, new PointF(Width / 2f, Px(24)), centered: true);
                return;
            }
            if (_sel.Width <= 0 || _sel.Height <= 0) return;

            g.SmoothingMode = SmoothingMode.None;
            g.DrawImage(_full, _sel, SourceRect(_sel), GraphicsUnit.Pixel);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var pen = new Pen(Accent, Px(2)))
                g.DrawRectangle(pen, _sel.X, _sel.Y, _sel.Width - 1, _sel.Height - 1);

            // Round handles on the corners, Windows Snipping Tool style.
            float hr = Px(4.5f);
            using var fill = new SolidBrush(Color.White);
            using var ring = new Pen(Accent, Px(1.5f));
            foreach (var c in new[] { new PointF(_sel.Left, _sel.Top), new PointF(_sel.Right, _sel.Top),
                                      new PointF(_sel.Left, _sel.Bottom), new PointF(_sel.Right, _sel.Bottom) })
            {
                g.FillEllipse(fill, c.X - hr, c.Y - hr, hr * 2, hr * 2);
                g.DrawEllipse(ring, c.X - hr, c.Y - hr, hr * 2, hr * 2);
            }

            float ly = _sel.Y - Px(34);
            if (ly < Px(4)) ly = _sel.Y + Px(8);
            Label(g, $"{_sel.Width} × {_sel.Height}", new PointF(_sel.X, ly), centered: false);
        }

        private Rectangle Norm(Point a, Point b) =>
            Rectangle.FromLTRB(Math.Min(a.X, b.X), Math.Min(a.Y, b.Y), Math.Max(a.X, b.X), Math.Max(a.Y, b.Y));

        private void SetSelection(Rectangle r)
        {
            var old = _sel;
            _sel = r;
            var dirty = Rectangle.Union(old, r);
            int pad = (int)Px(60);
            dirty.Inflate(pad, pad); // include the corner handles and the size label
            Invalidate(dirty);
        }

        protected override void OnMouseDown(WinForms.MouseEventArgs e)
        {
            if (e.Button == WinForms.MouseButtons.Right) { _done(null); return; }
            if (e.Button != WinForms.MouseButtons.Left) return;
            _start = e.Location;
            Capture = true;
            Invalidate(HintRect); // the hint goes away while dragging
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
            if (r.Width < 4 || r.Height < 4) { SetSelection(Rectangle.Empty); Invalidate(HintRect); return; } // a click: keep waiting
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
