using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace Capslate.Core;

/// <summary>Copy English translations as identifiers: helloWorld / hello_world.</summary>
public static class TextCase
{
    public static bool IsEnglish(string s)
    {
        bool hasLatin = false;
        foreach (var c in s)
        {
            if (TextScript.IsHan(c)) return false;
            if ((c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z')) hasLatin = true;
        }
        return hasLatin;
    }

    private static List<string> Words(string s)
    {
        var words = new List<string>();
        var cur = new StringBuilder();
        foreach (var c in s)
        {
            if (char.IsLetterOrDigit(c)) cur.Append(c);
            else if (cur.Length > 0) { words.Add(cur.ToString()); cur.Clear(); }
        }
        if (cur.Length > 0) words.Add(cur.ToString());
        return words;
    }

    public static string Camel(string s)
    {
        var w = Words(s);
        if (w.Count == 0) return "";
        return w[0].ToLowerInvariant() + string.Concat(w.Skip(1).Select(x =>
            char.ToUpperInvariant(x[0]) + x.Substring(1).ToLowerInvariant()));
    }

    public static string Snake(string s) => string.Join("_", Words(s).Select(x => x.ToLowerInvariant()));
}

/// <summary>
/// Turns OCR output (lines with pixel boxes, y grows downwards) into text.
/// Port of the Mac version's paragraph merge, adapted to Windows OCR, which returns words rather than
/// whole lines and separates every Chinese character with a space.
/// </summary>
public static class LineMerger
{
    public readonly record struct Word(string Text, double Left, double Top, double Right, double Bottom);
    public readonly record struct Line(string Text, double Left, double Top, double Right, double Bottom)
    {
        public double Height => Bottom - Top;
    }

    /// <summary>Join OCR words into a line: spaces between Latin words, none inside Chinese/Japanese text.</summary>
    public static Line JoinWords(IReadOnlyList<Word> words)
    {
        var sb = new StringBuilder();
        double l = double.MaxValue, t = double.MaxValue, r = double.MinValue, b = double.MinValue;
        foreach (var w in words)
        {
            if (w.Text.Length == 0) continue;
            if (sb.Length > 0 && NeedsSpace(sb[sb.Length - 1], w.Text[0])) sb.Append(' ');
            sb.Append(w.Text);
            l = System.Math.Min(l, w.Left); t = System.Math.Min(t, w.Top);
            r = System.Math.Max(r, w.Right); b = System.Math.Max(b, w.Bottom);
        }
        if (sb.Length == 0) return new Line("", 0, 0, 0, 0);
        return new Line(sb.ToString(), l, t, r, b);
    }

    private const string NoSpaceBefore = ",.;:!?)]}%'’”";
    private const string NoSpaceAfter = "([{'‘“$";

    private static bool NeedsSpace(char prev, char next)
    {
        if (TextScript.IsUnspaced(prev) || TextScript.IsUnspaced(next)) return false;
        if (NoSpaceBefore.IndexOf(next) >= 0 || NoSpaceAfter.IndexOf(prev) >= 0) return false;
        return true;
    }

    public static string Plain(IReadOnlyList<Line> lines) =>
        string.Join("\n", lines.Where(x => x.Text.Length > 0).Select(x => x.Text));

    /// <summary>
    /// Join lines that belong to the same paragraph: a line continues the previous one unless the
    /// previous line ends a sentence, is noticeably shorter than the text block, or there is a big gap.
    /// </summary>
    public static string Merge(IReadOnlyList<Line> input)
    {
        var lines = input.Where(x => x.Text.Length > 0).ToList();
        if (lines.Count == 0) return "";
        double right = lines.Max(x => x.Right);
        double left = lines.Min(x => x.Left);
        double width = System.Math.Max(right - left, 0.0001);
        const string enders = "。！？.!?:：;；";

        var sb = new StringBuilder(lines[0].Text);
        for (int i = 1; i < lines.Count; i++)
        {
            var prev = lines[i - 1];
            var cur = lines[i];
            double gap = cur.Top - prev.Bottom;
            bool endsSentence = enders.IndexOf(prev.Text[^1]) >= 0;
            bool shortLine = prev.Right < right - width * 0.15;
            bool bigGap = gap > prev.Height * 0.9 || gap < -prev.Height; // new column / out of order
            if (endsSentence || shortLine || bigGap)
            {
                sb.Append('\n').Append(cur.Text);
                continue;
            }
            char a = prev.Text[^1], b = cur.Text[0];
            if (a == '-' && char.IsLower(b))
            {
                sb.Length -= 1;                 // re-join a hyphenated word
                sb.Append(cur.Text);
            }
            else
            {
                if (IsLatin(a) && IsLatin(b)) sb.Append(' ');
                sb.Append(cur.Text);
            }
        }
        return sb.ToString();
    }

    /// <summary>Letters of scripts that put spaces between words (Latin, Cyrillic, Korean…), digits and commas.</summary>
    private static bool IsLatin(char c) => (char.IsLetterOrDigit(c) && !TextScript.IsUnspaced(c)) || c == ',';
}
