using System;
using System.Drawing;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Capslate.Core;
using Capslate.Platform;
using Capslate.UI;
using WinForms = System.Windows.Forms;

namespace Capslate;

/// <summary>
/// "Capslate.exe --self-test &lt;dir&gt;": exercises the Windows-only parts (windows, OCR, hotkeys, clipboard,
/// tray, region picker) without user input and writes a log plus window snapshots into &lt;dir&gt;.
/// Used by the GitHub Actions build; settings go to a temporary folder so a real install is untouched.
/// </summary>
internal static class SelfTest
{
    public static async Task<int> RunAsync(string dir)
    {
        Directory.CreateDirectory(dir);
        var log = new StringBuilder();
        int failures = 0;
        void Log(string s) { log.AppendLine(s); File.WriteAllText(Path.Combine(dir, "self-test.log"), log.ToString()); }
        async Task Step(string name, Func<Task> f)
        {
            try { await f(); Log("PASS " + name); }
            catch (Exception e) { failures++; Log("FAIL " + name + ": " + e); }
        }

        TranslateWindow? tw = null;
        SettingsWindow? sw = null;

        await Step("theme", () => { Theme.Apply("light"); Theme.Apply("dark"); Theme.Apply("system"); return Task.CompletedTask; });

        await Step("translate window", async () =>
        {
            Theme.Apply("light");
            tw = new TranslateWindow();
            tw.ShowWindow(focusInput: true);
            tw.Model.Source = "The quick brown fox jumps over the lazy dog.";
            tw.Model.ShowSample();
            await Settle();
            Snap(tw, Path.Combine(dir, "translate-light.png"));
            Theme.Apply("dark");
            await Settle();
            Snap(tw, Path.Combine(dir, "translate-dark.png"));
            Theme.Apply("light");
            tw.Model.Reset();
            tw.Model.SetStatus("输入文字后按 Ctrl+Enter 翻译");
            await Settle();
            Snap(tw, Path.Combine(dir, "translate-empty.png"));
            tw.HideWindow();
        });

        await Step("settings window", async () =>
        {
            sw = new SettingsWindow();
            foreach (var tab in new[] { "general", "shortcuts", "providers", "history" })
            {
                sw.ShowTab(tab);
                await Settle();
                Snap(sw, Path.Combine(dir, $"settings-{tab}.png"));
            }
            sw.Hide();
        });

        await Step("glass windows on screen", async () =>
        {
            Log($"  OS {Environment.OSVersion.Version}, glass backdrop: {Backdrop.Supported}");
            if (tw == null || sw == null) throw new Exception("windows were not created");
            // A colorful "wallpaper" behind the windows, so the frosted glass is visible in the screenshots.
            var wall = new Window
            {
                WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize, ShowInTaskbar = false,
                Left = 0, Top = 0, Width = SystemParameters.PrimaryScreenWidth, Height = SystemParameters.PrimaryScreenHeight,
                Background = new LinearGradientBrush(System.Windows.Media.Color.FromRgb(0xF2, 0x6B, 0x3A), System.Windows.Media.Color.FromRgb(0x3A, 0x6B, 0xF2), 30),
                Content = new System.Windows.Controls.TextBlock
                {
                    Text = string.Concat(Enumerable.Repeat("Capslate 毛玻璃 Glass 背景 Background  ", 120)),
                    TextWrapping = TextWrapping.Wrap, FontSize = 34, FontWeight = FontWeights.Bold, Foreground = System.Windows.Media.Brushes.White, Margin = new Thickness(10),
                },
            };
            wall.Show();
            try
            {
                foreach (var theme in new[] { "light", "dark" })
                {
                    Theme.Apply(theme);
                    tw.Model.Source = "The quick brown fox jumps over the lazy dog.";
                    tw.Model.ShowSample();
                    tw.ShowWindow();
                    tw.Left = 80; tw.Top = 60;
                    await Settle();
                    await Task.Delay(800);
                    ScreenShot(tw, Path.Combine(dir, $"screen-translate-{theme}.png"));
                    tw.Model.Pinned = false;
                    tw.HideWindow();

                    sw.ShowTab("general");
                    sw.Show();
                    sw.Left = 80; sw.Top = 60;
                    sw.Activate();
                    await Settle();
                    await Task.Delay(800);
                    ScreenShot(sw, Path.Combine(dir, $"screen-settings-{theme}.png"));
                    sw.Hide();
                }
            }
            finally
            {
                wall.Close();
                Theme.Apply("system");
            }
        });

        await Step("ocr (PaddleOCR)", async () =>
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            PaddleOcr.WarmUp();
            Log($"  model load: {sw.ElapsedMilliseconds} ms, recognizer: {PaddleOcr.RecognizerName}");
            string? cjkFont = new[] { "Yu Gothic UI", "Meiryo UI", "Meiryo", "MS Gothic", "Microsoft YaHei UI" }
                .FirstOrDefault(n => System.Drawing.FontFamily.Families.Any(f => f.Name == n));
            Log("  Japanese font: " + (cjkFont ?? "none"));
            var cases = new List<(string Name, string Font, string[] Lines, string[] Expect)>
            {
                ("english", "Segoe UI", new[] { "Hello world, this is a screen", "capture test for Capslate." }, new[] { "Hello world", "Capslate" }),
                ("spanish/portuguese", "Segoe UI", new[] { "La canción del niño está aquí.", "São Paulo: coração, ação, à noite." }, new[] { "canción", "niño", "São Paulo", "coração" }),
                ("small ui text", "Segoe UI", new[] { "Settings   File   Edit   View   Help" }, new[] { "Settings", "Help" }),
            };
            if (cjkFont != null && PaddleOcr.RecognizerName?.Contains("v6") == true)
            {
                cases.Add(("japanese", cjkFont, new[] { "日本語のテキストを認識します。", "設定を保存しました" }, new[] { "日本語", "認識", "保存" }));
                cases.Add(("mixed", cjkFont, new[] { "Download ダウンロード：完了しました 100%" }, new[] { "Download", "ダウンロード" }));
            }
            var bad = new List<string>();
            foreach (var c in cases)
            {
                float size = c.Name == "small ui text" ? 9 : 20;
                using var bmp = new Bitmap(900, 40 + c.Lines.Length * 48);
                using (var g = Graphics.FromImage(bmp))
                {
                    g.Clear(System.Drawing.Color.White);
                    g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
                    using var f = new Font(c.Font, size);
                    for (int i = 0; i < c.Lines.Length; i++) g.DrawString(c.Lines[i], f, System.Drawing.Brushes.Black, 12, 12 + i * 48);
                }
                sw.Restart();
                var r = await OcrService.RecognizeAsync(bmp, false, OcrService.Auto);
                Log($"  {c.Name} ({sw.ElapsedMilliseconds} ms): \"{r.Text.Replace("\n", " | ")}\" note={r.Note ?? "-"}");
                var missing = c.Expect.Where(e => !r.Text.Contains(e, StringComparison.Ordinal)).ToList();
                if (missing.Count > 0) bad.Add($"{c.Name} missed {string.Join(", ", missing)}");
            }
            using (var big = new Bitmap(1920, 1080))
            {
                using (var g = Graphics.FromImage(big))
                {
                    g.Clear(System.Drawing.Color.White);
                    using var f = new Font("Segoe UI", 10);
                    for (int i = 0; i < 40; i++) g.DrawString($"Line {i}: The quick brown fox jumps over the lazy dog, número {i}.", f, System.Drawing.Brushes.Black, 20 + (i % 2) * 960, 20 + (i / 2) * 50);
                }
                sw.Restart();
                var r = await OcrService.RecognizeAsync(big, true, OcrService.Auto);
                Log($"  full screen 1920x1080, 40 lines: {sw.ElapsedMilliseconds} ms, {r.Text.Split('\n').Length} lines out");
            }
            if (bad.Count > 0) throw new Exception(string.Join("; ", bad));
        });

