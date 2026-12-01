using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shell;
using Microsoft.Win32;

namespace Capslate.Platform;

/// <summary>
/// Frosted-glass windows on Windows 11: the system Acrylic backdrop (blurred, see-through), the closest
/// thing Windows has to the macOS glass material. Windows 10, older Windows 11 builds and PCs with
/// "Transparency effects" turned off get solid Fluent colors instead (see <see cref="Theme"/>).
/// </summary>
public static class Backdrop
{
    private static readonly List<WeakReference<Window>> Windows = new();

    /// <summary>Acrylic needs Windows 11 22H2 (build 22621) or later and transparency effects switched on.</summary>
    public static bool Supported
    {
        get
        {
            if (Environment.GetEnvironmentVariable("CAPSLATE_NO_GLASS") == "1") return false;
            if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22621)) return false;
            try
            {
                using var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
                return k?.GetValue("EnableTransparency") is not int v || v != 0;
            }
            catch (Exception) { return true; }
        }
    }

    /// <summary>Give <paramref name="w"/> the glass backdrop (when supported) and keep it in sync with the theme.</summary>
    public static void Attach(Window w)
    {
        Windows.Add(new WeakReference<Window>(w));
        if (new WindowInteropHelper(w).Handle != IntPtr.Zero) Apply(w);
        w.SourceInitialized += (_, _) => Apply(w);
        // WPF's Fluent theme may set its own (Mica) backdrop once the window is shown; put ours back.
        w.Loaded += (_, _) => Apply(w);
    }

    /// <summary>Re-apply to every attached window, e.g. after switching between light and dark.</summary>
    public static void ApplyAll()
    {
        foreach (var r in Windows)
            if (r.TryGetTarget(out var w) && new WindowInteropHelper(w).Handle != IntPtr.Zero) Apply(w);
    }

    private static void Apply(Window w)
    {
        var hwnd = new WindowInteropHelper(w).Handle;
        if (hwnd == IntPtr.Zero) return;

        int dark = Theme.IsDark(AppSettings.Shared.Theme) ? 1 : 0;
        Win32.DwmSetWindowAttribute(hwnd, Win32.DWMWA_USE_IMMERSIVE_DARK_MODE, ref dark, sizeof(int));
        int round = Win32.DWMWCP_ROUND; // ignored on Windows 10
        Win32.DwmSetWindowAttribute(hwnd, Win32.DWMWA_WINDOW_CORNER_PREFERENCE, ref round, sizeof(int));

        if (!Theme.Glass) return;
        try
        {
            // Let the backdrop show through: transparent WPF surface and a DWM frame covering the whole window.
            if (HwndSource.FromHwnd(hwnd) is { CompositionTarget: { } target }) target.BackgroundColor = Colors.Transparent;
            if (WindowChrome.GetWindowChrome(w) is { } chrome) chrome.GlassFrameThickness = new Thickness(-1);
            var m = new Win32.MARGINS { Left = -1, Right = -1, Top = -1, Bottom = -1 };
            Win32.DwmExtendFrameIntoClientArea(hwnd, ref m);
            int type = Win32.DWMSBT_TRANSIENTWINDOW;
            Win32.DwmSetWindowAttribute(hwnd, Win32.DWMWA_SYSTEMBACKDROP_TYPE, ref type, sizeof(int));
        }
        catch (Exception) { /* keep whatever the window has; its tint brushes still keep the text readable */ }
    }
}
