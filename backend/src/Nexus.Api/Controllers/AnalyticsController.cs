using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Nexus.Api.Contracts;
using Nexus.Application.Abstractions;
using Nexus.Application.Common;
using Nexus.Application.Services;
using Nexus.Domain;
using Nexus.Domain.Entities;

namespace Nexus.Api.Controllers;

[ApiController]
[Route("api/analytics")]
[Authorize]
public sealed class AnalyticsController : ControllerBase
{
    private readonly INexusDbContext _db;
    private readonly AnalyticsService _analytics;
    private readonly IClock _clock;

    public AnalyticsController(INexusDbContext db, AnalyticsService analytics, IClock clock)
    {
        _db = db;
        _analytics = analytics;
        _clock = clock;
    }

    /// <summary>
    /// Visão geral de desempenho. Somente métricas REAIS coletadas pelas APIs oficiais entram nos totais.
    /// Publicações [DEMO] nunca recebem métricas fabricadas.
    /// </summary>
    [HttpGet("overview")]
    public async Task<IActionResult> Overview([FromQuery] int? days, [FromQuery] Guid? channelId, CancellationToken ct)
    {
        var now = _clock.UtcNow;
        var window = Math.Clamp(days ?? 30, 1, 365);
        var from = now.AddDays(-window);

        // Publicações reais publicadas (fonte da verdade sobre o que pode ter métrica).
        var pubsQuery = _db.Publications.AsNoTracking().Where(p => p.Status == PublicationStatus.Published);
        if (channelId is not null) pubsQuery = pubsQuery.Where(p => p.ChannelId == channelId);
        var pubs = await pubsQuery.Select(p => new { p.Id, p.VideoId, p.ChannelId, p.Platform, p.PublishedAt, p.IsDemo, p.ExternalUrl }).ToListAsync(ct);
        var realPubIds = pubs.Where(p => !p.IsDemo).Select(p => p.Id).ToHashSet();
        var demoPublished = pubs.Count(p => p.IsDemo);

        var metricQuery = _db.Metrics.AsNoTracking().AsQueryable();
        if (channelId is not null)
        {
            var pubIds = pubs.Select(p => p.Id).ToList();
            metricQuery = metricQuery.Where(m => m.PublicationId != null && pubIds.Contains(m.PublicationId.Value));
        }
        var allMetrics = await metricQuery.Select(m => new MetricSnapshot(m.Id, m.VideoId, m.PublicationId, m.Platform, m.CapturedAt, m.Views, m.Likes, m.Comments, m.Shares, m.Saves, m.RetentionRate, m.FollowersGained)).ToListAsync(ct);

        // Apenas métricas vinculadas a publicações reais (se houver publicação vinculada).
        var realMetrics = allMetrics.Where(m => m.PublicationId is null || realPubIds.Contains(m.PublicationId.Value)).ToList();
        var windowMetrics = realMetrics.Where(m => m.CapturedAt >= from).ToList();
        var latestAll = LatestPerPublication(realMetrics);
        var latestWindow = LatestPerPublication(windowMetrics);

        var videoIds = latestAll.Select(m => m.VideoId).Distinct().ToList();
        var videos = await _db.Videos.AsNoTracking().Where(v => videoIds.Contains(v.Id))
            .Select(v => new { v.Id, v.Code, v.Title, v.Category, v.ChannelId, ChannelName = v.Channel != null ? v.Channel.Name : string.Empty, v.IsDemo, v.ProductionId })
            .ToListAsync(ct);
        var videoById = videos.ToDictionary(v => v.Id);
        var pubById = pubs.ToDictionary(p => p.Id);

        long views = latestAll.Sum(m => m.Views);
        long likes = latestAll.Sum(m => m.Likes);
        long comments = latestAll.Sum(m => m.Comments);
        long shares = latestAll.Sum(m => m.Shares);
        long followers = latestAll.Sum(m => m.FollowersGained ?? 0);

        var byPlatform = latestAll.GroupBy(m => m.Platform).Select(g => new
        {
            platform = g.Key.ToString(), platformLabel = g.Key.PtBr(),
            publications = g.Count(),
            views = g.Sum(m => m.Views), likes = g.Sum(m => m.Likes), comments = g.Sum(m => m.Comments), shares = g.Sum(m => m.Shares),
            engagementRate = Rate(g.Sum(m => m.Views), g.Sum(m => m.Likes), g.Sum(m => m.Comments), g.Sum(m => m.Shares))
        }).OrderByDescending(x => x.views).ToList();

        var byCategory = latestAll.Where(m => videoById.ContainsKey(m.VideoId)).GroupBy(m => videoById[m.VideoId].Category).Select(g => new
        {
            category = g.Key.ToString(), categoryLabel = g.Key.PtBr(),
            publications = g.Count(),
            views = g.Sum(m => m.Views),
            engagementRate = Rate(g.Sum(m => m.Views), g.Sum(m => m.Likes), g.Sum(m => m.Comments), g.Sum(m => m.Shares))
        }).OrderByDescending(x => x.views).ToList();

        var topVideos = latestAll.OrderByDescending(m => m.Views).Take(10).Select(m =>
        {
            videoById.TryGetValue(m.VideoId, out var v);
            pubById.TryGetValue(m.PublicationId ?? Guid.Empty, out var p);
            return new
            {
                videoId = m.VideoId, videoCode = v?.Code, title = v?.Title, categoryLabel = v?.Category.PtBr(), channelName = v?.ChannelName,
                platform = m.Platform.ToString(), platformLabel = m.Platform.PtBr(), externalUrl = p?.ExternalUrl,
                capturedAt = m.CapturedAt, views = m.Views, likes = m.Likes, comments = m.Comments, shares = m.Shares, saves = m.Saves,
                retentionRate = m.RetentionRate,
                engagementRate = Rate(m.Views, m.Likes, m.Comments, m.Shares)
            };
        }).ToList();

        // Série temporal: para cada dia com coleta, soma o snapshot mais recente de cada publicação naquele dia.
        var series = windowMetrics.GroupBy(m => m.CapturedAt.Date).OrderBy(g => g.Key).Select(g =>
        {
            var dayLatest = g.GroupBy(m => m.PublicationId ?? Guid.Empty).Select(x => x.OrderByDescending(m => m.CapturedAt).First()).ToList();
            return new
            {
                date = g.Key.ToString("yyyy-MM-dd"),
                views = dayLatest.Sum(m => m.Views), likes = dayLatest.Sum(m => m.Likes), comments = dayLatest.Sum(m => m.Comments), shares = dayLatest.Sum(m => m.Shares),
                publications = dayLatest.Count
            };
        }).ToList();

        // Publicações publicadas por dia (reais x demo) no período.
        var realPublished = pubs.Where(p => !p.IsDemo && p.PublishedAt != null).ToList();
        var publishedInWindow = realPublished.Count(p => p.PublishedAt >= from);

        var recommendationsCount = await _db.Recommendations.AsNoTracking().CountAsync(r => !r.IsDismissed, ct);
        var lastCollected = realMetrics.Count > 0 ? realMetrics.Max(m => m.CapturedAt) : (DateTime?)null;

        return Ok(new
        {
            windowDays = window, from, to = now,
            hasData = latestAll.Count > 0,
            note = "Os indicadores usam exclusivamente métricas reais coletadas pelas APIs oficiais das plataformas. Publicações [DEMO] não possuem métricas e não são contabilizadas aqui.",
            realPublications = realPublished.Count,
            realPublishedInWindow = publishedInWindow,
            demoPublications = demoPublished,
            publicationsWithMetrics = latestAll.Count,
            metricsSnapshots = realMetrics.Count,
            lastCollectedAt = lastCollected,
            recommendationsActive = recommendationsCount,
            totals = new
            {
                views, likes, comments, shares, followersGained = followers,
                engagementRate = Rate(views, likes, comments, shares),
                avgViewsPerPublication = latestAll.Count > 0 ? Math.Round(views / (double)latestAll.Count, 1) : 0
            },
            byPlatform,
            byCategory,
            topVideos,
            series
        });
    }

