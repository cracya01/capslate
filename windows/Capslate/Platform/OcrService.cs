using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Capslate.Core;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;

namespace Capslate.Platform;

public sealed record OcrOutcome(string Text, string? Note);

/// <summary>
/// Text recognition with the OCR engine built into Windows 10/11 (offline, free).
/// Each Windows OCR engine reads one language, and only languages whose OCR component is installed
/// are available — Chinese needs the Chinese language pack (or just its OCR feature).
/// </summary>
public static class OcrService
{
    public const string ChineseMissingHint =
        "没找到中文识字组件，只能按英文识别。安装方法：设置 → 时间和语言 → 语言和区域 → 添加语言 → 中文(简体，中国)，" +
        "装好后重启 Capslate。也可以用管理员 PowerShell 运行：Add-WindowsCapability -Online -Name \"Language.OCR~~~zh-CN~0.0.1.0\"";

    public const string InstallCommand = "Add-WindowsCapability -Online -Name \"Language.OCR~~~zh-CN~0.0.1.0\"";

    public static IReadOnlyList<(string Tag, string Name)> Available() =>
        OcrEngine.AvailableRecognizerLanguages.Select(l => (l.LanguageTag, l.DisplayName)).ToList();

    private static OcrEngine? Engine(params string[] prefixes)
    {
        foreach (var p in prefixes)
        {
            var lang = OcrEngine.AvailableRecognizerLanguages
                .FirstOrDefault(l => l.LanguageTag.Equals(p, StringComparison.OrdinalIgnoreCase)
                                     || l.LanguageTag.StartsWith(p + "-", StringComparison.OrdinalIgnoreCase));
            if (lang != null && OcrEngine.TryCreateFromLanguage(lang) is { } e) return e;
        }
        return null;
    }

    public static bool HasChinese => Engine("zh-Hans", "zh-CN", "zh-Hant", "zh-TW", "zh") != null;

    /// <summary>Recognize the text in a picture (a screen capture or a pasted image).</summary>
    public static async Task<OcrOutcome> RecognizeAsync(Bitmap image, bool merge, string language)
    {
        var bmp = await ToSoftwareBitmapAsync(image);

        if (language != "auto")
        {
            var e = Engine(language) ?? throw new AppError($"识字语言「{language}」的组件没装，换一个识字语言或在设置里改回「自动」");
            return new OcrOutcome(await RunAsync(e, bmp, merge), null);
        }

        // Auto: the Chinese engine also reads English, but the English engine spaces Latin text better.
        // Read with Chinese first and switch to English when no Chinese characters came out.
        var zh = Engine("zh-Hans", "zh-CN", "zh-Hant", "zh-TW", "zh");
        var en = Engine("en-US", "en");
        string? note = zh == null ? ChineseMissingHint : null;
        if (zh != null)
        {
            var text = await RunAsync(zh, bmp, merge);
            if (en == null || text.Any(TextScript.IsHan) || text.Any(TextScript.IsKana)) return new OcrOutcome(text, null);
            var enText = await RunAsync(en, bmp, merge);
            return new OcrOutcome(enText.Trim().Length > 0 ? enText : text, null);
        }
        var fallback = en ?? OcrEngine.TryCreateFromUserProfileLanguages()
                       ?? throw new AppError("这台电脑没装任何识字（OCR）组件。" + ChineseMissingHint);
        return new OcrOutcome(await RunAsync(fallback, bmp, merge), note);
    }

    private static async Task<string> RunAsync(OcrEngine engine, SoftwareBitmap bmp, bool merge)
    {
        var result = await engine.RecognizeAsync(bmp);
        var lines = new List<LineMerger.Line>();
        foreach (var line in result.Lines)
        {
            var words = line.Words.Select(w => new LineMerger.Word(
                w.Text, w.BoundingRect.X, w.BoundingRect.Y,
                w.BoundingRect.X + w.BoundingRect.Width, w.BoundingRect.Y + w.BoundingRect.Height)).ToList();
            var l = LineMerger.JoinWords(words);
            if (l.Text.Length > 0) lines.Add(l);
        }
        return merge ? LineMerger.Merge(lines) : LineMerger.Plain(lines);
    }

    /// <summary>
    /// Scale for the OCR engine: small text is enlarged (Windows OCR misses text under ~10 px tall),
    /// and anything over the engine's size limit is shrunk to fit.
    /// </summary>
    private static async Task<SoftwareBitmap> ToSoftwareBitmapAsync(Bitmap src)
    {
        int max = (int)OcrEngine.MaxImageDimension;
        double scale = 1;
        int longest = Math.Max(src.Width, src.Height);
        if (longest > max) scale = (double)max / longest;
        else if (Math.Min(src.Width, src.Height) < 300 && longest * 2 <= max) scale = 2;
        else if (longest * 1.5 <= max && Math.Min(src.Width, src.Height) < 800) scale = 1.5;

        int w = Math.Max(1, (int)(src.Width * scale)), h = Math.Max(1, (int)(src.Height * scale));
        using var resized = new Bitmap(w, h, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(resized))
        {
            g.Clear(Color.White); // transparent pixels from pasted images would otherwise read as black
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.DrawImage(src, new Rectangle(0, 0, w, h));
        }

        using var ms = new MemoryStream();
        resized.Save(ms, ImageFormat.Png);
        ms.Position = 0;
        using var ras = ms.AsRandomAccessStream();
        var decoder = await BitmapDecoder.CreateAsync(ras);
        return await decoder.GetSoftwareBitmapAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied);
    }

    /// <summary>Warm the OCR engine up in the background so the first real capture is quick.</summary>
    public static void WarmUp()
    {
        Task.Run(async () =>
        {
            try
            {
                using var b = new Bitmap(200, 60);
                using (var g = Graphics.FromImage(b))
                {
                    g.Clear(Color.White);
                    using var f = new Font("Microsoft YaHei UI", 20);
                    g.DrawString("预热 Warm up", f, Brushes.Black, 4, 10);
                }
                await RecognizeAsync(b, false, "auto");
            }
            catch (Exception) { }
        });
    }
}
