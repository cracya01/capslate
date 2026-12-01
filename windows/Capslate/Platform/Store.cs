using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Capslate.Core;

namespace Capslate.Platform;

/// <summary>Everything is kept in %APPDATA%\Capslate on this PC only.</summary>
public static class AppPaths
{
    public static string Dir
    {
        get
        {
            var d = Environment.GetEnvironmentVariable("CAPSLATE_DATA_DIR") is { Length: > 0 } custom
                ? custom
                : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Capslate");
            Directory.CreateDirectory(d);
            return d;
        }
    }

    public static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    /// <summary>Write via a temp file so a crash mid-write can't leave a truncated settings file.</summary>
    public static void WriteAtomic(string path, byte[] data)
    {
        var tmp = path + ".tmp";
        File.WriteAllBytes(tmp, data);
        File.Move(tmp, path, true);
    }
}

/// <summary>
/// API keys, encrypted with Windows DPAPI for the current Windows user (keys.dat). They are never
/// written into settings.json and never leave this PC except in requests to the service they belong to.
/// </summary>
public static class KeyStore
{
    private static string FilePath => Path.Combine(AppPaths.Dir, "keys.dat");
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("Capslate.keys.v1");
    private static Dictionary<string, string>? _cache;

    private static Dictionary<string, string> Load()
    {
        if (_cache != null) return _cache;
        _cache = new Dictionary<string, string>();
        try
        {
            if (File.Exists(FilePath))
            {
                var plain = ProtectedData.Unprotect(File.ReadAllBytes(FilePath), Entropy, DataProtectionScope.CurrentUser);
                _cache = JsonSerializer.Deserialize<Dictionary<string, string>>(plain) ?? new();
            }
        }
        catch (Exception) { /* unreadable (e.g. copied from another PC): start empty */ }
        return _cache;
    }

    public static string Read(string account) => Load().TryGetValue(account, out var v) ? v : "";

    public static void Save(string account, string value)
    {
        var keys = Load();
        if (string.IsNullOrEmpty(value)) keys.Remove(account); else keys[account] = value;
        var plain = JsonSerializer.SerializeToUtf8Bytes(keys);
        AppPaths.WriteAtomic(FilePath, ProtectedData.Protect(plain, Entropy, DataProtectionScope.CurrentUser));
    }
}

public sealed class AppSettings : INotifyPropertyChanged
{
    public static AppSettings Shared { get; } = new();

    private sealed class Data
    {
        public string Theme { get; set; } = "system";
        public double FontSize { get; set; } = 14;
        public string WindowPosition { get; set; } = "mouse";
        public int? LastX { get; set; }
        public int? LastY { get; set; }
        public bool MergeLines { get; set; } = true;
        public bool ClipboardWatch { get; set; }
        public bool HotkeysDisabled { get; set; }
        public string SourceLang { get; set; } = Lang.AutoSource;
        public string TargetLang { get; set; } = Lang.AutoTarget;
        public string OcrLanguage { get; set; } = "auto";
        public Dictionary<HotAction, Shortcut>? Shortcuts { get; set; }
        public List<Provider>? Providers { get; set; }
    }

    private readonly Data _d;
    private static string FilePath => Path.Combine(AppPaths.Dir, "settings.json");

    private AppSettings()
    {
        Data? d = null;
        try
        {
            if (File.Exists(FilePath)) d = JsonSerializer.Deserialize<Data>(File.ReadAllBytes(FilePath), AppPaths.Json);
        }
        catch (Exception) { /* corrupt file: fall back to defaults */ }
        _d = d ?? new Data();
        _d.Shortcuts ??= HotActions.Defaults();
        if (_d.Providers == null || _d.Providers.Count == 0)
            _d.Providers = new List<Provider> { Provider.DeepSeek(), Provider.GoogleFree() };
        if (!Lang.All.Contains(_d.SourceLang) && _d.SourceLang != Lang.AutoSource) _d.SourceLang = Lang.AutoSource;
        if (!Lang.All.Contains(_d.TargetLang) && _d.TargetLang != Lang.AutoTarget) _d.TargetLang = Lang.AutoTarget;
        // Persist first-run defaults right away so provider ids (and the keys tied to them) stay stable.
        Save();
    }