    [HttpGet("recommendations")]
    public async Task<IActionResult> Recommendations([FromQuery] bool? includeDismissed, CancellationToken ct)
    {
        var query = _db.Recommendations.AsNoTracking().AsQueryable();
        if (includeDismissed != true) query = query.Where(r => !r.IsDismissed);
        var items = await query.OrderByDescending(r => r.CreatedAt).Take(100).ToListAsync(ct);
        return Ok(new
        {
            items = items.Select(r => new { r.Id, r.ChannelId, r.Title, r.Body, r.Basis, r.Source, sourceLabel = r.Source == "Analyst" ? "Analyst Agent (LLM)" : "Heurística sobre métricas reais", r.IsDismissed, r.CreatedAt }),
            note = "Recomendações são geradas apenas a partir de métricas reais. Sem métricas coletadas, nenhuma recomendação é inventada."
        });
    }

    [HttpPost("recommendations/generate")]
    public async Task<IActionResult> GenerateRecommendations([FromBody] GenerateRecommendationsRequest? request, CancellationToken ct)
    {
        var includeLlm = request?.IncludeLlm ?? false;
        var created = await _analytics.GenerateRecommendationsAsync(includeLlm, ct);
        return Ok(new
        {
            generated = created.Count,
            message = created.Count > 0
                ? $"{created.Count} recomendação(ões) gerada(s) a partir de métricas reais."
                : "Nenhuma recomendação gerada: ainda não há métricas reais coletadas suficientes. Nenhum dado foi inventado.",
            items = created.Select(r => new { r.Id, r.Title, r.Body, r.Basis, r.Source, r.CreatedAt })
        });
    }

    [HttpPost("recommendations/{id:guid}/dismiss")]
    public async Task<IActionResult> DismissRecommendation(Guid id, CancellationToken ct)
    {
        var rec = await _db.Recommendations.FirstOrDefaultAsync(r => r.Id == id, ct) ?? throw new NotFoundException("Recomendação não encontrada.");
        rec.IsDismissed = true;
        await _db.SaveChangesAsync(ct);
        return Ok(new { message = "Recomendação dispensada.", id = rec.Id });
    }

    /// <summary>Dispara imediatamente a coleta de métricas reais pelas APIs oficiais.</summary>
    [HttpPost("collect")]
    public async Task<IActionResult> Collect(CancellationToken ct)
    {
        var summary = await _analytics.CollectAsync(ct);
        return Ok(new
        {
            summary.PublicationsChecked, summary.MetricsSaved, summary.SkippedDemo, summary.Errors, summary.Message
        });
    }

    private static List<MetricSnapshot> LatestPerPublication(IEnumerable<MetricSnapshot> metrics) =>
        metrics.GroupBy(m => m.PublicationId?.ToString("N") ?? (m.VideoId.ToString("N") + ":" + m.Platform))
            .Select(g => g.OrderByDescending(m => m.CapturedAt).First())
            .ToList();

    private static double Rate(long views, long likes, long comments, long shares) =>
        views <= 0 ? 0 : Math.Round((likes + comments + shares) * 100.0 / views, 2);

    public sealed record MetricSnapshot(Guid Id, Guid VideoId, Guid? PublicationId, Platform Platform, DateTime CapturedAt, long Views, long Likes, long Comments, long Shares, long? Saves, double? RetentionRate, long? FollowersGained);
}
