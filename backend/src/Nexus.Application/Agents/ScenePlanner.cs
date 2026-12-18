using Nexus.Domain;

namespace Nexus.Application.Agents;

/// <summary>Agrupa as frases da narração em cenas, preservando integralmente o texto do roteiro.</summary>
public static class ScenePlanner
{
    public sealed record PlannedScene(int Number, string Excerpt, double EstimatedSeconds);

    public const double WordsPerSecond = 2.3;

    public static int EstimateWords(string text) => text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length;

    public static double EstimateSeconds(string text, double padding = 0.35) => EstimateWords(text) / WordsPerSecond + padding;

    public static List<PlannedScene> Plan(string narration, double targetSceneSeconds = 6.0, int maxScenes = 14, double maxWordsPerScene = 32)
    {
        var sentences = TextAnalysis.ExtractSentences(narration);
        if (sentences.Count == 0) return [];

        var target = Math.Max(2.0, targetSceneSeconds);
        List<List<string>> groups = [];
        for (var attempt = 0; attempt < 8; attempt++)
        {
            groups = GroupSentences(sentences, target, maxWordsPerScene);
            if (groups.Count <= maxScenes) break;
            target *= 1.3;
            maxWordsPerScene *= 1.25;
        }

        var result = new List<PlannedScene>();
        for (var i = 0; i < groups.Count; i++)
        {
            var excerpt = string.Join(" ", groups[i]);
            result.Add(new PlannedScene(i + 1, excerpt, Math.Round(EstimateSeconds(excerpt), 2)));
        }
        return result;
    }

    private static List<List<string>> GroupSentences(IReadOnlyList<string> sentences, double targetSeconds, double maxWords)
    {
        var groups = new List<List<string>>();
        var current = new List<string>();
        var currentWords = 0;

        foreach (var sentence in sentences)
        {
            var words = EstimateWords(sentence);
            if (current.Count > 0 && (EstimateSeconds(string.Join(" ", current), 0) >= targetSeconds || currentWords + words > maxWords))
            {
                groups.Add(current);
                current = [];
                currentWords = 0;
            }
            current.Add(sentence);
            currentWords += words;
        }
        if (current.Count > 0) groups.Add(current);
        return groups;
    }
}
