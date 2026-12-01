using System;
using System.Threading;
using System.Windows;
using System.Windows.Media;
using Microsoft.Win32;

namespace Capslate.Platform;

/// <summary>"Start with Windows" through the per-user Run key (no admin rights needed).</summary>
public static class Autostart
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string Name = "Capslate";

    private static string Command => $"\"{Environment.ProcessPath}\"";

    public static bool Enabled
    {
        get
        {
            using var k = Registry.CurrentUser.OpenSubKey(RunKey);
            return k?.GetValue(Name) is string v && v.Length > 0;
        }
    }

    public static void Set(bool on)
    {
        using var k = Registry.CurrentUser.CreateSubKey(RunKey, true);
        if (on) k.SetValue(Name, Command);
        else k.DeleteValue(Name, false);
    }

    /// <summary>If the exe was moved, point the Run entry at the new location.</summary>
    public static void RefreshPath()
    {
        try { if (Enabled) Set(true); } catch (Exception) { }
    }
}

/// <summary>
/// Light / dark / follow Windows. Standard controls use WPF's Fluent theme; the translate window's own
/// colors are app resources (Cs*) swapped here so they always match.
/// </summary>
public static class Theme
{
    public static bool SystemIsDark()
    {
        try
        {
            using var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return k?.GetValue("AppsUseLightTheme") is int v && v == 0;
        }
        catch (Exception) { return false; }
    }

    public static bool IsDark(string setting) => setting switch
    {
        "dark" => true,
        "light" => false,
        _ => SystemIsDark(),
    };

    private static SolidColorBrush B(uint argb)
    {
        var b = new SolidColorBrush(Color.FromArgb((byte)(argb >> 24), (byte)(argb >> 16), (byte)(argb >> 8), (byte)argb));
        b.Freeze();
        return b;
    }

    /// <summary>True when windows get the frosted-glass backdrop, so the window and card colors are see-through tints.</summary>
    public static bool Glass { get; private set; }

    public static void Apply(string setting)
    {
        var app = Application.Current;
        app.ThemeMode = setting switch
        {
            "dark" => ThemeMode.Dark,
            "light" => ThemeMode.Light,
            _ => ThemeMode.System,
        };
        bool dark = IsDark(setting);
        Glass = Backdrop.Supported;
        var r = app.Resources;
        if (Glass)
        {
            // Tints laid over the Acrylic blur: light enough to keep the glass look, dense enough for crisp text.
            r["CsWindowBg"] = dark ? B(0x66202020) : B(0x80F7F7F7);
            r["CsWindowBorder"] = B(0x00000000); // Windows 11 draws the window border itself
            r["CsCardBg"] = dark ? B(0x8C2C2C2C) : B(0xC7FFFFFF);
            r["CsCardBorder"] = dark ? B(0x1FFFFFFF) : B(0x14000000);
            r["CsButtonBg"] = dark ? B(0x1AFFFFFF) : B(0x99FFFFFF);
            r["CsButtonHover"] = dark ? B(0x2EFFFFFF) : B(0xE6FFFFFF);
        }
        else
        {
            r["CsWindowBg"] = dark ? B(0xFF202020) : B(0xFFF3F3F3);
            r["CsWindowBorder"] = dark ? B(0xFF3A3A3A) : B(0xFFD5D5D5);
            r["CsCardBg"] = dark ? B(0xFF2B2B2B) : B(0xFFFFFFFF);
            r["CsCardBorder"] = dark ? B(0xFF383838) : B(0xFFE3E3E3);
            r["CsButtonBg"] = dark ? B(0xFF353535) : B(0xFFF0F0F0);
            r["CsButtonHover"] = dark ? B(0xFF404040) : B(0xFFE4E4E4);
        }
        r["CsText"] = dark ? B(0xFFFFFFFF) : B(0xFF1B1B1B);
        r["CsSubText"] = dark ? B(0xFFB4B4B4) : B(0xFF5C5C5C);
        r["CsFaintText"] = dark ? B(0xFF8A8A8A) : B(0xFF8E8E8E);
        r["CsButtonOn"] = dark ? B(0xFFFFFFFF) : B(0xFF1B1B1B);
        r["CsButtonOnText"] = dark ? B(0xFF1B1B1B) : B(0xFFFFFFFF);
        r["CsAccent"] = dark ? B(0xFF0078D4) : B(0xFF0067C0);
        r["CsAccentHover"] = dark ? B(0xFF1A86D9) : B(0xFF1975C5);
        r["CsError"] = dark ? B(0xFFFF99A4) : B(0xFFC42B1C);
        r["CsWarn"] = B(0xFFF7A30C);
        r["CsSkeleton"] = dark ? B(0x22FFFFFF) : B(0x16000000);
        Backdrop.ApplyAll();
    }
}

/// <summary>Only one Capslate per user; starting it again opens the existing one's input window.</summary>
public sealed class SingleInstance : IDisposable
{
    private const string MutexName = @"Local\Capslate.SingleInstance";
    private const string EventName = @"Local\Capslate.Activate";
    private readonly Mutex _mutex;
    private readonly EventWaitHandle _event;
    public bool IsFirst { get; }

    public SingleInstance()
    {
        _mutex = new Mutex(true, MutexName, out bool created);
        IsFirst = created;
        _event = new EventWaitHandle(false, EventResetMode.AutoReset, EventName);
    }

    public void SignalFirst() => _event.Set();

    /// <summary>Calls <paramref name="onActivate"/> on the UI thread whenever a second copy is started.</summary>
    public void Listen(Action onActivate)
    {
        var dispatcher = Application.Current.Dispatcher;
        var t = new Thread(() =>
        {
            while (true)
            {
                try { _event.WaitOne(); } catch (Exception) { return; }
                dispatcher.BeginInvoke(onActivate);
            }
        }) { IsBackground = true, Name = "Capslate.SingleInstance" };
        t.Start();
    }

    public void Dispose()
    {
        _event.Dispose();
        if (IsFirst) try { _mutex.ReleaseMutex(); } catch (Exception) { }
        _mutex.Dispose();
    }
}
