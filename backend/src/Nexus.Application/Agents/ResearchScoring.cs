using Nexus.Domain;
using Nexus.Domain.Entities;

namespace Nexus.Application.Agents;

public sealed record ResearchClaim
{
    public ClaimKind Kind { get; init; }
    public string Text { get; init; } = string.Empty;
    public string? SourceUrl { get; init; }
}

public static class ResearchScoring
{
    /// <summary>
    /// Confiabilidade (0-100): média ponderada da qualidade das fontes (60%),
    /// proporção de fatos verificados em relação às demais afirmações (25%) e quantidade de fontes (15%).
    /// </summary>
    public static int ComputeReliability(IReadOnlyCollection<Source> sources, IReadOnlyCollection<ResearchClaim> claims)
    {
        if (sources.Count == 0) return 0;

        double sourceScore = 0;
        foreach (var source in sources)
        {
            var weight = source.Reliability switch
            {
                ReliabilityLevel.High => 1.0,
                ReliabilityLevel.Medium => 0.65,
                _ => 0.3
            };
            if (source.Kind is SourceKind.Encyclopedia or SourceKind.OfficialData or SourceKind.Academic)
                weight = Math.Min(1.0, weight + 0.08);
            sourceScore += weight;
        }
        sourceScore /= sources.Count;

        var factRatio = claims.Count == 0
            ? 0
            : claims.Count(c => c.Kind == ClaimKind.Fact) / (double)claims.Count;
        var countScore = Math.Min(1.0, sources.Count / 3.0);

        var score = (0.60 * sourceScore + 0.25 * factRatio + 0.15 * countScore) * 100.0;
        return (int)Math.Round(Math.Clamp(score, 0, 100));
    }

    /// <summary>Pontuação editorial (0-100): potencial narrativo (45%), confiabilidade (35%) e originalidade (20%).</summary>
    public static int ComputeEditorialScore(int narrativePotential, int reliability, double maxSimilarityToExisting)
    {
        var originality = Math.Clamp(1.0 - maxSimilarityToExisting, 0, 1) * 100.0;
        var score = 0.45 * Math.Clamp(narrativePotential, 0, 100) + 0.35 * Math.Clamp(reliability, 0, 100) + 0.20 * originality;
        return (int)Math.Round(Math.Clamp(score, 0, 100));
    }

    public static int ComputeNarrativePotential(int factCount, int legendOrSpeculationCount, int hypothesisCount)
    {
        var value = 45 + factCount * 8 + legendOrSpeculationCount * 6 + hypothesisCount * 4;
        return Math.Clamp(value, 0, 100);
    }
}