        await Step("ocr (Windows built-in fallback)", async () =>
        {
            Log("  Windows OCR languages: " + string.Join(", ", OcrService.Available().Select(l => $"{l.Tag} ({l.Name})")));
            using var bmp = new Bitmap(900, 100);
            using (var g = Graphics.FromImage(bmp))
            {
                g.Clear(System.Drawing.Color.White);
                using var f = new Font("Segoe UI", 22);
                g.DrawString("Hello from Windows OCR", f, System.Drawing.Brushes.Black, 10, 20);
            }
            var langs = OcrService.Available();
            if (langs.Count == 0) { Log("  skipped: no Windows OCR language installed on this machine"); return; }
            var tag = langs.FirstOrDefault(l => l.Tag.StartsWith("en", StringComparison.OrdinalIgnoreCase)).Tag ?? langs[0].Tag;
            var r = await OcrService.RecognizeAsync(bmp, false, OcrService.WinPrefix + tag);
            Log($"  {tag} got: \"{r.Text}\"");
            if (!r.Text.Contains("Hello", StringComparison.OrdinalIgnoreCase)) throw new Exception("Windows OCR did not read the sample text");
        });

        await Step("hotkeys", () =>
        {
            using var msg = new MessageWindow();
            var hk = new HotKeys(msg);
            var failed = hk.RegisterAll(HotActions.Defaults());
            Log("  registration failures: " + (failed.Count == 0 ? "none" : string.Join(", ", failed)));
            hk.UnregisterAll();
            return Task.CompletedTask;
        });

