using System;
using System.ComponentModel;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Capslate.Core;
using Capslate.Platform;
using Capslate.UI;
using WinForms = System.Windows.Forms;

namespace Capslate;

/// <summary>App entry: tray icon, hotkeys, clipboard watch and the glue between features. Port of Translator.swift.</summary>
public partial class App : Application
{
    private SingleInstance? _single;
    private MessageWindow? _msg;
    private HotKeys? _hotkeys;
    private ClipboardWatcher? _clipboard;
    private WinForms.NotifyIcon? _tray;
    private Icon? _appIcon, _okIcon, _failIcon;
    private TranslateWindow _tw = null!;
    private SettingsWindow _settingsWindow = null!;
    private static AppSettings _s => AppSettings.Shared; // not a field: the self-test must pick the data folder first
    private bool _recording;

    private enum CaptureMode { Translate, OcrWindow, Silent }

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        if (e.Args.Length >= 2 && e.Args[0] == "--self-test")
        {
            RunSelfTest(e.Args[1]);
            return;
        }
        _single = new SingleInstance();
        if (!_single.IsFirst)
        {
            // Already running: bring up its input window instead of starting a second copy.
            _single.SignalFirst();
            Shutdown();
            return;
        }

        DispatcherUnhandledException += (_, args) =>
        {
            args.Handled = true;
            ShowError("出错了：" + args.Exception.Message);
        };
        TaskScheduler.UnobservedTaskException += (_, args) => args.SetObserved();
        WinForms.Application.EnableVisualStyles();
        System.Windows.Forms.Integration.WindowsFormsHost.EnableWindowsFormsInterop();

        Theme.Apply(_s.Theme);
        Microsoft.Win32.SystemEvents.UserPreferenceChanged += (_, _) =>
            Dispatcher.BeginInvoke(() => { if (_s.Theme == "system") Theme.Apply("system"); });

        _tw = new TranslateWindow();
        _tw.PasteImageRequested += PasteImage;
        _tw.HistoryRequested += () => _settingsWindow.ShowTab("history");
        _tw.SettingsRequested += () => _settingsWindow.ShowTab();
        _settingsWindow = new SettingsWindow();
        _settingsWindow.Recording += on =>
        {
            _recording = on;
            if (on) _hotkeys?.UnregisterAll(); else RegisterHotkeys();
        };

        _msg = new MessageWindow();
        _hotkeys = new HotKeys(_msg);
        _hotkeys.Pressed += Perform;
        _clipboard = new ClipboardWatcher(_msg);
        _clipboard.Text += text =>
        {
            _tw.Model.Reset();
            _tw.Model.Source = text;
            _tw.ShowWindow(activate: false);
            _tw.Model.Translate();
        };

        SetupTray();
        RegisterHotkeys();
        ApplyClipboardWatch();
        _s.PropertyChanged += OnSettingChanged;
        _single.Listen(InputTranslate);
        Autostart.RefreshPath();
        OcrService.WarmUp();

