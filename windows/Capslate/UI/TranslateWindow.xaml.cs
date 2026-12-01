using System;
using System.ComponentModel;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using Capslate.Core;
using Capslate.Platform;
using WinForms = System.Windows.Forms;

namespace Capslate.UI;

/// <summary>The floating translate window: source text on top, one card per translation service below.</summary>
public partial class TranslateWindow : Window
{
    public TranslateModel Model { get; } = new();
    public event Action? PasteImageRequested;
    public event Action? HistoryRequested;
    public event Action? SettingsRequested;

    private IntPtr _hwnd;

    public TranslateWindow()
    {
        InitializeComponent();
        DataContext = Model;
        SourceInitialized += (_, _) =>
        {
            _hwnd = new WindowInteropHelper(this).Handle;
            int round = Win32.DWMWCP_ROUND; // Windows 11 rounded corners; ignored on Windows 10
            Win32.DwmSetWindowAttribute(_hwnd, Win32.DWMWA_WINDOW_CORNER_PREFERENCE, ref round, sizeof(int));
        };
        Deactivated += (_, _) => { if (!Model.Pinned && IsVisible) HideWindow(); };
        PreviewKeyDown += OnPreviewKeyDown;
    }

    // MARK: Show / hide

    /// <param name="activate">false shows the window without taking focus (clipboard watch).</param>
    public void ShowWindow(bool focusInput = false, bool activate = true)
    {
        bool wasVisible = IsVisible;
        SizeToContent = SizeToContent.Height;
        if (!wasVisible)
        {
            ShowActivated = activate;
            new WindowInteropHelper(this).EnsureHandle();
            Place();
            Show();
        }
        if (activate)
        {
            Activate();
            if (_hwnd != IntPtr.Zero) Win32.SetForegroundWindow(_hwnd);
        }
        FitMaxHeight();
        if (focusInput)
        {
            SourceBox.Focus();
            Keyboard.Focus(SourceBox);
            SourceBox.CaretIndex = SourceBox.Text.Length;
        }
    }

    public void HideWindow()
    {
        if (_hwnd != IntPtr.Zero && Win32.GetWindowRect(_hwnd, out var r))
            AppSettings.Shared.LastWindowPos = (r.Left, r.Top);
        Hide();
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        // The window lives for the whole session; closing just hides it.
        e.Cancel = true;
        HideWindow();
    }

    /// <summary>Put the window next to the mouse (or where it was last time), kept inside that monitor's work area.</summary>
    private void Place()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        Win32.GetCursorPos(out var cursor);
        int x, y;
        if (AppSettings.Shared.WindowPosition == "last" && AppSettings.Shared.LastWindowPos is { } last)
        {
            x = last.X;
            y = last.Y;
        }
        else
        {
            x = cursor.X + 12;
            y = cursor.Y + 12;
        }
        Win32.SetWindowPos(hwnd, IntPtr.Zero, x, y, 0, 0, Win32.SWP_NOSIZE | Win32.SWP_NOZORDER | Win32.SWP_NOACTIVATE);
        Clamp(hwnd);
    }

    private static void Clamp(IntPtr hwnd)
    {
        if (!Win32.GetWindowRect(hwnd, out var r)) return;
        var wa = WinForms.Screen.FromPoint(new System.Drawing.Point(r.Left + 20, r.Top + 20)).WorkingArea;
        int w = r.Right - r.Left, h = r.Bottom - r.Top;
        int x = Math.Min(Math.Max(r.Left, wa.Left + 8), wa.Right - w - 8);
        int y = Math.Min(Math.Max(r.Top, wa.Top + 8), wa.Bottom - Math.Min(h, wa.Height - 16) - 8);
        x = Math.Max(x, wa.Left);
        y = Math.Max(y, wa.Top);
        if (x != r.Left || y != r.Top)
            Win32.SetWindowPos(hwnd, IntPtr.Zero, x, y, 0, 0, Win32.SWP_NOSIZE | Win32.SWP_NOZORDER | Win32.SWP_NOACTIVATE);
    }

    /// <summary>Never grow past the bottom of the screen; the result list scrolls instead.</summary>
    private void FitMaxHeight()
    {
        if (_hwnd == IntPtr.Zero || !Win32.GetWindowRect(_hwnd, out var r)) return;
        var wa = WinForms.Screen.FromHandle(_hwnd).WorkingArea;
        double scale = VisualTreeHelper.GetDpi(this).DpiScaleY;
        MaxHeight = Math.Max(MinHeight, (wa.Bottom - Math.Max(r.Top, wa.Top) - 8) / scale);
    }

    protected override void OnRenderSizeChanged(SizeChangedInfo info)
    {
        base.OnRenderSizeChanged(info);
        if (IsVisible && _hwnd != IntPtr.Zero && info.HeightChanged) FitMaxHeight();
    }

    // MARK: Keys

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            HideWindow();
        }
        else if (e.Key == Key.Enter && (Keyboard.Modifiers & ModifierKeys.Control) != 0)
        {
            e.Handled = true;
            Model.Translate();
        }
    }

    // MARK: Buttons

    private void Drag_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed) DragMove();
    }

    private void Pin_Click(object sender, RoutedEventArgs e) => Model.Pinned = !Model.Pinned;
    private void Clipboard_Click(object sender, RoutedEventArgs e) => AppSettings.Shared.ClipboardWatch = !AppSettings.Shared.ClipboardWatch;
    private void PasteImage_Click(object sender, RoutedEventArgs e) => PasteImageRequested?.Invoke();
    private void History_Click(object sender, RoutedEventArgs e) => HistoryRequested?.Invoke();
    private void Settings_Click(object sender, RoutedEventArgs e) => SettingsRequested?.Invoke();
    private void Close_Click(object sender, RoutedEventArgs e) => HideWindow();
    private void Swap_Click(object sender, RoutedEventArgs e) => Model.SwapLangs();
    private void Translate_Click(object sender, RoutedEventArgs e) => Model.Translate();

    private void ClearSource_Click(object sender, RoutedEventArgs e)
    {
        Model.Reset();
        SourceBox.Focus();
    }

    private void CopySource_Click(object sender, RoutedEventArgs e) => ClipboardUtil.SetText(Model.Source);

    private static ResultItem? ItemOf(object sender) => (sender as FrameworkElement)?.DataContext as ResultItem;

    private void Camel_Click(object sender, RoutedEventArgs e)
    {
        if (ItemOf(sender) is { } i) ClipboardUtil.SetText(TextCase.Camel(i.Text));
    }

    private void Snake_Click(object sender, RoutedEventArgs e)
    {
        if (ItemOf(sender) is { } i) ClipboardUtil.SetText(TextCase.Snake(i.Text));
    }

    private async void CopyResult_Click(object sender, RoutedEventArgs e)
    {
        if (ItemOf(sender) is not { } i || sender is not Button b) return;
        ClipboardUtil.SetText(i.Text);
        b.Content = ""; // check mark
        b.Tag = "on";
        await Task.Delay(1200);
        b.Content = "";
        b.Tag = null;
    }
}
