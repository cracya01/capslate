using System;
using System.Drawing;
using System.IO;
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

        await Step("ocr", async () =>
        {
            Log("  OCR languages: " + string.Join(", ", OcrService.Available().Select(l => $"{l.Tag} ({l.Name})")));
            using var bmp = new Bitmap(900, 160);
            using (var g = Graphics.FromImage(bmp))
            {
                g.Clear(System.Drawing.Color.White);
                g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
                using var f = new Font("Segoe UI", 22);
                g.DrawString("Hello world, this is a screen", f, System.Drawing.Brushes.Black, 10, 10);
                g.DrawString("capture test for Capslate.", f, System.Drawing.Brushes.Black, 10, 60);
            }
            foreach (var merge in new[] { false, true })
            {
                var r = await OcrService.RecognizeAsync(bmp, merge, "auto");
                Log($"  merge={merge}: \"{r.Text.Replace("\n", "\\n")}\" note={r.Note ?? "-"}");
                if (!r.Text.Contains("Hello", StringComparison.OrdinalIgnoreCase)) throw new Exception("OCR did not read the sample text");
            }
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

        await Step("selection reader (no selection)", async () =>
        {
            var t = await SelectionReader.GetAsync();
            Log("  got: " + (t == null ? "null" : $"\"{t}\""));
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
