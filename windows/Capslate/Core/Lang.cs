using System.Collections.Generic;

namespace Capslate.Core;

/// <summary>Language names shown in the UI and their codes for each translation service.</summary>
public static class Lang
{
    public const string AutoSource = "自动识别";
    public const string AutoTarget = "自动（中↔英）";

    public static readonly string[] All =
        { "中文(简体)", "中文(繁体)", "英语", "日语", "韩语", "法语", "德语", "西班牙语", "俄语" };

    /// <summary>
    /// Rough script-based guess (the Mac version uses Apple's NaturalLanguage, which Windows lacks).
    /// Good enough for the two places it's used: auto target (Chinese ↔ English) and swapping languages.
    /// Latin-script text is reported as English.
    /// </summary>
    public static string? Detect(string text)
    {
        int han = 0, kana = 0, hangul = 0, cyrillic = 0, latin = 0;
        foreach (var c in text)
        {
            if (TextScript.IsHan(c)) han++;
            else if (TextScript.IsKana(c)) kana++;
            else if (TextScript.IsHangul(c)) hangul++;
            else if (c >= 'Ѐ' && c <= 'ӿ') cyrillic++;
            else if ((c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z') || (c >= 'À' && c <= 'ɏ')) latin++;
        }
        if (kana > 0 && kana * 5 >= han) return "日语";
        if (hangul > 0 && hangul >= han) return "韩语";
        if (han > 0 && han >= latin / 4) return TextScript.LooksTraditional(text) ? "中文(繁体)" : "中文(简体)";
        if (cyrillic > latin) return "俄语";
        if (latin > 0) return "英语";
        return null;
    }

    /// <summary>Chinese text → English, everything else → Simplified Chinese.</summary>
    public static string AutoTargetFor(string text)
    {
        var d = Detect(text);
        return d == "中文(简体)" || d == "中文(繁体)" ? "英语" : "中文(简体)";
    }

    private static readonly Dictionary<string, string> Google = new()
    {
        ["中文(简体)"] = "zh-CN", ["中文(繁体)"] = "zh-TW", ["英语"] = "en", ["日语"] = "ja", ["韩语"] = "ko",
        ["法语"] = "fr", ["德语"] = "de", ["西班牙语"] = "es", ["俄语"] = "ru",
    };

    private static readonly Dictionary<string, string> DeeplTarget = new()
    {
        ["中文(简体)"] = "ZH-HANS", ["中文(繁体)"] = "ZH-HANT", ["英语"] = "EN-US", ["日语"] = "JA", ["韩语"] = "KO",
        ["法语"] = "FR", ["德语"] = "DE", ["西班牙语"] = "ES", ["俄语"] = "RU",
    };

    private static readonly Dictionary<string, string> DeeplSource = new()
    {
        ["中文(简体)"] = "ZH", ["中文(繁体)"] = "ZH", ["英语"] = "EN", ["日语"] = "JA", ["韩语"] = "KO",
        ["法语"] = "FR", ["德语"] = "DE", ["西班牙语"] = "ES", ["俄语"] = "RU",
    };

    public static string GoogleCode(string name) => Google.TryGetValue(name, out var c) ? c : "auto";
    public static string DeeplTargetCode(string name) => DeeplTarget.TryGetValue(name, out var c) ? c : "ZH-HANS";
    public static string? DeeplSourceCode(string name) => DeeplSource.TryGetValue(name, out var c) ? c : null;
}

/// <summary>Character class helpers shared by language detection and OCR text joining.</summary>
public static class TextScript
{
    public static bool IsHan(char c) =>
        (c >= '一' && c <= '鿿') || (c >= '㐀' && c <= '䶿') || (c >= '豈' && c <= '﫿');

    public static bool IsKana(char c) => (c >= '぀' && c <= 'ヿ') || (c >= 'ㇰ' && c <= 'ㇿ');

    public static bool IsHangul(char c) =>
        (c >= '가' && c <= '힯') || (c >= 'ᄀ' && c <= 'ᇿ') || (c >= '㄰' && c <= '㆏');

    /// <summary>Scripts written without spaces between words (Chinese, Japanese) and full-width punctuation.</summary>
    public static bool IsUnspaced(char c) =>
        IsHan(c) || IsKana(c)
        || (c >= '　' && c <= '〿')   // CJK punctuation 。、「」
        || (c >= '＀' && c <= '￯');  // full-width forms ，！？（）

    // A few very common characters that only appear in Traditional Chinese.
    private const string TraditionalOnly = "這個們來時說對會國學過還後點麼開於當實現從與為產動種樣經給問題應體關機";
    private const string SimplifiedOnly = "这个们来时说对会国学过还后点么开于当实现从与为产动种样经给问题应体关机";

    public static bool LooksTraditional(string text)
    {
        int t = 0, s = 0;
        foreach (var c in text)
        {
            if (TraditionalOnly.IndexOf(c) >= 0) t++;
            else if (SimplifiedOnly.IndexOf(c) >= 0) s++;
        }
        return t > s;
    }
}
