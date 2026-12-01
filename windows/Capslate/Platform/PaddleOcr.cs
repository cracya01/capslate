using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using Microsoft.ML.OnnxRuntime;
using RapidOcrNet;
using SkiaSharp;

namespace Capslate.Platform;

/// <summary>
/// Offline text recognition with PaddleOCR models, run on the CPU through ONNX Runtime (RapidOcrNet).
/// Models (embedded in the exe, unpacked to %LOCALAPPDATA%\Capslate\ocr on first use):
///  • detector:   ch_PP-OCRv5_mobile_det (finds the text lines; fast)
///  • recognizer: PP-OCRv6_rec_small, one multilingual model for English, Japanese, Chinese, Spanish,
///                Portuguese, French, German, Italian and other Latin-script languages (accents included),
///                so there is no language to choose and mixed screenshots work.
/// When the multilingual recognizer isn't bundled (a local build), the PP-OCRv5 latin recognizer is used.
/// </summary>
public static class PaddleOcr
{
    public sealed record Line(string Text, float Score, double Left, double Top, double Right, double Bottom);

    private const string ModelSet = "ppocr-v5det-v6rec-1"; // bump when the embedded models change
    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static RapidOcr? _ocr;
    private static string? _loadError;

    /// <summary>Folder the models are unpacked to; tests can point it elsewhere.</summary>
    public static string ModelDir { get; set; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Capslate", "ocr", ModelSet);

    /// <summary>Where model files come from: embedded resources by default, a folder in tests.</summary>
    public static Func<string, Stream?> OpenModel { get; set; } =
        name => typeof(PaddleOcr).Assembly.GetManifestResourceStream("ocr/" + name);

    public static string? LoadError => _loadError;

    /// <summary>"PP-OCRv6 多语" or "PP-OCRv5 latin" once loaded.</summary>
    public static string? RecognizerName { get; private set; }

    private static string Unpack(string name)
    {
        Directory.CreateDirectory(ModelDir);
        var path = Path.Combine(ModelDir, name);
        using var src = OpenModel(name) ?? throw new FileNotFoundException("model not bundled: " + name);
        if (File.Exists(path) && new FileInfo(path).Length == src.Length) return path;
        var tmp = path + ".tmp";
        using (var dst = File.Create(tmp)) src.CopyTo(dst);
        File.Move(tmp, path, true);
        return path;
    }

    /// <summary>The PaddleOCR ONNX recognizers carry their character list in the model metadata.</summary>
    private static string DictFromMetadata(string modelPath)
    {
        var dictPath = Path.ChangeExtension(modelPath, ".dict.txt");
        if (File.Exists(dictPath) && File.GetLastWriteTimeUtc(dictPath) >= File.GetLastWriteTimeUtc(modelPath)) return dictPath;
        using var s = new InferenceSession(modelPath);
        if (!s.ModelMetadata.CustomMetadataMap.TryGetValue("character", out var chars) || chars.Length == 0)
            throw new InvalidDataException("recognition model has no character list");
        File.WriteAllText(dictPath, chars);
        return dictPath;
    }

    private static bool HasModel(string name)
    {
        using var s = OpenModel(name);
        return s != null;
    }

    private static void EnsureLoaded()
    {
        if (_ocr != null) return;
        try
        {
            string rec, dict;
            if (HasModel("rec_multi.onnx"))
            {
                rec = Unpack("rec_multi.onnx");
                dict = DictFromMetadata(rec);
                RecognizerName = "PP-OCRv6 多语";
            }
            else
            {
                rec = Unpack("rec_latin.onnx");
                dict = Unpack("dict_latin.txt");
                RecognizerName = "PP-OCRv5 latin";
            }
            var ocr = new RapidOcr();
            ocr.InitModels(Unpack("det.onnx"), Unpack("cls.onnx"), rec, dict, 0);
            _ocr = ocr;
            _loadError = null;
        }
        catch (Exception e)
        {
            _loadError = e.Message;
            throw;
        }
    }

    /// <summary>Load the models ahead of time (in the background) so the first capture is quick.</summary>
    public static void WarmUp()
    {
        Gate.Wait();
        try
        {
            EnsureLoaded();
            using var tiny = new SKBitmap(64, 32);
            tiny.Erase(SKColors.White);
            _ocr!.Detect(tiny, RapidOcrOptions.Default);
        }
        finally { Gate.Release(); }
    }

    /// <summary>Read the text lines in a picture, in reading order.</summary>
    public static List<Line> Recognize(SKBitmap image)
    {
        Gate.Wait();
        try
        {
            EnsureLoaded();
            int longest = Math.Max(image.Width, image.Height);
            var options = RapidOcrOptions.Default with
            {
                // Keep full resolution for screenshots (the default 1024 px cap blurs small UI text).
                ImgResize = Math.Clamp(longest + 100, 1024, 3200),
                DoAngle = false, // screen text is upright
            };
            var result = _ocr!.Detect(image, options);
            var lines = new List<Line>();
            foreach (var b in result.TextBlocks)
            {
                if (b.BoxPoints is not { Length: > 0 } pts) continue;
                var text = (b.Text ?? "").Trim();
                float score = b.CharScores is { Length: > 0 } cs ? cs.Average() : 0;
                if (text.Length == 0) continue;
                lines.Add(new Line(text, score, pts.Min(p => p.X), pts.Min(p => p.Y), pts.Max(p => p.X), pts.Max(p => p.Y)));
            }
            return Order(lines);
        }
        finally { Gate.Release(); }
    }

    /// <summary>Reading order: rows top to bottom, and left to right inside a row.</summary>
    private static List<Line> Order(List<Line> lines)
    {
        var rows = new List<List<Line>>();
        foreach (var line in lines.OrderBy(x => x.Top))
        {
            var row = rows.LastOrDefault();
            if (row != null)
            {
                var first = row[0];
                double overlap = Math.Min(first.Bottom, line.Bottom) - Math.Max(first.Top, line.Top);
                if (overlap > 0.5 * Math.Min(first.Bottom - first.Top, line.Bottom - line.Top)) { row.Add(line); continue; }
            }
            rows.Add(new List<Line> { line });
        }
        return rows.SelectMany(r => r.OrderBy(x => x.Left)).ToList();
    }
}
