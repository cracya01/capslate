using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Capslate.Core;
using Capslate.Platform;

namespace Capslate.UI;

/// <summary>Settings: general, shortcuts, translation sources, history. Port of SettingsUI.swift.</summary>
public partial class SettingsWindow : Window
{
    private readonly AppSettings _s = AppSettings.Shared;
    private bool _loading;

    /// <summary>Raised while a shortcut box is recording, so the app can release its global hotkeys.</summary>
    public event Action<bool>? Recording;

    private sealed record OcrChoice(string Tag, string Name);

    public SettingsWindow()
    {
        InitializeComponent();
        Backdrop.Attach(this); // frosted glass on Windows 11
        BuildShortcutRows();
        History.Shared.Changed += () => Dispatcher.BeginInvoke(RefreshHistory);
        _s.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(AppSettings.ClipboardWatch)) WatchBox.IsChecked = _s.ClipboardWatch;
            if (e.PropertyName == nameof(AppSettings.HotkeysDisabled)) HotkeysOffBox.IsChecked = _s.HotkeysDisabled;
        };
        var ver = typeof(SettingsWindow).Assembly.GetName().Version;
        AboutText.Text = $"Capslate for Windows {ver?.ToString(3)} · 设置、密钥和翻译记录都只保存在这台电脑的 %APPDATA%\\Capslate 里。";
    }

    public void ShowTab(string? tab = null)
    {
        LoadAll();
        Tabs.SelectedItem = tab switch
        {
            "providers" => ProvidersTab,
            "history" => HistoryTab,
            "shortcuts" => ShortcutsTab,
            "general" => GeneralTab,
            _ => Tabs.SelectedItem ?? GeneralTab,
        };
        if (!IsVisible) Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        e.Cancel = true;
        Hide();
    }

    private void LoadAll()
    {
        _loading = true;
        try
        {
            ThemeBox.SelectedItem = ThemeBox.Items.Cast<ComboBoxItem>().FirstOrDefault(i => (string)i.Tag == _s.Theme) ?? ThemeBox.Items[0];
            FontSlider.Value = _s.FontSize;
            FontValue.Text = ((int)_s.FontSize).ToString();
            PositionBox.SelectedItem = PositionBox.Items.Cast<ComboBoxItem>().FirstOrDefault(i => (string)i.Tag == _s.WindowPosition) ?? PositionBox.Items[0];
            MergeBox.IsChecked = _s.MergeLines;
            WatchBox.IsChecked = _s.ClipboardWatch;
            try { AutostartBox.IsChecked = Autostart.Enabled; } catch (Exception) { AutostartBox.IsChecked = false; }
            HotkeysOffBox.IsChecked = _s.HotkeysDisabled;
            LoadOcr();
            RefreshShortcuts();
            RefreshProviders(_selected?.Id);
            RefreshHistory();
        }
        finally { _loading = false; }
    }

    // MARK: General

    private void ThemeBox_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || ThemeBox.SelectedItem is not ComboBoxItem i) return;
        _s.Theme = (string)i.Tag;
    }

    private void FontSlider_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (FontValue == null) return;
        FontValue.Text = ((int)FontSlider.Value).ToString();
        if (!_loading) _s.FontSize = FontSlider.Value;
    }

    private void PositionBox_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || PositionBox.SelectedItem is not ComboBoxItem i) return;
        _s.WindowPosition = (string)i.Tag;
    }

    private void MergeBox_Click(object sender, RoutedEventArgs e) => _s.MergeLines = MergeBox.IsChecked == true;
    private void WatchBox_Click(object sender, RoutedEventArgs e) => _s.ClipboardWatch = WatchBox.IsChecked == true;

    private void AutostartBox_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Autostart.Set(AutostartBox.IsChecked == true);
            AutostartNote.Visibility = Visibility.Collapsed;
        }
        catch (Exception ex)
        {
            AutostartNote.Text = "设置失败：" + ex.Message;
            AutostartNote.Visibility = Visibility.Visible;
        }
        try { AutostartBox.IsChecked = Autostart.Enabled; } catch (Exception) { }
    }

    private void LoadOcr()
    {
        IReadOnlyList<(string Tag, string Name)> langs;
        try { langs = OcrService.Available(); }
        catch (Exception) { langs = Array.Empty<(string, string)>(); }

        var choices = new List<OcrChoice>
        {
            new(OcrService.Auto, "PaddleOCR（英日西葡法德中等，自动，推荐）"),
        };
        choices.AddRange(langs.Select(l => new OcrChoice(OcrService.WinPrefix + l.Tag, $"Windows 自带识字：{l.Name}")));
        if (OcrService.IsWindowsChoice(_s.OcrLanguage) && choices.All(c => c.Tag != OcrService.WinPrefix + OcrService.WindowsTag(_s.OcrLanguage)))
            choices.Add(new OcrChoice(OcrService.WinPrefix + OcrService.WindowsTag(_s.OcrLanguage), $"Windows 自带识字：{OcrService.WindowsTag(_s.OcrLanguage)}（没装）"));
        var current = OcrService.IsWindowsChoice(_s.OcrLanguage) ? OcrService.WinPrefix + OcrService.WindowsTag(_s.OcrLanguage) : _s.OcrLanguage;
        bool was = _loading;
        _loading = true;
        OcrLangBox.ItemsSource = choices;
        OcrLangBox.SelectedItem = choices.FirstOrDefault(c => c.Tag == current) ?? choices[0];
        _loading = was;

        OcrInstalled.Text =
            "PaddleOCR 随程序自带、离线运行，不用选语言：一个多语模型同时认英文、日文、中文、西班牙文、葡萄牙文、法文、德文等（含 á é ñ ç ã õ 等重音字母），一张图里混着几种语言也行。" +
            (langs.Count == 0 ? "" : "\nWindows 自带识字已装的语言：" + string.Join("、", langs.Select(l => l.Name)) + "。");

        if (PaddleOcr.LoadError is { } err)
        {
            OcrHintTitle.Text = "PaddleOCR 没能加载，现在识字用的是 Windows 自带识字";
            OcrHintBody.Text = "原因：" + err + "\nWindows 自带识字只认已装语言的文字。要认日文、西班牙文等，可以在「设置 → 时间和语言 → 语言和区域」里添加对应语言。";
            OcrHintPanel.Visibility = Visibility.Visible;
        }
        else OcrHintPanel.Visibility = Visibility.Collapsed;
    }

    private void OcrLangBox_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || OcrLangBox.SelectedItem is not OcrChoice c) return;
        _s.OcrLanguage = c.Tag;
    }

    private void OpenLanguageSettings_Click(object sender, RoutedEventArgs e)
    {
        try { Process.Start(new ProcessStartInfo("ms-settings:regionlanguage") { UseShellExecute = true }); }
        catch (Exception) { }
    }

    private void RecheckOcr_Click(object sender, RoutedEventArgs e) => LoadOcr();

    // MARK: Shortcuts

    private readonly Dictionary<HotAction, TextBox> _recorders = new();

    private void BuildShortcutRows()
    {
        int row = 0;
        foreach (var a in HotActions.All)
        {
            ShortcutGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var label = new TextBlock { Text = a.Title(), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 6, 0, 6) };
            Grid.SetRow(label, row);
            ShortcutGrid.Children.Add(label);

            var box = new TextBox
            {
                IsReadOnly = true, IsReadOnlyCaretVisible = false, Tag = a, Cursor = Cursors.Hand,
                HorizontalContentAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 4, 0, 4),
            };
            box.GotKeyboardFocus += (_, _) => { box.Text = "请按下快捷键…"; Recording?.Invoke(true); };
            box.LostKeyboardFocus += (_, _) => { ShowShortcut(box, a); Recording?.Invoke(false); };
            box.PreviewKeyDown += Recorder_KeyDown;
            Grid.SetRow(box, row);
            Grid.SetColumn(box, 1);
            ShortcutGrid.Children.Add(box);
            _recorders[a] = box;

            var clear = new Button { Content = "清除", Margin = new Thickness(8, 4, 0, 4), Tag = a };
            clear.Click += (_, _) => _s.SetShortcut(a, null);
            Grid.SetRow(clear, row);
            Grid.SetColumn(clear, 2);
            ShortcutGrid.Children.Add(clear);
            row++;
        }
        _s.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(AppSettings.Shortcuts)) RefreshShortcuts(); };
    }

    private void ShowShortcut(TextBox box, HotAction a) =>
        box.Text = _s.Shortcuts.TryGetValue(a, out var s) ? s.Display : "未设置";

    private void RefreshShortcuts()
    {
        foreach (var (a, box) in _recorders) if (!box.IsKeyboardFocused) ShowShortcut(box, a);
    }

    public void SetHotkeyFailures(IReadOnlyList<string> failed)
    {
        HotkeyFailures.Text = failed.Count == 0 ? "" : "注册失败（被其他软件占用）：" + string.Join("、", failed);
        HotkeyFailures.Visibility = failed.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    private void Recorder_KeyDown(object sender, KeyEventArgs e)
    {
        if (sender is not TextBox box || box.Tag is not HotAction a) return;
        e.Handled = true;
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (key == Key.Escape) { Keyboard.ClearFocus(); FocusManager.SetFocusedElement(this, null); Tabs.Focus(); return; }
        if (key is Key.Delete or Key.Back)
        {
            _s.SetShortcut(a, null);
            Tabs.Focus();
            return;
        }
        if (key is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt or Key.LeftShift or Key.RightShift
            or Key.LWin or Key.RWin or Key.ImeProcessed or Key.DeadCharProcessed) return;

        int mods = 0;
        var m = Keyboard.Modifiers;
        if ((m & ModifierKeys.Alt) != 0) mods |= Shortcut.Alt;
        if ((m & ModifierKeys.Control) != 0) mods |= Shortcut.Ctrl;
        if ((m & ModifierKeys.Shift) != 0) mods |= Shortcut.Shift;
        if ((m & ModifierKeys.Windows) != 0) mods |= Shortcut.Win;
        if ((mods & (Shortcut.Alt | Shortcut.Ctrl | Shortcut.Win)) == 0)
        {
            box.Text = "要包含 Ctrl、Alt 或 Win";
            System.Media.SystemSounds.Beep.Play();
            return;
        }
        int vk = KeyInterop.VirtualKeyFromKey(key);
        _s.SetShortcut(a, new Shortcut(mods, vk));
        Tabs.Focus();
    }

    private void HotkeysOffBox_Click(object sender, RoutedEventArgs e) => _s.HotkeysDisabled = HotkeysOffBox.IsChecked == true;
    private void ResetShortcuts_Click(object sender, RoutedEventArgs e) => _s.ResetShortcuts();

    // MARK: Providers

    private Provider? _selected;
    private CancellationTokenSource? _testCts;

    private void RefreshProviders(string? selectId)
    {
        bool was = _loading;
        _loading = true;
        ProviderList.ItemsSource = null;
        ProviderList.ItemsSource = _s.Providers;
        _loading = was;
        ProviderList.SelectedItem = _s.Providers.FirstOrDefault(p => p.Id == selectId) ?? _s.Providers.FirstOrDefault();
        if (ProviderList.SelectedItem == null) LoadEditor(null);
    }

    private void ProviderList_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_loading) return;
        LoadEditor(ProviderList.SelectedItem as Provider);
    }

    private void LoadEditor(Provider? p)
    {
        _selected = p;
        _testCts?.Cancel();
        TestNote.Text = "";
        KeyNote.Text = "";
        Editor.Visibility = p == null ? Visibility.Collapsed : Visibility.Visible;
        NoProvider.Visibility = p == null ? Visibility.Visible : Visibility.Collapsed;
        if (p == null) return;

        bool was = _loading;
        _loading = true;
        EditorKind.Text = p.Kind.Label();
        NameBox.Text = p.Name;
        BaseUrlBox.Text = p.BaseUrl;
        ModelBox.Text = p.Model;
        PromptBox.Text = p.Prompt;
        KeyBox.Password = KeyStore.Read(p.KeyAccount);
        _loading = was;

        bool openai = p.Kind == ProviderKind.OpenAI;
        ModelRow.Visibility = openai ? Visibility.Visible : Visibility.Collapsed;
        PromptRow.Visibility = openai ? Visibility.Visible : Visibility.Collapsed;
        KeyRow.Visibility = p.NeedsKey ? Visibility.Visible : Visibility.Collapsed;
        GoogleNote.Visibility = p.Kind == ProviderKind.Google ? Visibility.Visible : Visibility.Collapsed;
        BaseUrlHint.Text = p.Kind switch
        {
            ProviderKind.OpenAI => "例如 https://api.deepseek.com、https://api.openai.com/v1、http://localhost:11434/v1（Ollama）",
            ProviderKind.Google => "默认 https://translate.googleapis.com",
            _ => "留空自动：:fx 结尾的免费 key 用 api-free.deepl.com",
        };
    }

    private void ProviderField_Changed(object sender, TextChangedEventArgs e)
    {
        if (_loading || _selected == null) return;
        bool nameChanged = _selected.Name != NameBox.Text;
        _selected.Name = NameBox.Text;
        _selected.BaseUrl = BaseUrlBox.Text;
        _selected.Model = ModelBox.Text;
        _selected.Prompt = PromptBox.Text;
        _s.ProvidersChanged();
        if (nameChanged) ProviderList.Items.Refresh();
    }

    private void ProviderEnabled_Click(object sender, RoutedEventArgs e) => _s.ProvidersChanged();

    private void SaveKey_Click(object sender, RoutedEventArgs e)
    {
        if (_selected == null) return;
        KeyStore.Save(_selected.KeyAccount, KeyBox.Password.Trim());
        KeyNote.Text = "密钥已保存";
    }

    private void ResetPrompt_Click(object sender, RoutedEventArgs e) => PromptBox.Text = Provider.DefaultPrompt;

    private void AddProvider_Click(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu { PlacementTarget = AddButton, Placement = System.Windows.Controls.Primitives.PlacementMode.Top };
        void Item(string title, Func<Provider> make)
        {
            var mi = new MenuItem { Header = title };
            mi.Click += (_, _) =>
            {
                var p = make();
                _s.Providers.Add(p);
                _s.ProvidersChanged();
                RefreshProviders(p.Id);
            };
            menu.Items.Add(mi);
        }
        Item("DeepSeek", Provider.DeepSeek);
        Item("OpenAI 兼容（OpenAI / Ollama / 其他）", Provider.OpenAICompatible);
        Item("谷歌翻译（免费）", Provider.GoogleFree);
        Item("DeepL", Provider.DeepLApi);
        menu.IsOpen = true;
    }

    private void RemoveProvider_Click(object sender, RoutedEventArgs e)
    {
        if (_selected == null) return;
        var p = _selected;
        var r = MessageBox.Show(this, "它保存的密钥也会一起删除。", $"删除翻译源「{p.Name}」？", MessageBoxButton.OKCancel, MessageBoxImage.Question);
        if (r != MessageBoxResult.OK) return;
        KeyStore.Save(p.KeyAccount, "");
        _s.Providers.Remove(p);
        _s.ProvidersChanged();
        RefreshProviders(null);
    }

    private void Move(int delta)
    {
        if (_selected == null) return;
        int i = _s.Providers.IndexOf(_selected), j = i + delta;
        if (i < 0 || j < 0 || j >= _s.Providers.Count) return;
        (_s.Providers[i], _s.Providers[j]) = (_s.Providers[j], _s.Providers[i]);
        _s.ProvidersChanged();
        RefreshProviders(_selected.Id);
    }

    private void MoveUp_Click(object sender, RoutedEventArgs e) => Move(-1);
    private void MoveDown_Click(object sender, RoutedEventArgs e) => Move(1);

    private async void Test_Click(object sender, RoutedEventArgs e)
    {
        if (_selected == null) return;
        var p = _selected.Clone();
        var key = KeyStore.Read(p.KeyAccount);
        if (p.NeedsKey && KeyBox.Password.Trim() != key)
        {
            TestNote.Text = "先点「保存密钥」再测试";
            return;
        }
        _testCts?.Cancel();
        var cts = new CancellationTokenSource();
        _testCts = cts;
        TestButton.IsEnabled = false;
        TestButton.Content = "测试中…";
        TestNote.Text = "";
        var output = "";
        try
        {
            await Engines.RunAsync(p, key, "Hello, world", Lang.AutoSource, "中文(简体)", s => output += s, cts.Token);
            if (!cts.IsCancellationRequested) TestNote.Text = "✅ 可用：Hello, world → " + output;
        }
        catch (Exception ex)
        {
            if (!cts.IsCancellationRequested) TestNote.Text = "❌ " + ex.Message;
        }
        finally
        {
            TestButton.IsEnabled = true;
            TestButton.Content = "测试";
        }
    }

    // MARK: History

    private void RefreshHistory()
    {
        var h = History.Shared;
        var selectedId = (HistoryList.SelectedItem as HistoryEntry)?.Id;
        HistoryList.ItemsSource = null;
        HistoryList.ItemsSource = h.Entries;
        HistoryList.SelectedItem = h.Entries.FirstOrDefault(x => x.Id == selectedId);
        HistoryCount.Text = $"共 {h.Entries.Count} 条（最多 {History.Limit}）";
        ClearHistoryButton.IsEnabled = h.Entries.Count > 0;
        ShowHistoryDetail(HistoryList.SelectedItem as HistoryEntry);
    }

    private void HistoryList_Changed(object sender, SelectionChangedEventArgs e) =>
        ShowHistoryDetail(HistoryList.SelectedItem as HistoryEntry);

    private void ShowHistoryDetail(HistoryEntry? entry)
    {
        HistoryDetail.Children.Clear();
        HistoryEmpty.Text = History.Shared.Entries.Count == 0 ? "还没有翻译记录" : "选择左侧的一条记录";
        HistoryEmpty.Visibility = entry == null ? Visibility.Visible : Visibility.Collapsed;
        if (entry == null) return;

        HistoryDetail.Children.Add(Block("原文", entry.Source));
        foreach (var r in entry.Results) HistoryDetail.Children.Add(Block(r.Name, r.Text));
        var del = new Button { Content = "删除这条记录", HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 4, 0, 0) };
        del.Click += (_, _) => History.Shared.Delete(entry.Id);
        HistoryDetail.Children.Add(del);
    }

    private static FrameworkElement Block(string title, string text)
    {
        var copy = new Button { Content = "复制", Padding = new Thickness(8, 2, 8, 2) };
        copy.Click += (_, _) => ClipboardUtil.SetText(text);
        DockPanel.SetDock(copy, Dock.Right);
        var head = new DockPanel { Margin = new Thickness(0, 0, 0, 4) };
        head.Children.Add(copy);
        head.Children.Add(new TextBlock { Text = title, FontWeight = FontWeights.SemiBold, Opacity = 0.7, VerticalAlignment = VerticalAlignment.Center });
        var body = new TextBox { Text = text, IsReadOnly = true, TextWrapping = TextWrapping.Wrap, BorderThickness = new Thickness(0), Background = System.Windows.Media.Brushes.Transparent };
        var panel = new StackPanel();
        panel.Children.Add(head);
        panel.Children.Add(body);
        return new Border
        {
            Child = panel, Padding = new Thickness(10), Margin = new Thickness(0, 0, 0, 12), CornerRadius = new CornerRadius(8),
            Background = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromArgb(0x14, 0x80, 0x80, 0x80)),
        };
    }

    private void ClearHistory_Click(object sender, RoutedEventArgs e)
    {
        if (MessageBox.Show(this, "清空全部翻译记录？", "Capslate", MessageBoxButton.OKCancel, MessageBoxImage.Question) == MessageBoxResult.OK)
            History.Shared.Clear();
    }
}
