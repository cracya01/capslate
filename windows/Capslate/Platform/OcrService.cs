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
/// Text recognition. By default PaddleOCR (bundled, offline; see <see cref="PaddleOcr"/>) reads English,
/// Japanese, Spanish, Portuguese, Chinese and other languages with one model, without choosing a language. The OCR engine built into
/// Windows is the fallback when PaddleOCR can't load, and can be picked by hand in settings
/// (setting values "win:&lt;language tag&gt;"; each Windows engine reads one installed language).
/// </summary>
public static class OcrService
{
    public const string Auto = "auto", WinPrefix = "win:";

    public static bool IsWindowsChoice(string language) =>
        language != Auto && !language.StartsWith("paddle", StringComparison.Ordinal);

    /// <summary>The Windows language tag of a "win:" choice (older settings stored the bare tag).</summary>
    public static string WindowsTag(string language) =>
        language.StartsWith(WinPrefix, StringComparison.Ordinal) ? language[WinPrefix.Length..] : language;

    /// <summary>Recognize the text in a picture (a screen capture or a pasted image).</summary>
    public static async Task<OcrOutcome> RecognizeAsync(Bitmap image, bool merge, string language)
    {
        if (IsWindowsChoice(language)) return await WindowsRecognizeAsync(image, merge, WindowsTag(language));

        List<PaddleOcr.Line> lines;
        try
        {
            using var sk = ToSkia(image);
            lines = await Task.Run(() => PaddleOcr.Recognize(sk));
        }
        catch (Exception e)
        {
            // PaddleOCR couldn't run on this PC: fall back to the OCR built into Windows.
            var r = await WindowsRecognizeAsync(image, merge, Auto);
            return r with { Note = $"PaddleOCR 没能运行（{e.Message}），这次用的是 Windows 自带识字" };
        }
        var mergeLines = lines.Select(l => new LineMerger.Line(l.Text, l.Left, l.Top, l.Right, l.Bottom)).ToList();
        return new OcrOutcome(merge ? LineMerger.Merge(mergeLines) : LineMerger.Plain(mergeLines), null);
    }

    /// <summary>Small captures are enlarged so short UI labels still give the detector enough pixels.</summary>
    private static SkiaSharp.SKBitmap ToSkia(Bitmap src)
    {
        double scale = Math.Min(src.Width, src.Height) < 48 ? 2 : 1;
        int w = Math.Max(1, (int)(src.Width * scale)), h = Math.Max(1, (int)(src.Height * scale));
        using var flat = new Bitmap(w, h, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(flat))
        {
            g.Clear(Color.White); // transparent pixels from pasted images would otherwise read as black
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.DrawImage(src, new Rectangle(0, 0, w, h));
        }
        using var ms = new MemoryStream();
        flat.Save(ms, ImageFormat.Png);
        ms.Position = 0;
        return SkiaSharp.SKBitmap.Decode(ms) ?? throw new AppError("图片无法解码");
    }

    // MARK: Windows built-in OCR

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

    /// <summary>Windows OCR with one installed language, or (auto) the user's own languages.</summary>
    private static async Task<OcrOutcome> WindowsRecognizeAsync(Bitmap image, bool merge, string language)
    {
        var bmp = await ToSoftwareBitmapAsync(image);
        OcrEngine? engine = language == Auto
            ? OcrEngine.TryCreateFromUserProfileLanguages() ?? Engine("en-US", "en")
            : Engine(language) ?? throw new AppError($"Windows 识字语言「{language}」的组件没装，请在设置里换一个识字方式");
        if (engine == null) throw new AppError("这台电脑没装任何 Windows 识字组件");
        return new OcrOutcome(await RunAsync(engine, bmp, merge), null);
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

    /// <summary>Load the PaddleOCR models in the background so the first real capture is quick.</summary>
    public static void WarmUp()
    {
        Task.Run(() =>
        {
            try { PaddleOcr.WarmUp(); } catch (Exception) { /* reported when a capture actually needs it */ }
        });
    }
}
