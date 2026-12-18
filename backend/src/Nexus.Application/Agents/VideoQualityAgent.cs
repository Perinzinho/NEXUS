using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Nexus.Application.Abstractions;
using Nexus.Application.Common;
using Nexus.Domain;
using Nexus.Domain.Entities;
using System.Text.Json;

namespace Nexus.Application.Agents;

/// <summary>
/// Video Quality Agent: avalia vídeos e cenas gerados quanto à integridade,
/// resolução, proporção, duração, coerência visual, ausência de conteúdo inadequado
/// e coerência entre narração e imagens.
/// </summary>
public sealed class VideoQualityAgent
{
    private readonly INexusDbContext _db;
    private readonly IVideoQualityEvaluator _evaluator;
    private readonly IStorageService _storage;
    private readonly IClock _clock;
    private readonly ILogger<VideoQualityAgent> _logger;

    public VideoQualityAgent(INexusDbContext db, IVideoQualityEvaluator evaluator, IStorageService storage, IClock clock, ILogger<VideoQualityAgent> logger)
    {
        _db = db;
        _evaluator = evaluator;
        _storage = storage;
        _clock = clock;
        _logger = logger;
    }

    /// <summary>Avalia o vídeo final de uma produção.</summary>
    public async Task<VideoQualityReport> EvaluateVideoAsync(
        Guid videoProductionId,
        Video video,
        Script script,
        List<Scene> scenes,
        int minScore,
        CancellationToken ct)
    {
        var absolutePath = _storage.GetAbsolutePath(video.RelativePath);
        var narrationText = string.Join(" ", scenes.Select(s => s.NarrationExcerpt).Where(s => !string.IsNullOrWhiteSpace(s)));
        var visualDescription = string.Join(" ", scenes.Select(s => s.VisualDescription).Where(s => !string.IsNullOrWhiteSpace(s)));
        var style = scenes.FirstOrDefault()?.VisualStyle ?? VisualStyle.Cinematic;

        var result = await _evaluator.EvaluateAsync(absolutePath, narrationText, visualDescription, style, minScore, ct);

        var report = new VideoQualityReport
        {
            VideoProductionId = videoProductionId,
            Score = result.Score,
            Passed = result.Passed,
            MinScore = result.MinScore,
            Summary = result.Summary,
            DetailsJson = JsonSerializer.Serialize(result.Checks.Select(c => new { c.Name, Passed = c.Passed, Detail = c.Detail })),
            RemediationStep = result.Passed ? null : result.RemediationStep,
            IsDemo = video.IsDemo,
            CreatedAt = _clock.UtcNow
        };
        _db.VideoQualityReports.Add(report);

        // Atualiza o status de qualidade do vídeo
        video.QualityStatus = result.Passed ? VideoQualityStatus.Passed : VideoQualityStatus.Failed;
        video.QualityScore = result.Score;
        video.QualityReportJson = report.DetailsJson;

        await _db.SaveChangesAsync(ct);

        _logger.LogInformation("QC vídeo {VideoCode}: score {Score}/100, aprovado={Passed}", video.Code, result.Score, result.Passed);
        return report;
    }

    /// <summary>Avalia uma cena individual gerada.</summary>
    public async Task<VideoQualityReport> EvaluateSceneAsync(
        Guid videoProductionId,
        Guid videoSceneId,
        string absoluteFilePath,
        string narrationText,
        string visualDescription,
        VisualStyle style,
        int minScore,
        CancellationToken ct)
    {
        var result = await _evaluator.EvaluateAsync(absoluteFilePath, narrationText, visualDescription, style, minScore, ct);

        var report = new VideoQualityReport
        {
            VideoProductionId = videoProductionId,
            VideoSceneId = videoSceneId,
            Score = result.Score,
            Passed = result.Passed,
            MinScore = result.MinScore,
            Summary = result.Summary,
            DetailsJson = JsonSerializer.Serialize(result.Checks.Select(c => new { c.Name, Passed = c.Passed, Detail = c.Detail })),
            RemediationStep = result.Passed ? null : result.RemediationStep,
            IsDemo = false,
            CreatedAt = _clock.UtcNow
        };
        _db.VideoQualityReports.Add(report);
        await _db.SaveChangesAsync(ct);

        return report;
    }
}