        await Step("clipboard", async () =>
        {
            using var msg = new MessageWindow();
            var watcher = new ClipboardWatcher(msg);
            string? seen = null;
            watcher.Text += s => seen = s;
            watcher.Start();
            System.Windows.Clipboard.SetText("capslate clipboard test");
            for (int i = 0; i < 40 && seen == null; i++) await Task.Delay(50);
            Log("  watcher saw: " + (seen ?? "(nothing)"));
            ClipboardUtil.SetText("own write");
            if (ClipboardUtil.GetText() != "own write") throw new Exception("clipboard round trip failed");
            watcher.Stop();
        });

        await Step("tray icon", () =>
        {
            using var icon = new WinForms.NotifyIcon { Icon = SystemIcons.Application, Text = "Capslate self-test", Visible = true };
            icon.Visible = false;
            return Task.CompletedTask;
        });

        await Step("region picker opens and cancels", async () =>
        {
            var pick = RegionPicker.PickAsync();
            await Task.Delay(500);
            RegionPicker.CancelActive();
            var r = await pick;
            if (r != null) throw new Exception("expected a cancelled pick");
            Log("  screens: " + string.Join(", ", WinForms.Screen.AllScreens.Select(s => s.Bounds.ToString())));
        });

        await Step("selection reader", async () =>
        {
            // Our own window with selected text in front, so the Ctrl+C fallback can only reach Capslate
            // (never the build machine's console, where Ctrl+C would stop the build).
            var box = new System.Windows.Controls.TextBox { Text = "Selected sample text", FontSize = 18, Margin = new Thickness(12) };
            var win = new Window { Title = "Capslate selection test", Width = 420, Height = 120, Topmost = true, Content = box, ShowInTaskbar = false };
            win.Show();
            win.Activate();
            box.Focus();
            box.SelectAll();
            await Settle();
            var hwnd = new System.Windows.Interop.WindowInteropHelper(win).Handle;
            if (Win32.GetForegroundWindow() != hwnd) { win.Close(); Log("  skipped: test window could not take focus on this machine"); return; }
            var t = await SelectionReader.GetAsync();
            win.Close();
            Log("  got: " + (t == null ? "null" : $"\"{t}\""));
            if (t != "Selected sample text") throw new Exception("selected text not read");
        });

        Log(failures == 0 ? "ALL PASSED" : $"{failures} FAILED");
        return failures == 0 ? 0 : 1;
    }

    private static async Task Settle()
    {
        await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        await Task.Delay(300);
        await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.ApplicationIdle);
    }

    /// <summary>What is really on the screen around a window (shows the system backdrop, unlike Snap).</summary>
    private static void ScreenShot(Window w, string path)
    {
        var hwnd = new System.Windows.Interop.WindowInteropHelper(w).Handle;
        if (!Win32.GetWindowRect(hwnd, out var r)) return;
        int pad = 24;
        var rect = System.Drawing.Rectangle.FromLTRB(r.Left - pad, r.Top - pad, r.Right + pad, r.Bottom + pad);
        rect.Intersect(WinForms.SystemInformation.VirtualScreen);
        using var bmp = new Bitmap(rect.Width, rect.Height);
        using (var g = Graphics.FromImage(bmp)) g.CopyFromScreen(rect.Location, System.Drawing.Point.Empty, rect.Size);
        bmp.Save(path, System.Drawing.Imaging.ImageFormat.Png);
    }

    private static void Snap(Window w, string path)
    {
        w.UpdateLayout();
        if (w.Content is not FrameworkElement root || root.ActualWidth < 1) return;
        double dpi = VisualTreeHelper.GetDpi(w).PixelsPerInchX;
        var bmp = new RenderTargetBitmap((int)Math.Ceiling(root.ActualWidth * dpi / 96), (int)Math.Ceiling(root.ActualHeight * dpi / 96),
                                         dpi, dpi, PixelFormats.Pbgra32);
        var bg = new DrawingVisual();
        using (var dc = bg.RenderOpen())
            dc.DrawRectangle(w.Background ?? System.Windows.Media.Brushes.White, null, new Rect(0, 0, root.ActualWidth, root.ActualHeight));
        bmp.Render(bg);
        bmp.Render(root);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(bmp));
        using var fs = File.Create(path);
        enc.Save(fs);
    }
}
