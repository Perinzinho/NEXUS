using System.Globalization;
using System.Text;

namespace Nexus.Domain;

/// <summary>Utilitários de texto em português brasileiro usados em deduplicação, estimativas e validações editoriais.</summary>
public static class TextAnalysis
{
    private static readonly HashSet<string> StopWords = new(StringComparer.Ordinal)
    {
        "a", "o", "as", "os", "um", "uma", "uns", "umas", "de", "do", "da", "dos", "das", "em", "no", "na", "nos", "nas",
        "por", "pelo", "pela", "pelos", "pelas", "para", "com", "sem", "e", "ou", "mas", "que", "se", "ao", "aos", "à",
        "às", "como", "mais", "menos", "muito", "muita", "foi", "são", "era", "ser", "ter", "tem", "há", "não", "sim",
        "isso", "isto", "esse", "essa", "este", "esta", "ele", "ela", "eles", "elas", "seu", "sua", "seus", "suas",
        "entre", "sobre", "após", "antes", "até", "quando", "onde", "porque", "então", "também", "já", "the", "of", "and"
    };

    /// <summary>Remove acentos, pontuação e converte para minúsculas.</summary>
    public static string Normalize(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return string.Empty;
        var decomposed = text.Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(decomposed.Length);
        foreach (var ch in decomposed)
        {
            var category = CharUnicodeInfo.GetUnicodeCategory(ch);
            if (category == UnicodeCategory.NonSpacingMark) continue;
            if (char.IsLetterOrDigit(ch)) sb.Append(char.ToLowerInvariant(ch));
            else sb.Append(' ');
        }
        return string.Join(' ', sb.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries));
    }

    public static HashSet<string> Tokenize(string? text)
    {
        var normalized = Normalize(text);
        var tokens = new HashSet<string>(StringComparer.Ordinal);
        foreach (var word in normalized.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            if (word.Length <= 2 || StopWords.Contains(word)) continue;
            tokens.Add(SimplifyPlural(word));
        }
        return tokens;
    }

    private static string SimplifyPlural(string word)
    {
        if (word.Length > 4 && word.EndsWith("s", StringComparison.Ordinal)) return word[..^1];
        return word;
    }

    /// <summary>Similaridade de Jaccard entre os conjuntos de palavras significativas (0 a 1).</summary>
    public static double Similarity(string? a, string? b)
    {
        var ta = Tokenize(a);
        var tb = Tokenize(b);
        if (ta.Count == 0 || tb.Count == 0) return 0;
        var intersection = ta.Count(tb.Contains);
        var union = ta.Count + tb.Count - intersection;
        return union == 0 ? 0 : (double)intersection / union;
    }

    public static string ComputeDedupeHash(string? title)
    {
        // Hash estável (FNV-1a 64) do título normalizado, sem depender de APIs específicas de runtime.
        var normalized = Normalize(title);
        ulong hash = 14695981039346656037UL;
        foreach (var ch in normalized)
        {
            hash ^= ch;
            hash *= 1099511628211UL;
        }
        return hash.ToString("x16", CultureInfo.InvariantCulture);
    }

    public static string Truncate(string? text, int maxLength)
    {
        if (string.IsNullOrEmpty(text)) return string.Empty;
        return text.Length <= maxLength ? text : text[..maxLength];
    }

    public static IReadOnlyList<string> ExtractSentences(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return [];
        var sentences = new List<string>();
        var current = new StringBuilder();
        foreach (var ch in text.Trim())
        {
            current.Append(ch);
            if (ch is '.' or '!' or '?' or '…')
            {
                var s = current.ToString().Trim();
                if (s.Length > 0) sentences.Add(s);
                current.Clear();
            }
        }
        var rest = current.ToString().Trim();
        if (rest.Length > 0) sentences.Add(rest);
        return sentences;
    }

    private static readonly string[] SensationalistTerms =
    [
        "você não vai acreditar", "voce nao vai acreditar", "chocante", "bombástico", "bombastico",
        "ninguém esperava", "ninguem esperava", "revelado finalmente", "verdade oculta que ninguém"
    ];

    public static IReadOnlyList<string> FindSensationalism(string? narration)
    {
        if (string.IsNullOrWhiteSpace(narration)) return [];
        var normalized = Normalize(narration);
        return SensationalistTerms.Select(Normalize).Where(t => t.Length > 0).Distinct(StringComparer.Ordinal)
            .Where(t => normalized.Contains(t, StringComparison.Ordinal)).ToList();
    }
}
