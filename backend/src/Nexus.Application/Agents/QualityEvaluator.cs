using System.Globalization;
using Nexus.Application.Abstractions;
using Nexus.Domain;

namespace Nexus.Application.Agents;

public sealed record AssetRightsInfo(string Kind, string FileName, string License, bool IsDemo, string Provider);

public sealed class QualityFacts
{
    public bool VideoFileExists { get; init; }
    public long FileSizeBytes { get; init; }
    public MediaInfo Media { get; init; } = new();
    public double ExpectedDurationSeconds { get; init; }
    public double ChannelTargetDurationSeconds { get; init; } = 45;
    public int ExpectedSceneCount { get; init; }
    public int ScenesWithImage { get; init; }
    public int ScenesWithNarration { get; init; }
    public int ScenesWithPrompt { get; init; }
    public bool SubtitleFileExists { get; init; }
    public long SubtitleFileSize { get; init; }
    public int SubtitleCueCount { get; init; }
    public IReadOnlyList<AssetRightsInfo> Assets { get; init; } = [];
    public bool SourcesPresent { get; init; }
    public int ResearchReliability { get; init; }
    public bool ResearchApproved { get; init; }
    public int MinReliabilityScore { get; init; }
    public double MaxSimilarityToOtherVideos { get; init; }
    public double DuplicateSimilarityThreshold { get; init; } = 0.62;
    public double MinDurationSeconds { get; init; } = 10;
    public double MaxDurationSeconds { get; init; } = 180;
    public bool IsDemo { get; init; }
}

public sealed record QualityCheckResult(string Id, string Title, bool Passed, string Detail, string Severity, string? RemediationStep);

public sealed record QualityReport
{
    public DateTime EvaluatedAt { get; init; }
    public int Score { get; init; }
    public bool Passed { get; init; }
    public string Summary { get; init; } = string.Empty;
    public List<QualityCheckResult> Checks { get; init; } = [];

    public IEnumerable<QualityCheckResult> Failed => Checks.Where(c => !c.Passed);
}

/// <summary>
/// Regras de controle de qualidade (lógica pura, testável): integridade, duração, resolução, proporção,
/// codecs, sincronização, volume, quadros pretos, legendas, ativos, direitos, fontes e duplicidade.
/// </summary>
public static class QualityEvaluator
{
    public const int RequiredWidth = 1080;
    public const int RequiredHeight = 1920;
    public const double MaxSyncToleranceSeconds = 1.5;
    public const double MinMeanVolumeDb = -45.0;
    public const double MaxBlackSeconds = 0.5;

