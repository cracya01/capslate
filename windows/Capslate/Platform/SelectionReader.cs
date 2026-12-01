using System;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Automation;
using System.Windows.Automation.Text;

namespace Capslate.Platform;

/// <summary>Reads the text selected in whatever program has focus.</summary>
public static class SelectionReader
{
    /// <summary>Try UI Automation first, then fall back to simulating Ctrl+C (the clipboard is restored afterwards).</summary>
    public static async Task<string?> GetAsync()
    {
        var viaUia = Task.Run(ViaUia);
        // Some programs answer UI Automation slowly or never; don't let them stall the hotkey.
        if (await Task.WhenAny(viaUia, Task.Delay(400)) == viaUia && !string.IsNullOrWhiteSpace(viaUia.Result))
            return viaUia.Result;
        return await ViaCopyAsync();
    }

    private static string? ViaUia()
    {
        try
        {
            var el = AutomationElement.FocusedElement;
            if (el == null) return null;
            if (!el.TryGetCurrentPattern(TextPattern.Pattern, out var obj) || obj is not TextPattern tp) return null;
            var ranges = tp.GetSelection();
            if (ranges == null || ranges.Length == 0) return null;
            var sb = new StringBuilder();
            foreach (TextPatternRange r in ranges) sb.Append(r.GetText(-1));
            var s = sb.ToString();
            return string.IsNullOrWhiteSpace(s) ? null : s;
        }
        catch (Exception) { return null; }
    }

    private static async Task<string?> ViaCopyAsync()
    {
        // The hotkey's own modifier (e.g. Alt) may still be held; Ctrl+C sent now would arrive as Ctrl+Alt+C.
        for (int i = 0; i < 20 && Win32.AnyModifierDown(); i++) await Task.Delay(40);
        if (Win32.AnyModifierDown())
        {
            // Still held: release them for the target program. A Ctrl tap first stops a lone Alt release
            // from opening the program's menu bar.
            Win32.SendKeys(Win32.Key(Win32.VK_CONTROL, false), Win32.Key(Win32.VK_CONTROL, true));
            foreach (var vk in new[] { Win32.VK_MENU, Win32.VK_SHIFT, Win32.VK_LWIN, Win32.VK_RWIN })
                if (Win32.IsDown(vk)) Win32.SendKeys(Win32.Key((ushort)vk, true));
        }

        var watcher = ClipboardWatcher.Shared;
        if (watcher != null) watcher.Suspended = true;
        var saved = ClipboardUtil.Snapshot();
        var before = Win32.GetClipboardSequenceNumber();
        try
        {
            Win32.SendKeys(
                Win32.Key(Win32.VK_CONTROL, false), Win32.Key(Win32.VK_C, false),
                Win32.Key(Win32.VK_C, true), Win32.Key(Win32.VK_CONTROL, true));

            string? text = null;
            bool changed = false;
            for (int i = 0; i < 12; i++)
            {
                await Task.Delay(50);
                if (Win32.GetClipboardSequenceNumber() != before)
                {
                    changed = true;
                    await Task.Delay(30); // let the program finish writing
                    text = ClipboardUtil.GetText();
                    break;
                }
            }
            if (changed) ClipboardUtil.Restore(saved);
            return text;
        }
        finally
        {
            watcher?.IgnoreCurrent();
            if (watcher != null) watcher.Suspended = false;
        }
    }
}
