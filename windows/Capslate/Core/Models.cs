using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace Capslate.Core;

public sealed class AppError : Exception
{
    public AppError(string message) : base(message) { }
}

// MARK: - Translation providers

[JsonConverter(typeof(JsonStringEnumConverter<ProviderKind>))]
public enum ProviderKind { OpenAI, Google, DeepL }

public static class ProviderKindExt
{
    public static string Label(this ProviderKind k) => k switch
    {
        ProviderKind.OpenAI => "OpenAI 兼容接口",
        ProviderKind.Google => "谷歌翻译（免费）",
        _ => "DeepL",
    };
}

public sealed class Provider
{
    public const string DefaultPrompt = "你是一名专业翻译。把用户发来的文本翻译成{target_lang}。\n只输出译文，不要解释，保留原文的换行和格式。";

    public string Id { get; set; } = Guid.NewGuid().ToString();
    public ProviderKind Kind { get; set; }
    public string Name { get; set; } = "";
    public bool Enabled { get; set; } = true;
    public string BaseUrl { get; set; } = "";
    public string Model { get; set; } = "";
    public string Prompt { get; set; } = "";

    [JsonIgnore] public string KeyAccount => "provider-" + Id;
    [JsonIgnore] public bool NeedsKey => Kind != ProviderKind.Google;
    [JsonIgnore] public string KindLabel => Kind.Label();

    public Provider Clone() => (Provider)MemberwiseClone();

    public static Provider DeepSeek() => new()
    {
        Kind = ProviderKind.OpenAI, Name = "DeepSeek", BaseUrl = "https://api.deepseek.com",
        Model = "deepseek-chat", Prompt = DefaultPrompt,
    };

    public static Provider OpenAICompatible() => new()
    {
        Kind = ProviderKind.OpenAI, Name = "OpenAI 兼容", BaseUrl = "https://api.openai.com/v1",
        Model = "", Prompt = DefaultPrompt,
    };

    public static Provider GoogleFree() => new()
    {
        Kind = ProviderKind.Google, Name = "谷歌翻译", BaseUrl = "https://translate.googleapis.com",
    };

    public static Provider DeepLApi() => new() { Kind = ProviderKind.DeepL, Name = "DeepL" };
}

// MARK: - Shortcuts

/// <summary>A global hotkey: Win32 MOD_* flags plus a virtual-key code.</summary>
public sealed record Shortcut(int Modifiers, int Key)
{
    public const int Alt = 0x1, Ctrl = 0x2, Shift = 0x4, Win = 0x8;

    public string Display
    {
        get
        {
            var parts = new List<string>();
            if ((Modifiers & Ctrl) != 0) parts.Add("Ctrl");
            if ((Modifiers & Alt) != 0) parts.Add("Alt");
            if ((Modifiers & Shift) != 0) parts.Add("Shift");
            if ((Modifiers & Win) != 0) parts.Add("Win");
            parts.Add(KeyName(Key));
            return string.Join("+", parts);
        }
    }

    public static string KeyName(int vk)
    {
        if (vk >= 0x41 && vk <= 0x5A) return ((char)vk).ToString();          // A–Z
        if (vk >= 0x30 && vk <= 0x39) return ((char)vk).ToString();          // 0–9
        if (vk >= 0x70 && vk <= 0x87) return "F" + (vk - 0x6F);              // F1–F24
        if (vk >= 0x60 && vk <= 0x69) return "Num" + (vk - 0x60);            // numpad 0–9
        return vk switch
        {
            0x20 => "Space", 0x0D => "Enter", 0x09 => "Tab", 0x08 => "Backspace", 0x2E => "Delete",
            0x2D => "Insert", 0x24 => "Home", 0x23 => "End", 0x21 => "PageUp", 0x22 => "PageDown",
            0x25 => "←", 0x26 => "↑", 0x27 => "→", 0x28 => "↓", 0x2C => "PrintScreen", 0x13 => "Pause",
            0xBA => ";", 0xBB => "=", 0xBC => ",", 0xBD => "-", 0xBE => ".", 0xBF => "/", 0xC0 => "`",
            0xDB => "[", 0xDC => "\\", 0xDD => "]", 0xDE => "'",
            0x6A => "Num*", 0x6B => "Num+", 0x6D => "Num-", 0x6E => "Num.", 0x6F => "Num/",
            _ => "键" + vk,
        };
    }
}

[JsonConverter(typeof(JsonStringEnumConverter<HotAction>))]
public enum HotAction { Input, Screenshot, Selection, Ocr, SilentOcr, PasteImage }

public static class HotActions
{
    public static readonly HotAction[] All =
        { HotAction.Input, HotAction.Screenshot, HotAction.Selection, HotAction.Ocr, HotAction.SilentOcr, HotAction.PasteImage };

    public static string Title(this HotAction a) => a switch
    {
        HotAction.Input => "输入翻译",
        HotAction.Screenshot => "截图翻译",
        HotAction.Selection => "划词翻译",
        HotAction.Ocr => "截图识字（弹窗）",
        HotAction.SilentOcr => "静默截图识字（只写剪贴板）",
        _ => "粘贴图片识别翻译",
    };

    /// <summary>
    /// Windows defaults mirror the Mac letters but use Alt instead of ⌘:
    /// Ctrl+W / Ctrl+E would steal "close tab" and similar everywhere.
    /// </summary>
    public static Shortcut? DefaultShortcut(this HotAction a) => a switch
    {
        HotAction.Input => new Shortcut(Shortcut.Alt, 'A'),
        HotAction.Screenshot => new Shortcut(Shortcut.Alt, 'W'),
        HotAction.Selection => new Shortcut(Shortcut.Alt, 'E'),
        HotAction.SilentOcr => new Shortcut(Shortcut.Alt | Shortcut.Shift, 'W'),
        _ => null,
    };

    public static Dictionary<HotAction, Shortcut> Defaults()
    {
        var d = new Dictionary<HotAction, Shortcut>();
        foreach (var a in All) if (a.DefaultShortcut() is { } s) d[a] = s;
        return d;
    }
}

// MARK: - History

public sealed class HistoryResult
{
    public string Name { get; set; } = "";
    public string Text { get; set; } = "";
}

public sealed class HistoryEntry
{
    public string Id { get; set; } = Guid.NewGuid().ToString();
    public DateTime Date { get; set; }
    public string Source { get; set; } = "";
    public string Target { get; set; } = "";
    public List<HistoryResult> Results { get; set; } = new();

    [JsonIgnore] public string Subtitle => $"{Date:MM-dd HH:mm} → {Target}";
    [JsonIgnore] public string FirstLine => Source.Replace("\r", " ").Replace("\n", " ");
}