    public static QualityReport Evaluate(QualityFacts facts, DateTime evaluatedAt)
    {
        var checks = new List<QualityCheckResult>();
        var media = facts.Media;

        checks.Add(Check("file-exists", "Integridade do arquivo", facts.VideoFileExists && facts.FileSizeBytes > 10_000,
            facts.VideoFileExists ? $"Arquivo presente ({facts.FileSizeBytes / 1024.0 / 1024.0:0.00} MB)." : "Arquivo de vídeo não encontrado.",
            ProductionStatus.Rendering));

        checks.Add(Check("container-video", "Container e codec de vídeo (MP4/H.264)", media.Success && media.HasVideo && IsH264(media.VideoCodec) && media.FormatName.Contains("mp4", StringComparison.OrdinalIgnoreCase),
            media.Success ? $"Formato: {media.FormatName}; codec de vídeo: {media.VideoCodec}." : $"Não foi possível analisar o arquivo: {media.Error}",
            ProductionStatus.Rendering));

        checks.Add(Check("resolution", "Resolução mínima 1080x1920", media.HasVideo && media.Width == RequiredWidth && media.Height == RequiredHeight,
            $"{media.Width}x{media.Height} (esperado {RequiredWidth}x{RequiredHeight}).",
            ProductionStatus.Rendering));

        var aspect = media.Height > 0 ? media.Width / (double)media.Height : 0;
        checks.Add(Check("aspect-ratio", "Proporção vertical 9:16", media.HasVideo && Math.Abs(aspect - 9.0 / 16.0) <= 0.01,
            $"Proporção {aspect:0.000} (esperado 0,5625).",
            ProductionStatus.Rendering));

        checks.Add(Check("audio-stream", "Faixa de áudio AAC presente", media.Success && media.HasAudio && string.Equals(media.AudioCodec, "aac", StringComparison.OrdinalIgnoreCase),
            $"Codec de áudio: {(string.IsNullOrEmpty(media.AudioCodec) ? "ausente" : media.AudioCodec)}.",
            ProductionStatus.Rendering));

        var syncDelta = Math.Abs(media.DurationSeconds - facts.ExpectedDurationSeconds);
        checks.Add(Check("audio-sync", "Sincronização entre narração e vídeo", facts.ExpectedDurationSeconds > 0 && media.HasVideo && media.HasAudio && syncDelta <= MaxSyncToleranceSeconds,
            $"Vídeo {media.DurationSeconds:0.00}s x narração/cenas {facts.ExpectedDurationSeconds:0.00}s (diferença {syncDelta:0.00}s, tolerância {MaxSyncToleranceSeconds:0.0}s).",
            ProductionStatus.Rendering));

        checks.Add(Check("duration-range", "Duração adequada para plataformas verticais", media.DurationSeconds >= facts.MinDurationSeconds && media.DurationSeconds <= facts.MaxDurationSeconds,
            $"{media.DurationSeconds:0.0}s (faixa permitida: {facts.MinDurationSeconds:0.0}s a {facts.MaxDurationSeconds:0.0}s).",
            ProductionStatus.Rendering));

        checks.Add(Check("audio-level", "Qualidade do áudio (sem silêncio)", media.HasAudio && media.MeanVolumeDb.HasValue && media.MeanVolumeDb.Value > MinMeanVolumeDb,
            media.MeanVolumeDb.HasValue ? $"Volume médio: {media.MeanVolumeDb.Value.ToString("0.0", CultureInfo.InvariantCulture)} dB (mínimo {MinMeanVolumeDb} dB)." : "Volume médio não pôde ser medido.",
            ProductionStatus.AudioGeneration));

        checks.Add(Check("black-frames", "Ausência de telas pretas acidentais", media.HasVideo && media.BlackDurationSeconds <= MaxBlackSeconds,
            $"Quadros pretos detectados: {media.BlackDurationSeconds:0.00}s (máximo {MaxBlackSeconds:0.0}s).",
            ProductionStatus.Rendering));

        checks.Add(Check("scene-images", "Todas as cenas possuem imagem", facts.ExpectedSceneCount > 0 && facts.ScenesWithImage == facts.ExpectedSceneCount,
            $"{facts.ScenesWithImage}/{facts.ExpectedSceneCount} cenas com imagem.",
            ProductionStatus.VisualGeneration));

        checks.Add(Check("scene-narration", "Todas as cenas possuem narração", facts.ExpectedSceneCount > 0 && facts.ScenesWithNarration == facts.ExpectedSceneCount,
            $"{facts.ScenesWithNarration}/{facts.ExpectedSceneCount} cenas com narração.",
            ProductionStatus.AudioGeneration));

        checks.Add(Check("scene-prompts", "Consistência entre roteiro e storyboard (prompts e trechos)", facts.ExpectedSceneCount > 0 && facts.ScenesWithPrompt == facts.ExpectedSceneCount,
            $"{facts.ScenesWithPrompt}/{facts.ExpectedSceneCount} cenas com prompt de imagem e trecho da narração.",
            null));

        checks.Add(Check("subtitles", "Legendas geradas e legíveis", facts.SubtitleFileExists && facts.SubtitleFileSize > 20 && facts.SubtitleCueCount > 0,
            facts.SubtitleFileExists ? $"Arquivo de legendas com {facts.SubtitleCueCount} bloco(s), {facts.SubtitleFileSize} bytes." : "Arquivo de legendas ausente.",
            ProductionStatus.Rendering));

        var rightsProblems = facts.Assets.Where(a => string.IsNullOrWhiteSpace(a.License) || a.License == "unknown" || a.License == "unlicensed").ToList();
        checks.Add(Check("asset-rights", "Direitos de utilização dos ativos", facts.Assets.Count > 0 && rightsProblems.Count == 0,
            facts.Assets.Count == 0 ? "Nenhum ativo registrado." : rightsProblems.Count == 0 ? $"{facts.Assets.Count} ativo(s) com licença registrada." : $"Sem licença: {string.Join(", ", rightsProblems.Select(a => $"{a.Kind}:{a.FileName}"))}.",
            null));

        checks.Add(Check("sources", "Fontes verificáveis e confiabilidade da pesquisa", facts.SourcesPresent && facts.ResearchApproved && facts.ResearchReliability >= facts.MinReliabilityScore,
            $"Fontes: {(facts.SourcesPresent ? "presentes" : "ausentes")}; pesquisa aprovada: {(facts.ResearchApproved ? "sim" : "não")}; confiabilidade {facts.ResearchReliability}/100 (mínimo {facts.MinReliabilityScore}).",
            null));

        checks.Add(Check("duplicate-content", "Conteúdo original (sem repetição de vídeos anteriores)", facts.MaxSimilarityToOtherVideos < facts.DuplicateSimilarityThreshold,
            $"Similaridade máxima com vídeos já produzidos: {facts.MaxSimilarityToOtherVideos:0.00} (limite {facts.DuplicateSimilarityThreshold:0.00}).",
            null));

        var passedCount = checks.Count(c => c.Passed);
        var score = (int)Math.Round(passedCount * 100.0 / checks.Count);
        var passed = checks.All(c => c.Passed);
        var failed = checks.Where(c => !c.Passed).ToList();
        var summary = passed
            ? $"Aprovado em todas as {checks.Count} verificações (score {score})."
            : $"Reprovado em {failed.Count} de {checks.Count} verificações: {string.Join("; ", failed.Select(f => f.Title))}.";

        return new QualityReport { EvaluatedAt = evaluatedAt, Score = score, Passed = passed, Summary = summary, Checks = checks };
    }

    private static QualityCheckResult Check(string id, string title, bool passed, string detail, ProductionStatus? remediationStep)
        => new(id, title, passed, detail, passed ? "info" : (remediationStep is null ? "critical" : "error"), passed ? null : remediationStep?.ToString());

    private static bool IsH264(string codec) => codec.Equals("h264", StringComparison.OrdinalIgnoreCase) || codec.Equals("avc1", StringComparison.OrdinalIgnoreCase);
}
