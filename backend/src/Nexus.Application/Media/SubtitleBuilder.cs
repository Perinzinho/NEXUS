using System.Globalization;
using System.Text;
using Nexus.Domain;
using Nexus.Domain.Entities;

namespace Nexus.Application.Media;

public sealed record SubtitleCue(int Number, double StartSeconds, double EndSeconds, string Text);

/// <summary>Gera legendas (SRT e ASS) a partir das cenas, com divisão em blocos legíveis e tempos proporcionais ao texto.</summary>
public static class SubtitleBuilder
{
    public const int DefaultMaxCharsPerCue = 30;
    public const int DefaultMaxCharsPerLine = 22;

    public static List<SubtitleCue> BuildCues(IEnumerable<Scene> scenes, int maxCharsPerCue = DefaultMaxCharsPerCue)
    {
        var cues = new List<SubtitleCue>();
        var number = 1;
        foreach (var scene in scenes.OrderBy(s => s.Number))
        {
            if (string.IsNullOrWhiteSpace(scene.NarrationExcerpt)) continue;
            var start = scene.StartSeconds;
            var end = scene.EndSeconds > start ? scene.EndSeconds : start + Math.Max(scene.DurationSeconds, 1.0);
            var chunks = ChunkText(scene.NarrationExcerpt, maxCharsPerCue);
            if (chunks.Count == 0) continue;
            var totalChars = chunks.Sum(c => Math.Max(1, c.Length));
            var cursor = start;
            for (var i = 0; i < chunks.Count; i++)
            {
                var share = Math.Max(1, chunks[i].Length) / (double)totalChars;
                var chunkDuration = Math.Max(0.35, (end - start) * share);
                var cueEnd = i == chunks.Count - 1 ? end : Math.Min(end, cursor + chunkDuration);
                if (cueEnd <= cursor) cueEnd = Math.Min(end, cursor + 0.35);
                cues.Add(new SubtitleCue(number++, Math.Round(cursor, 3), Math.Round(cueEnd, 3), chunks[i]));
                cursor = cueEnd;
            }
        }
        return cues;
    }

    public static List<string> ChunkText(string text, int maxCharsPerCue = DefaultMaxCharsPerCue)
    {
        var words = text.Replace("\r", " ").Replace("\n", " ").Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var chunks = new List<string>();
        var current = new StringBuilder();
        foreach (var raw in words)
        {
            var word = CleanWord(raw);
            if (word.Length == 0) continue;
            if (current.Length > 0 && current.Length + 1 + word.Length > maxCharsPerCue)
            {
                chunks.Add(current.ToString());
                current.Clear();
            }
            if (current.Length > 0) current.Append(' ');
            current.Append(word);
        }
        if (current.Length > 0) chunks.Add(current.ToString());
        return chunks;
    }

    private static string CleanWord(string word)
    {
        var sb = new StringBuilder(word.Length);
        foreach (var ch in word)
        {
            if (ch is '{' or '}' or '\\') continue;
            sb.Append(ch);
        }
        return sb.ToString().Trim();
    }

    private static string WrapLines(string text, int maxCharsPerLine)
    {
        if (text.Length <= maxCharsPerLine) return text;
        var words = text.Split(' ');
        var bestSplit = -1;
        var bestDiff = int.MaxValue;
        for (var i = 1; i < words.Length; i++)
        {
            var left = string.Join(' ', words[..i]).Length;
            var right = string.Join(' ', words[i..]).Length;
            var diff = Math.Abs(left - right);
            if (Math.Max(left, right) <= maxCharsPerLine + 6 && diff < bestDiff)
            {
                bestDiff = diff;
                bestSplit = i;
            }
        }
        if (bestSplit < 0) bestSplit = words.Length / 2;
        return string.Join(' ', words[..bestSplit]) + "\n" + string.Join(' ', words[bestSplit..]);
    }

    public static string BuildSrt(IReadOnlyList<SubtitleCue> cues, int maxCharsPerLine = DefaultMaxCharsPerLine)
    {
        var sb = new StringBuilder();
        foreach (var cue in cues)
        {
            sb.Append(cue.Number).Append('\n');
            sb.Append(FormatSrt(cue.StartSeconds)).Append(" --> ").Append(FormatSrt(cue.EndSeconds)).Append('\n');
            sb.Append(WrapLines(cue.Text, maxCharsPerLine)).Append('\n').Append('\n');
        }
        return sb.ToString();
    }

    public static string BuildAss(IReadOnlyList<SubtitleCue> cues, int maxCharsPerLine = DefaultMaxCharsPerLine, string fontName = "DejaVu Sans", int width = 1080, int height = 1920)
    {
        var fontSize = (int)Math.Round(width * 0.055); // ~59px em 1080
        var outline = Math.Max(3, (int)Math.Round(width * 0.0045));
        var marginV = (int)Math.Round(height * 0.17);
        var marginH = (int)Math.Round(width * 0.07);

        var sb = new StringBuilder();
        sb.AppendLine("[Script Info]");
        sb.AppendLine("ScriptType: v4.00+");
        sb.AppendLine($"PlayResX: {width}");
        sb.AppendLine($"PlayResY: {height}");
        sb.AppendLine("WrapStyle: 2");
        sb.AppendLine("ScaledBorderAndShadow: yes");
        sb.AppendLine("YCbCr Matrix: TV.709");
        sb.AppendLine();
        sb.AppendLine("[V4+ Styles]");
        sb.AppendLine("Format: Name, Fontname, Fontsize, PrimaryColour, SecondaryColour, OutlineColour, BackColour, Bold, Italic, Underline, StrikeOut, ScaleX, ScaleY, Spacing, Angle, BorderStyle, Outline, Shadow, Alignment, MarginL, MarginR, MarginV, Encoding");
        sb.AppendLine($"Style: Caption,{fontName},{fontSize},&H00FFFFFF,&H00FFFFFF,&H00000000,&H80000000,-1,0,0,0,100,100,0,0,1,{outline},2,2,{marginH},{marginH},{marginV},1");
        sb.AppendLine();
        sb.AppendLine("[Events]");
        sb.AppendLine("Format: Layer, Start, End, Style, Name, MarginL, MarginR, MarginV, Effect, Text");
        foreach (var cue in cues)
        {
            var text = WrapLines(cue.Text, maxCharsPerLine).Replace("\n", "\\N");
            sb.AppendLine($"Dialogue: 0,{FormatAss(cue.StartSeconds)},{FormatAss(cue.EndSeconds)},Caption,,0,0,0,,{text}");
        }
        return sb.ToString();
    }

    public static string FormatSrt(double seconds)
    {
        var ts = TimeSpan.FromSeconds(Math.Max(0, seconds));
        return $"{(int)ts.TotalHours:00}:{ts.Minutes:00}:{ts.Seconds:00},{ts.Milliseconds:000}";
    }

    public static string FormatAss(double seconds)
    {
        var ts = TimeSpan.FromSeconds(Math.Max(0, seconds));
        return $"{(int)ts.TotalHours}:{ts.Minutes:00}:{ts.Seconds:00}.{ts.Milliseconds / 10:00}";
    }
}
