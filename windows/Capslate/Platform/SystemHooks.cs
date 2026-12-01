using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;
using Capslate.Core;

namespace Capslate.Platform;

/// <summary>An invisible message-only window that receives global hotkeys and clipboard notifications.</summary>
public sealed class MessageWindow : IDisposable
{
    private readonly HwndSource _src;
    public IntPtr Handle => _src.Handle;
    public event Action<int>? HotKey;
    public event Action? ClipboardUpdate;

    public MessageWindow()
    {
        var p = new HwndSourceParameters("CapslateMessages") { ParentWindow = new IntPtr(-3), WindowStyle = 0 }; // HWND_MESSAGE
        _src = new HwndSource(p);
        _src.AddHook(WndProc);
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == Win32.WM_HOTKEY) { HotKey?.Invoke(wParam.ToInt32()); handled = true; }
        else if (msg == Win32.WM_CLIPBOARDUPDATE) { ClipboardUpdate?.Invoke(); handled = true; }
        return IntPtr.Zero;
    }

    public void Dispose() => _src.Dispose();
}

public sealed class HotKeys
{
    private readonly MessageWindow _win;
    private readonly Dictionary<int, HotAction> _ids = new();
    public event Action<HotAction>? Pressed;

    public HotKeys(MessageWindow win)
    {
        _win = win;
        _win.HotKey += id => { if (_ids.TryGetValue(id, out var a)) Pressed?.Invoke(a); };
    }

    public void UnregisterAll()
    {
        foreach (var id in _ids.Keys) Win32.UnregisterHotKey(_win.Handle, id);
        _ids.Clear();
    }

    /// <summary>Registers all shortcuts; returns descriptions of the ones another program already owns.</summary>
    public List<string> RegisterAll(IReadOnlyDictionary<HotAction, Shortcut> map)
    {
        UnregisterAll();
        var failed = new List<string>();
        int next = 1;
        foreach (var a in HotActions.All)
        {
            int id = next++;
            if (!map.TryGetValue(a, out var s)) continue;
            if (Win32.RegisterHotKey(_win.Handle, id, s.Modifiers | Win32.MOD_NOREPEAT, s.Key)) _ids[id] = a;
            else failed.Add($"{a.Title()} {s.Display}");
        }
        return failed;
    }
}

/// <summary>Clipboard helpers that retry: another program briefly holding the clipboard is common on Windows.</summary>
public static class ClipboardUtil
{
    private static T? Retry<T>(Func<T> f)
    {
        for (int i = 0; i < 5; i++)
        {
            try { return f(); }
            catch (COMException) { System.Threading.Thread.Sleep(30); }
            catch (ExternalException) { System.Threading.Thread.Sleep(30); }
        }
        return default;
    }

    public static string? GetText() => Retry(() => Clipboard.ContainsText() ? Clipboard.GetText() : null);

    public static System.Windows.Media.Imaging.BitmapSource? GetImage() =>
        Retry(() => Clipboard.ContainsImage() ? Clipboard.GetImage() : null);

    public static bool HasFileImage(out string? path)
    {
        path = null;
        var files = Retry(() => Clipboard.ContainsFileDropList() ? Clipboard.GetFileDropList() : null);
        if (files == null) return false;
        foreach (var f in files)
        {
            var ext = System.IO.Path.GetExtension(f ?? "").ToLowerInvariant();
            if (ext is ".png" or ".jpg" or ".jpeg" or ".bmp" or ".gif" or ".tif" or ".tiff" or ".webp")
            {
                path = f;
                return true;
            }
        }
        return false;
    }

    /// <summary>Copy text; the clipboard watcher ignores this write.</summary>
    public static void SetText(string s)
    {
        Retry(() => { Clipboard.SetDataObject(s, true); return true; });
        ClipboardWatcher.Shared?.IgnoreCurrent();
    }

    public static IDataObject? Snapshot()
    {
        return Retry(() =>
        {
            var src = Clipboard.GetDataObject();
            if (src == null) return null;
            var copy = new DataObject();
            foreach (var f in src.GetFormats(false))
            {
                try { var d = src.GetData(f, false); if (d != null) copy.SetData(f, d, false); }
                catch (Exception) { /* some formats can't be read back; skip them */ }
            }
            return (IDataObject)copy;
        });
    }

    public static void Restore(IDataObject? saved)
    {
        Retry(() =>
        {
            if (saved == null || saved.GetFormats(false).Length == 0) Clipboard.Clear();
            else Clipboard.SetDataObject(saved, true);
            return true;
        });
    }
}

public sealed class ClipboardWatcher
{
    public static ClipboardWatcher? Shared { get; private set; }
    private readonly MessageWindow _win;
    private bool _on;
    private uint _ignoreSeq;
    public bool Suspended { get; set; }
    public event Action<string>? Text;

    public ClipboardWatcher(MessageWindow win)
    {
        _win = win;
        Shared = this;
        _win.ClipboardUpdate += OnUpdate;
    }

    public void Start()
    {
        if (_on) return;
        _on = Win32.AddClipboardFormatListener(_win.Handle);
        IgnoreCurrent();
    }

    public void Stop()
    {
        if (!_on) return;
        Win32.RemoveClipboardFormatListener(_win.Handle);
        _on = false;
    }

    /// <summary>Mark the current clipboard content as seen (used after our own writes).</summary>
    public void IgnoreCurrent() => _ignoreSeq = Win32.GetClipboardSequenceNumber();

    private async void OnUpdate()
    {
        var seq = Win32.GetClipboardSequenceNumber();
        if (!_on || Suspended || seq == _ignoreSeq) return;
        _ignoreSeq = seq;
        // Let the copying program finish writing all formats before reading.
        await Task.Delay(60);
        if (Suspended) return;
        var s = ClipboardUtil.GetText();
        if (!string.IsNullOrWhiteSpace(s)) Text?.Invoke(s);
    }
}
