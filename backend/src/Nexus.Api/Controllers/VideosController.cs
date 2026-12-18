using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Nexus.Api.Support;
using Nexus.Application.Abstractions;
using Nexus.Application.Agents;
using Nexus.Application.Common;
using Nexus.Domain;
using Nexus.Domain.Entities;

namespace Nexus.Api.Controllers;

[ApiController]
[Route("api/videos")]
[Authorize]
public sealed class VideosController : ControllerBase
{
    private readonly INexusDbContext _db;
    private readonly IStorageService _storage;

    public VideosController(INexusDbContext db, IStorageService storage)
    {
        _db = db;
        _storage = storage;
    }

    [HttpGet]
    public async Task<IActionResult> List([FromQuery] Guid? channelId, [FromQuery] string? category, [FromQuery] bool? isDemo, [FromQuery] string? qualityStatus,
        [FromQuery] Guid? productionId, [FromQuery] string? q, [FromQuery] int? page, [FromQuery] int? pageSize, CancellationToken ct)
    {
        var query = _db.Videos.AsNoTracking().AsQueryable();
        if (channelId is not null) query = query.Where(v => v.ChannelId == channelId);
        if (category is not null && Enum.TryParse<ContentCategory>(category, true, out var cat)) query = query.Where(v => v.Category == cat);
        if (isDemo is not null) query = query.Where(v => v.IsDemo == isDemo);
        if (qualityStatus is not null && Enum.TryParse<VideoQualityStatus>(qualityStatus, true, out var qs)) query = query.Where(v => v.QualityStatus == qs);
        if (productionId is not null) query = query.Where(v => v.ProductionId == productionId);
        if (!string.IsNullOrWhiteSpace(q))
        {
            var needle = q.Trim();
            query = query.Where(v => EF.Functions.ILike(v.Title, $"%{needle}%") || EF.Functions.ILike(v.Code, $"%{needle}%") || EF.Functions.ILike(v.Description, $"%{needle}%"));
        }
        query = query.OrderByDescending(v => v.CreatedAt);
        var projected = query.Select(v => new
        {
            v.Id, v.Code, v.ProductionId, ProductionRef = v.Production != null ? v.Production.ReferenceCode : string.Empty,
            ProductionStatus = v.Production != null ? v.Production.Status.ToString() : string.Empty,
            v.ChannelId, ChannelName = v.Channel != null ? v.Channel.Name : string.Empty,
            v.TopicId, TopicTitle = v.Topic != null ? v.Topic.Title : string.Empty,
            v.Category, v.Title, v.Description, v.FileName, v.FileSizeBytes, v.DurationSeconds, v.Width, v.Height, v.Fps,
            VQualityStatus = v.QualityStatus, v.QualityScore, v.IsDemo, v.Version, v.CreatedAt,
            PublicationsTotal = _db.Publications.Count(p => p.VideoId == v.Id),
            PublicationsPublished = _db.Publications.Count(p => p.VideoId == v.Id && p.Status == PublicationStatus.Published)
        });
        var paged = await ApiQuery.ToPagedAsync(projected, page, pageSize, ct);
        var videoIds = paged.Items.Select(v => v.Id).ToList();
        var metricRows = await _db.Metrics.AsNoTracking().Where(m => videoIds.Contains(m.VideoId))
            .Select(m => new MetricRow(m.VideoId, m.PublicationId, m.Platform, m.CapturedAt, m.Views, m.Likes, m.Comments, m.Shares)).ToListAsync(ct);
        var latest = LatestPerPublication(metricRows);

        var items = paged.Items.Select(v =>
        {
            var mine = latest.Where(m => m.VideoId == v.Id).ToList();
            var views = mine.Sum(m => m.Views);
            var likes = mine.Sum(m => m.Likes);
            var comments = mine.Sum(m => m.Comments);
            var shares = mine.Sum(m => m.Shares);
            return new
            {
                v.Id, v.Code, v.ProductionId, v.ProductionRef, v.ProductionStatus, v.ChannelId, v.ChannelName, v.TopicId, v.TopicTitle,
                category = v.Category.ToString(), categoryLabel = v.Category.PtBr(), v.Title, v.Description, v.FileName, v.FileSizeBytes,
                v.DurationSeconds, v.Width, v.Height, v.Fps, qualityStatus = v.VQualityStatus.ToString(), qualityLabel = QualityLabel(v.VQualityStatus), v.QualityScore,
                v.IsDemo, v.Version, v.CreatedAt, v.PublicationsTotal, v.PublicationsPublished,
                metrics = new
                {
                    available = mine.Count > 0,
                    views, likes, comments, shares,
                    engagementRate = views > 0 ? Math.Round((likes + comments + shares) * 100.0 / views, 2) : 0
                },
                streamUrl = $"/api/videos/{v.Id}/stream"
            };
        }).Cast<object>().ToList();
        return Ok(new PagedResult<object>(items, paged.Total, paged.Page, paged.PageSize, paged.TotalPages));
    }