        // First run: no usable translation source → open the sources page.
        bool hasUsable = _s.Providers.Any(p => p.Enabled && (!p.NeedsKey || KeyStore.Read(p.KeyAccount).Length > 0));
        if (!hasUsable) _settingsWindow.ShowTab("providers");
        else ShowTrayTip();
    }

    private async void RunSelfTest(string dir)
    {
        Environment.SetEnvironmentVariable("CAPSLATE_DATA_DIR", Path.Combine(dir, "data"));
        int code = 1;
        try { code = await SelfTest.RunAsync(dir); }
        catch (Exception ex) { File.AppendAllText(Path.Combine(dir, "self-test.log"), "CRASH " + ex + Environment.NewLine); }
        Shutdown(code);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _hotkeys?.UnregisterAll();
        _clipboard?.Stop();
        if (_tray != null) { _tray.Visible = false; _tray.Dispose(); }
        _msg?.Dispose();
        _single?.Dispose();
        base.OnExit(e);
    }

    private void OnSettingChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(AppSettings.Shortcuts):
            case nameof(AppSettings.HotkeysDisabled):
                if (!_recording) RegisterHotkeys();
                break;
            case nameof(AppSettings.ClipboardWatch):
                ApplyClipboardWatch();
                break;
            case nameof(AppSettings.Theme):
                Theme.Apply(_s.Theme);
                break;
        }
    }

    private void RegisterHotkeys()
    {
        if (_hotkeys == null) return;
        if (_s.HotkeysDisabled)
        {
            _hotkeys.UnregisterAll();
            _settingsWindow.SetHotkeyFailures(Array.Empty<string>());
            return;
        }
        var failed = _hotkeys.RegisterAll(_s.Shortcuts);
        _settingsWindow.SetHotkeyFailures(failed);
        if (failed.Count > 0 && _tray != null)
            _tray.ShowBalloonTip(4000, "有快捷键没注册上", "被其他软件占用：" + string.Join("、", failed) + "。可以在设置 → 快捷键里换一个。", WinForms.ToolTipIcon.Warning);
    }

    private void ApplyClipboardWatch()
    {
        if (_s.ClipboardWatch) _clipboard?.Start(); else _clipboard?.Stop();
    }

    // MARK: Tray

    private static Icon LoadAppIcon()
    {
        var res = GetResourceStream(new Uri("pack://application:,,,/Assets/capslate.ico"));
        if (res != null)
        {
            using var s = res.Stream;
            return new Icon(s, WinForms.SystemInformation.SmallIconSize);
        }
        return SystemIcons.Application;
    }

    /// <summary>A small round badge icon for the silent-OCR flash (green check / red cross).</summary>
    private static Icon Badge(bool ok)
    {
        int size = WinForms.SystemInformation.SmallIconSize.Width;
        using var bmp = new Bitmap(size, size);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            using var fill = new SolidBrush(ok ? Color.FromArgb(255, 46, 160, 67) : Color.FromArgb(255, 209, 52, 56));
            g.FillEllipse(fill, 0, 0, size - 1, size - 1);
            using var pen = new Pen(Color.White, Math.Max(1.5f, size / 8f)) { StartCap = System.Drawing.Drawing2D.LineCap.Round, EndCap = System.Drawing.Drawing2D.LineCap.Round };
            float u = size / 16f;
            if (ok) g.DrawLines(pen, new[] { new PointF(4.5f * u, 8.5f * u), new PointF(7 * u, 11 * u), new PointF(11.5f * u, 5.5f * u) });
            else { g.DrawLine(pen, 5 * u, 5 * u, 11 * u, 11 * u); g.DrawLine(pen, 11 * u, 5 * u, 5 * u, 11 * u); }
        }
        return Icon.FromHandle(bmp.GetHicon());
    }

    private void SetupTray()
    {
        _appIcon = LoadAppIcon();
        _okIcon = Badge(true);
        _failIcon = Badge(false);
        _tray = new WinForms.NotifyIcon { Icon = _appIcon, Text = "Capslate 截图翻译", Visible = true };
        var menu = new WinForms.ContextMenuStrip();
        menu.Opening += (_, _) => BuildMenu(menu);
        BuildMenu(menu);
        _tray.ContextMenuStrip = menu;
        _tray.MouseClick += (_, e) => { if (e.Button == WinForms.MouseButtons.Left) Perform(HotAction.Input); };
    }

    private void ShowTrayTip()
    {
        if (_tray == null) return;
        var shot = _s.Shortcuts.TryGetValue(HotAction.Screenshot, out var s) && !_s.HotkeysDisabled ? s.Display : "托盘图标";
        _tray.ShowBalloonTip(3000, "Capslate 在托盘里运行", $"按 {shot} 框选屏幕翻译；右键托盘图标看全部功能。", WinForms.ToolTipIcon.None);
    }

    private void BuildMenu(WinForms.ContextMenuStrip menu)
    {
        menu.Items.Clear();
        foreach (var a in HotActions.All)
        {
            var title = a.Title();
            var item = new WinForms.ToolStripMenuItem(title);
            if (!_s.HotkeysDisabled && _s.Shortcuts.TryGetValue(a, out var sc)) item.ShortcutKeyDisplayString = sc.Display;
            var action = a;
            item.Click += (_, _) => Dispatcher.BeginInvoke(() => Perform(action));
            menu.Items.Add(item);
        }
        menu.Items.Add(new WinForms.ToolStripSeparator());
        var watch = new WinForms.ToolStripMenuItem("剪贴板监听") { Checked = _s.ClipboardWatch };
        watch.Click += (_, _) => _s.ClipboardWatch = !_s.ClipboardWatch;
        menu.Items.Add(watch);
        var off = new WinForms.ToolStripMenuItem("停用快捷键") { Checked = _s.HotkeysDisabled };
        off.Click += (_, _) => _s.HotkeysDisabled = !_s.HotkeysDisabled;
        menu.Items.Add(off);
        menu.Items.Add(new WinForms.ToolStripSeparator());
        var hist = new WinForms.ToolStripMenuItem("翻译记录…");
        hist.Click += (_, _) => _settingsWindow.ShowTab("history");
        menu.Items.Add(hist);
        var set = new WinForms.ToolStripMenuItem("设置…");
        set.Click += (_, _) => _settingsWindow.ShowTab();
        menu.Items.Add(set);
        var quit = new WinForms.ToolStripMenuItem("退出");
        quit.Click += (_, _) => Shutdown();
        menu.Items.Add(quit);
    }

    /// <summary>Brief tray feedback for silent OCR.</summary>
    private async void FlashTray(bool ok)
    {
        if (_tray == null) return;
        _tray.Icon = ok ? _okIcon : _failIcon;
        if (!ok) System.Media.SystemSounds.Beep.Play();
        await Task.Delay(1500);
        _tray.Icon = _appIcon;
    }

    private void ShowError(string message)
    {
        _tw.Model.Reset();
        _tw.Model.SetStatus(message, true);
        _tw.ShowWindow();
    }

    // MARK: Actions

    private void Perform(HotAction a)
    {
        switch (a)
        {
            case HotAction.Input: InputTranslate(); break;
            case HotAction.Screenshot: Capture(CaptureMode.Translate); break;
            case HotAction.Selection: SelectionTranslate(); break;
            case HotAction.Ocr: Capture(CaptureMode.OcrWindow); break;
            case HotAction.SilentOcr: Capture(CaptureMode.Silent); break;
            case HotAction.PasteImage: PasteImage(); break;
        }
    }

    private void InputTranslate()
    {
        _tw.Model.Reset();
        _tw.Model.SetStatus("输入文字后按 Ctrl+Enter 翻译");
        _tw.ShowWindow(focusInput: true);
    }

    private async void SelectionTranslate()
    {
        var text = await SelectionReader.GetAsync();
        _tw.Model.Reset();
        if (string.IsNullOrWhiteSpace(text))
        {
            _tw.Model.SetStatus("没取到选中的文字：先选中文字再按划词翻译快捷键。有些软件（比如以管理员身份运行的程序）不允许读取，可以手动 Ctrl+C 后用剪贴板监听。", true);
            _tw.ShowWindow();
            return;
        }
        _tw.Model.Source = text;
        _tw.ShowWindow();
        _tw.Model.Translate();
    }

    private async void Capture(CaptureMode mode)
    {
        // Get the translate window out of the picture before freezing the screen.
        bool wasShown = _tw.IsVisible;
        if (wasShown) _tw.HideWindow();
        await Task.Delay(wasShown ? 200 : 20); // let the hide animation finish
        Bitmap? img;
        try { img = await RegionPicker.PickAsync(); }
        catch (Exception ex) { ShowError("截图失败：" + ex.Message); return; }
        if (img == null) return; // Esc
        using (img) await HandleImage(img, mode);
    }

    private async void PasteImage()
    {
        Bitmap? img = null;
        try
        {
            if (ClipboardUtil.GetImage() is { } src) img = FromBitmapSource(src);
            else if (ClipboardUtil.HasFileImage(out var path) && path != null)
            {
                using var fs = File.OpenRead(path);
                using var tmp = new Bitmap(fs);
                img = new Bitmap(tmp);
            }
        }
        catch (Exception) { img = null; }
        if (img == null)
        {
            _tw.Model.Reset();
            _tw.Model.SetStatus("剪贴板里没有图片", true);
            _tw.ShowWindow();
            return;
        }
        using (img) await HandleImage(img, CaptureMode.Translate);
    }

    private static Bitmap FromBitmapSource(BitmapSource src)
    {
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(src));
        using var ms = new MemoryStream();
        enc.Save(ms);
        ms.Position = 0;
        using var tmp = new Bitmap(ms);
        return new Bitmap(tmp);
    }

    private async Task HandleImage(Bitmap img, CaptureMode mode)
    {
        if (mode != CaptureMode.Silent)
        {
            _tw.Model.Reset();
            _tw.Model.SetStatus("识别中…");
            _tw.ShowWindow();
        }
        try
        {
            var r = await OcrService.RecognizeAsync(img, _s.MergeLines, _s.OcrLanguage);
            var text = r.Text.Trim();
            if (text.Length == 0)
            {
                if (mode == CaptureMode.Silent) FlashTray(false);
                else _tw.Model.SetStatus("没识别出文字" + (r.Note != null ? "。" + r.Note : ""), true);
                return;
            }
            switch (mode)
            {
                case CaptureMode.Silent:
                    ClipboardUtil.SetText(text);
                    FlashTray(true);
                    break;
                case CaptureMode.OcrWindow:
                    ClipboardUtil.SetText(text);
                    _tw.Model.Source = text;
                    _tw.Model.SetStatus("已识别，文字已复制到剪贴板" + (r.Note != null ? "。" + r.Note : ""));
                    break;
                case CaptureMode.Translate:
                    _tw.Model.Source = text;
                    _tw.Model.SetStatus(r.Note ?? "");
                    _tw.Model.Translate();
                    if (r.Note != null) _tw.Model.SetStatus(r.Note);
                    break;
            }
        }
        catch (Exception ex)
        {
            if (mode == CaptureMode.Silent) FlashTray(false);
            else _tw.Model.SetStatus("识别失败：" + ex.Message, true);
        }
    }
}