    public void Save()
    {
        try { AppPaths.WriteAtomic(FilePath, JsonSerializer.SerializeToUtf8Bytes(_d, AppPaths.Json)); }
        catch (Exception) { /* disk full / locked: keep running with in-memory settings */ }
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void Set<T>(T value, Func<T> get, Action<T> set, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(get(), value)) return;
        set(value);
        Save();
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }

    public void Notify(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

    public string Theme { get => _d.Theme; set => Set(value, () => _d.Theme, v => _d.Theme = v); }
    public double FontSize { get => _d.FontSize; set => Set(Math.Clamp(value, 11, 24), () => _d.FontSize, v => _d.FontSize = v); }
    public string WindowPosition { get => _d.WindowPosition; set => Set(value, () => _d.WindowPosition, v => _d.WindowPosition = v); }
    public bool MergeLines { get => _d.MergeLines; set => Set(value, () => _d.MergeLines, v => _d.MergeLines = v); }
    public bool ClipboardWatch { get => _d.ClipboardWatch; set => Set(value, () => _d.ClipboardWatch, v => _d.ClipboardWatch = v); }
    public bool HotkeysDisabled { get => _d.HotkeysDisabled; set => Set(value, () => _d.HotkeysDisabled, v => _d.HotkeysDisabled = v); }
    public string SourceLang { get => _d.SourceLang; set => Set(value, () => _d.SourceLang, v => _d.SourceLang = v); }
    public string TargetLang { get => _d.TargetLang; set => Set(value, () => _d.TargetLang, v => _d.TargetLang = v); }
    public string OcrLanguage { get => _d.OcrLanguage; set => Set(value, () => _d.OcrLanguage, v => _d.OcrLanguage = v); }

    public (int X, int Y)? LastWindowPos
    {
        get => _d.LastX is int x && _d.LastY is int y ? (x, y) : null;
        set { _d.LastX = value?.X; _d.LastY = value?.Y; Save(); }
    }

    public IReadOnlyDictionary<HotAction, Shortcut> Shortcuts => _d.Shortcuts!;

    public void SetShortcut(HotAction a, Shortcut? s)
    {
        if (s == null) _d.Shortcuts!.Remove(a); else _d.Shortcuts![a] = s;
        Save();
        Notify(nameof(Shortcuts));
    }

    public void ResetShortcuts()
    {
        _d.Shortcuts = HotActions.Defaults();
        Save();
        Notify(nameof(Shortcuts));
    }

    /// <summary>The live list. After changing it or a provider in it, call <see cref="ProvidersChanged"/>.</summary>
    public List<Provider> Providers => _d.Providers!;

    public void ProvidersChanged()
    {
        Save();
        Notify(nameof(Providers));
    }
}

public sealed class History
{
    public static History Shared { get; } = new();
    public const int Limit = 100;
    public event Action? Changed;

    private readonly List<HistoryEntry> _entries = new();
    private static string FilePath => Path.Combine(AppPaths.Dir, "history.json");

    private History()
    {
        try
        {
            if (File.Exists(FilePath))
                _entries = JsonSerializer.Deserialize<List<HistoryEntry>>(File.ReadAllBytes(FilePath)) ?? new();
        }
        catch (Exception) { }
    }

    public IReadOnlyList<HistoryEntry> Entries => _entries;

    private void Persist()
    {
        try { AppPaths.WriteAtomic(FilePath, JsonSerializer.SerializeToUtf8Bytes(_entries)); } catch (Exception) { }
        Changed?.Invoke();
    }

    public void Add(HistoryEntry e)
    {
        _entries.Insert(0, e);
        if (_entries.Count > Limit) _entries.RemoveRange(Limit, _entries.Count - Limit);
        Persist();
    }

    public void Delete(string id)
    {
        _entries.RemoveAll(x => x.Id == id);
        Persist();
    }

    public void Clear()
    {
        _entries.Clear();
        Persist();
    }
}