    [HttpGet("{id:guid}")]
    public async Task<IActionResult> Get(Guid id, CancellationToken ct)
    {
        var v = await _db.Videos.AsNoTracking().Include(x => x.Production).Include(x => x.Channel).Include(x => x.Topic).FirstOrDefaultAsync(x => x.Id == id, ct)
                ?? throw new NotFoundException("Vídeo não encontrado.");
        var publications = await _db.Publications.AsNoTracking().Where(p => p.VideoId == id).OrderBy(p => p.Platform).ToListAsync(ct);
        var pubIds = publications.Select(p => p.Id).ToList();
        var attempts = await _db.PublicationAttempts.AsNoTracking().Where(a => pubIds.Contains(a.PublicationId)).OrderByDescending(a => a.CreatedAt).ToListAsync(ct);
        var metrics = await _db.Metrics.AsNoTracking().Where(m => m.VideoId == id).OrderBy(m => m.CapturedAt).ToListAsync(ct);
        var latest = metrics.GroupBy(m => m.PublicationId ?? Guid.Empty).Select(g => g.OrderByDescending(m => m.CapturedAt).First()).ToList();
        var accounts = await _db.PlatformAccounts.AsNoTracking().Where(a => a.ChannelId == v.ChannelId).ToDictionaryAsync(a => a.Id, a => a.DisplayName, ct);

        return Ok(new
        {
            video = new
            {
                v.Id, v.Code, v.ProductionId, productionRef = v.Production?.ReferenceCode, productionStatus = v.Production?.Status.ToString(), productionStatusLabel = v.Production?.Status.PtBr(),
                v.ChannelId, channelName = v.Channel?.Name, v.TopicId, topicTitle = v.Topic?.Title, category = v.Category.ToString(), categoryLabel = v.Category.PtBr(),
                v.Title, v.Description, v.FileName, v.FileSizeBytes, v.DurationSeconds, v.Width, v.Height, v.Fps, v.Sha256,
                qualityStatus = v.QualityStatus.ToString(), qualityLabel = QualityLabel(v.QualityStatus), v.QualityScore,
                qualityReport = ParseReport(v.QualityReportJson), v.IsDemo, v.Version, v.CreatedAt,
                streamUrl = $"/api/videos/{v.Id}/stream", downloadUrl = $"/api/videos/{v.Id}/download"
            },
            publications = publications.Select(p => new
            {
                p.Id, platform = p.Platform.ToString(), platformLabel = p.Platform.PtBr(), status = p.Status.ToString(), statusLabel = ProductionsController.PublicationStatusLabel(p.Status),
                p.ScheduledAt, p.PublishedAt, p.ExternalId, p.ExternalUrl, p.Title, p.Description, p.ErrorMessage, p.Attempts, p.MaxAttempts, p.NextRetryAt, p.IsDemo,
                accountName = p.PlatformAccountId is Guid aid && accounts.TryGetValue(aid, out var n) ? n : null,
                attemptLogs = attempts.Where(a => a.PublicationId == p.Id).Select(a => new { a.Id, a.Attempt, a.Status, a.HttpStatus, a.RequestSummary, a.ResponseSummary, a.Error, a.CreatedAt })
            }),
            metricsLatest = latest.Select(m => new
            {
                m.Id, m.PublicationId, platform = m.Platform.ToString(), platformLabel = m.Platform.PtBr(), m.CapturedAt, m.Views, m.Likes, m.Comments, m.Shares, m.Saves,
                m.RetentionRate, m.FollowersGained, engagementRate = m.Views > 0 ? Math.Round((m.Likes + m.Comments + m.Shares) * 100.0 / m.Views, 2) : 0
            }),
            metricsHistory = metrics.Select(m => new { m.Id, m.PublicationId, platform = m.Platform.ToString(), m.CapturedAt, m.Views, m.Likes, m.Comments, m.Shares }),
            metricsNote = "Métricas vêm exclusivamente das APIs oficiais das plataformas para publicações reais. Publicações [DEMO] não possuem métricas."
        });
    }

    [HttpGet("{id:guid}/stream")]
    [AllowAnonymous]
    public async Task<IActionResult> Stream(Guid id, CancellationToken ct)
    {
        var video = await _db.Videos.AsNoTracking().FirstOrDefaultAsync(v => v.Id == id, ct) ?? throw new NotFoundException("Vídeo não encontrado.");
        return ServeVideo(video, download: false);
    }

    [HttpGet("{id:guid}/download")]
    [AllowAnonymous]
    public async Task<IActionResult> Download(Guid id, CancellationToken ct)
    {
        var video = await _db.Videos.AsNoTracking().FirstOrDefaultAsync(v => v.Id == id, ct) ?? throw new NotFoundException("Vídeo não encontrado.");
        return ServeVideo(video, download: true);
    }

    private IActionResult ServeVideo(Video video, bool download)
    {
        if (string.IsNullOrWhiteSpace(video.RelativePath)) throw new NotFoundException("Arquivo de vídeo não registrado.");
        var absolute = _storage.GetAbsolutePath(video.RelativePath);
        if (!System.IO.File.Exists(absolute)) throw new NotFoundException("Arquivo de vídeo não encontrado no armazenamento local.");
        return PhysicalFile(absolute, "video/mp4", fileDownloadName: download ? video.FileName : null, enableRangeProcessing: true);
    }

    public static string QualityLabel(VideoQualityStatus status) => status switch
    {
        VideoQualityStatus.Passed => "Aprovado",
        VideoQualityStatus.Failed => "Reprovado",
        _ => "Pendente"
    };

    private static List<MetricRow> LatestPerPublication(IEnumerable<MetricRow> rows) =>
        rows.GroupBy(r => r.VideoId.ToString("N") + ":" + (r.PublicationId?.ToString("N") ?? "none"))
            .Select(g => g.OrderByDescending(r => r.CapturedAt).First())
            .ToList();

    public sealed record MetricRow(Guid VideoId, Guid? PublicationId, Platform Platform, DateTime CapturedAt, long Views, long Likes, long Comments, long Shares);

    private static object? ParseReport(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return null;
            return JsonSerializer.Deserialize<QualityReport>(json, new JsonSerializerOptions(JsonSerializerDefaults.Web)
            {
                PropertyNameCaseInsensitive = true,
                Converters = { new JsonStringEnumConverter() }
            });
        }
        catch { return null; }
    }
}
