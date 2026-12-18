using Microsoft.EntityFrameworkCore;
using Nexus.Application.Abstractions;
using Nexus.Application.Common;
using Nexus.Application.Services;
using Nexus.Domain;
using Nexus.Domain.Entities;

namespace Nexus.Application.Agents;

/// <summary>
/// Quality Control Agent: reúne os fatos do vídeo produzido (probe FFmpeg, ativos, fontes, duplicidade),
/// aplica as regras do QualityEvaluator e persiste o relatório no vídeo. Conteúdo reprovado nunca é publicado.
/// </summary>
public sealed class QualityControlService
{
    private readonly INexusDbContext _db;
    private readonly IMediaProbe _probe;
    private readonly IStorageService _storage;
    private readonly SettingsService _settings;
    private readonly IClock _clock;

    public QualityControlService(INexusDbContext db, IMediaProbe probe, IStorageService storage, SettingsService settings, IClock clock)
    {
        _db = db;
        _probe = probe;
        _storage = storage;
        _settings = settings;
        _clock = clock;
    }

    public async Task<(QualityReport Report, AgentRunOutput Output)> RunAsync(Production production, Channel channel, Video video, Script script, IReadOnlyList<Scene> scenes, CancellationToken ct)
    {
        var absolute = _storage.GetAbsolutePath(video.RelativePath);
        var exists = File.Exists(absolute);
        var media = exists ? await _probe.ProbeAsync(absolute, ct) : new MediaInfo { Success = false, Error = "Arquivo ausente." };
        var size = exists ? new FileInfo(absolute).Length : 0;

        var assets = await _db.Assets.AsNoTracking().Where(a => a.ProductionId == production.Id).ToListAsync(ct);
        var subtitle = assets.FirstOrDefault(a => a.Kind == AssetKind.Subtitle);
        var subtitleExists = subtitle is not null && _storage.Exists(subtitle.RelativePath);
        var subtitleSize = subtitleExists ? _storage.GetSize(subtitle.RelativePath) : 0;
        var subtitleCues = 0;
        if (subtitleExists && subtitle is not null)
        {
            var text = await File.ReadAllTextAsync(_storage.GetAbsolutePath(subtitle.RelativePath), ct);
            subtitleCues = CountOccurrences(text, "-->");
        }

        var imageAssetIds = scenes.Where(s => s.ImageAssetId.HasValue).Select(s => s.ImageAssetId!.Value).ToHashSet();
        var narrationAssetIds = scenes.Where(s => s.NarrationAssetId.HasValue).Select(s => s.NarrationAssetId!.Value).ToHashSet();
        var assetById = assets.ToDictionary(a => a.Id);
        var withImage = scenes.Count(s => s.ImageAssetId is Guid id && imageAssetIds.Contains(id) && assetById.TryGetValue(id, out var a) && _storage.Exists(a.RelativePath));
        var withNarration = scenes.Count(s => s.NarrationAssetId is Guid id && narrationAssetIds.Contains(id) && assetById.TryGetValue(id, out var a) && _storage.Exists(a.RelativePath) && s.DurationSeconds > 0.5);
        var withPrompt = scenes.Count(s => !string.IsNullOrWhiteSpace(s.ImagePrompt) && s.NarrationExcerpt.Length > 0);

        var research = await _db.Researches.AsNoTracking().Include(r => r.Sources).FirstOrDefaultAsync(r => r.Id == production.ResearchId, ct);
        var sourcesPresent = research is not null && research.Sources.Any(s => s.Url.StartsWith("http", StringComparison.OrdinalIgnoreCase));
        var researchApproved = research is not null && research.Status == ResearchStatus.Approved;

        var others = await _db.Videos.AsNoTracking().Where(v => v.ProductionId != production.Id)
            .Select(v => new { v.Title, v.Description }).ToListAsync(ct);
        var maxSimilarity = 0.0;
        foreach (var other in others)
        {
            var sim = Math.Max(TextAnalysis.Similarity(script.Title, other.Title), TextAnalysis.Similarity(script.Title + " " + script.Hook, other.Title + " " + other.Description));
            if (sim > maxSimilarity) maxSimilarity = sim;
        }

        var minDuration = await _settings.GetDoubleAsync(SettingKeys.QualityMinDurationSeconds, ct);
        var maxDuration = await _settings.GetDoubleAsync(SettingKeys.QualityMaxDurationSeconds, ct);
        var duplicateThreshold = await _settings.GetDoubleAsync(SettingKeys.QualityDuplicateSimilarity, ct);

        var facts = new QualityFacts
        {
            VideoFileExists = exists,
            FileSizeBytes = size,
            Media = media,
            ExpectedDurationSeconds = scenes.Sum(s => s.DurationSeconds),
            ChannelTargetDurationSeconds = channel.TargetDurationSeconds,
            ExpectedSceneCount = scenes.Count,
            ScenesWithImage = withImage,
            ScenesWithNarration = withNarration,
            ScenesWithPrompt = withPrompt,
            SubtitleFileExists = subtitleExists,
            SubtitleFileSize = subtitleSize,
            SubtitleCueCount = subtitleCues,
            Assets = assets.Select(a => new AssetRightsInfo(a.Kind.ToString(), a.FileName, a.License, a.IsDemo, a.Provider)).ToList(),
            SourcesPresent = sourcesPresent,
            ResearchReliability = research?.ReliabilityScore ?? 0,
            ResearchApproved = researchApproved,
            MinReliabilityScore = ResearchService.EffectiveMinReliability(channel),
            MaxSimilarityToOtherVideos = maxSimilarity,
            DuplicateSimilarityThreshold = duplicateThreshold > 0 ? duplicateThreshold : 0.62,
            MinDurationSeconds = minDuration > 0 ? minDuration : 10,
            MaxDurationSeconds = maxDuration > 0 ? maxDuration : 180,
            IsDemo = production.IsDemo
        };

        var now = _clock.UtcNow;
        var report = QualityEvaluator.Evaluate(facts, now);
        video.QualityStatus = report.Passed ? VideoQualityStatus.Passed : VideoQualityStatus.Failed;
        video.QualityScore = report.Score;
        video.QualityReportJson = JsonHelper.Serialize(report);
        production.UpdatedAt = now;
        await _db.SaveChangesAsync(ct);

        return (report, new AgentRunOutput
        {
            OutputSummary = $"Controle de qualidade: {report.Summary}",
            Provider = "nexus-qc"
        });
    }

    private static int CountOccurrences(string text, string token)
    {
        var count = 0;
        var index = 0;
        while ((index = text.IndexOf(token, index, StringComparison.Ordinal)) >= 0)
        {
            count++;
            index += token.Length;
        }
        return count;
    }
}
