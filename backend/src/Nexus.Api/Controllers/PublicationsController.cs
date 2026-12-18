using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Nexus.Api.Contracts;
using Nexus.Api.Support;
using Nexus.Application.Abstractions;
using Nexus.Application.Common;
using Nexus.Application.Services;
using Nexus.Domain;
using Nexus.Domain.Entities;

namespace Nexus.Api.Controllers;

[ApiController]
[Route("api/publications")]
[Authorize]
public sealed class PublicationsController : ControllerBase
{
    private readonly INexusDbContext _db;
    private readonly IClock _clock;
    private readonly PublishingService _publishing;
    private readonly PublicationSchedulingService _scheduling;

    public PublicationsController(INexusDbContext db, IClock clock, PublishingService publishing, PublicationSchedulingService scheduling)
    {
        _db = db;
        _clock = clock;
        _publishing = publishing;
        _scheduling = scheduling;
    }

    [HttpGet]
    public async Task<IActionResult> List([FromQuery] string? status, [FromQuery] string? platform, [FromQuery] Guid? videoId, [FromQuery] Guid? channelId,
        [FromQuery] Guid? productionId, [FromQuery] bool? isDemo, [FromQuery] string? q, [FromQuery] int? page, [FromQuery] int? pageSize, CancellationToken ct)
    {
        var query = _db.Publications.AsNoTracking().AsQueryable();
        if (!string.IsNullOrWhiteSpace(status) && Enum.TryParse<PublicationStatus>(status, true, out var st)) query = query.Where(p => p.Status == st);
        if (!string.IsNullOrWhiteSpace(platform) && Enum.TryParse<Platform>(platform, true, out var pl)) query = query.Where(p => p.Platform == pl);
        if (videoId is not null) query = query.Where(p => p.VideoId == videoId);
        if (channelId is not null) query = query.Where(p => p.ChannelId == channelId);
        if (isDemo is not null) query = query.Where(p => p.IsDemo == isDemo);
        if (productionId is not null) query = query.Where(p => _db.Videos.Any(v => v.Id == p.VideoId && v.ProductionId == productionId));
        if (!string.IsNullOrWhiteSpace(q))
        {
            var needle = q.Trim();
            query = query.Where(p => EF.Functions.ILike(p.Title, $"%{needle}%") || (p.ExternalId != null && EF.Functions.ILike(p.ExternalId, $"%{needle}%")));
        }
        query = query.OrderByDescending(p => p.CreatedAt);
        var projected = query.Select(p => new
        {
            p.Id, p.VideoId, VideoCode = p.Video != null ? p.Video.Code : string.Empty,
            VideoTitle = p.Video != null ? p.Video.Title : string.Empty,
            ProductionId = p.Video != null ? p.Video.ProductionId : Guid.Empty,
            ProductionRef = p.Video != null && p.Video.Production != null ? p.Video.Production.ReferenceCode : string.Empty,
            p.ChannelId, ChannelName = p.Channel != null ? p.Channel.Name : string.Empty,
            p.PlatformAccountId, AccountName = p.PlatformAccount != null ? p.PlatformAccount.DisplayName : null,
            p.Platform, p.Status, p.ScheduledAt, p.PublishedAt, p.ExternalId, p.ExternalUrl, p.Title, p.Description, p.ErrorMessage,
            p.Attempts, p.MaxAttempts, p.NextRetryAt, p.IdempotencyKey, p.IsDemo, p.CreatedAt, p.UpdatedAt,
            AttemptsCount = _db.PublicationAttempts.Count(a => a.PublicationId == p.Id)
        });
        var paged = await ApiQuery.ToPagedAsync(projected, page, pageSize, ct);
        var pubIds = paged.Items.Select(i => i.Id).ToList();
        var metrics = await _db.Metrics.AsNoTracking().Where(m => m.PublicationId != null && pubIds.Contains(m.PublicationId.Value)).OrderBy(m => m.CapturedAt)
            .Select(m => new { m.PublicationId, m.CapturedAt, m.Views, m.Likes, m.Comments, m.Shares, m.Saves, m.RetentionRate }).ToListAsync(ct);
        var items = paged.Items.Select(p =>
        {
            var latest = metrics.Where(m => m.PublicationId == p.Id).OrderByDescending(m => m.CapturedAt).FirstOrDefault();
            return new
            {
                p.Id, p.VideoId, p.VideoCode, p.VideoTitle, p.ProductionId, p.ProductionRef, p.ChannelId, p.ChannelName, p.PlatformAccountId, p.AccountName,
                platform = p.Platform.ToString(), platformLabel = p.Platform.PtBr(), status = p.Status.ToString(),
                statusLabel = ProductionsController.PublicationStatusLabel(p.Status), p.ScheduledAt, p.PublishedAt, p.ExternalId, p.ExternalUrl,
                p.Title, p.Description, p.ErrorMessage, p.Attempts, p.MaxAttempts, p.NextRetryAt, p.IdempotencyKey, p.IsDemo, p.CreatedAt, p.UpdatedAt, p.AttemptsCount,
                latestMetrics = latest is null ? null : new
                {
                    latest.CapturedAt, latest.Views, latest.Likes, latest.Comments, latest.Shares, latest.Saves, latest.RetentionRate,
                    engagementRate = latest.Views > 0 ? Math.Round((latest.Likes + latest.Comments + latest.Shares) * 100.0 / latest.Views, 2) : 0
                }
            };
        }).Cast<object>().ToList();
        return Ok(new PagedResult<object>(items, paged.Total, paged.Page, paged.PageSize, paged.TotalPages));
    }

    [HttpGet("{id:guid}")]
    public async Task<IActionResult> Get(Guid id, CancellationToken ct)
    {
        var p = await _db.Publications.AsNoTracking().Include(x => x.Video).ThenInclude(v => v!.Production).Include(x => x.Channel).Include(x => x.PlatformAccount)
            .FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException("Publicação não encontrada.");
        var attempts = await _db.PublicationAttempts.AsNoTracking().Where(a => a.PublicationId == id).OrderByDescending(a => a.CreatedAt).ToListAsync(ct);
        var metrics = await _db.Metrics.AsNoTracking().Where(m => m.PublicationId == id).OrderBy(m => m.CapturedAt).ToListAsync(ct);
        return Ok(new
        {
            publication = new
            {
                p.Id, p.VideoId, videoCode = p.Video?.Code, videoTitle = p.Video?.Title, productionId = p.Video?.ProductionId, productionRef = p.Video?.Production?.ReferenceCode,
                productionStatus = p.Video?.Production?.Status.ToString(), p.ChannelId, channelName = p.Channel?.Name, platform = p.Platform.ToString(), platformLabel = p.Platform.PtBr(),
                status = p.Status.ToString(), statusLabel = ProductionsController.PublicationStatusLabel(p.Status), p.ScheduledAt, p.PublishedAt, p.ExternalId, p.ExternalUrl,
                p.Title, p.Description, p.ErrorMessage, p.Attempts, p.MaxAttempts, p.NextRetryAt, p.IdempotencyKey, p.IsDemo, p.CreatedAt, p.UpdatedAt,
                streamUrl = p.Video != null ? $"/api/videos/{p.Video.Id}/stream" : null
            },
            attempts = attempts.Select(a => new { a.Id, a.Attempt, a.Status, a.HttpStatus, a.RequestSummary, a.ResponseSummary, a.Error, a.CreatedAt }),
            metrics = metrics.Select(m => new
            {
                m.Id, m.CapturedAt, m.Views, m.Likes, m.Comments, m.Shares, m.Saves, m.RetentionRate, m.FollowersGained,
                engagementRate = m.Views > 0 ? Math.Round((m.Likes + m.Comments + m.Shares) * 100.0 / m.Views, 2) : 0
            }),
            metricsNote = p.IsDemo ? "Publicação de demonstração (simulada): não existem métricas reais e nenhuma é fabricada." : "Métricas coletadas pela API oficial da plataforma."
        });
    }

    /// <summary>Reenfileira e tenta publicar imediatamente uma publicação pendente ou com falha.</summary>
    [HttpPost("{id:guid}/retry")]
    public async Task<IActionResult> Retry(Guid id, [FromBody] RetryPublicationRequest? request, CancellationToken ct)
    {
        var publication = await _db.Publications.FirstOrDefaultAsync(p => p.Id == id, ct) ?? throw new NotFoundException("Publicação não encontrada.");
        if (publication.Status == PublicationStatus.Published) throw new ConflictException("A publicação já foi concluída.");
        if (publication.Status == PublicationStatus.Cancelled) throw new ConflictException("A publicação foi cancelada e não pode ser reenfileirada.");
        var now = _clock.UtcNow;
        if (publication.Status == PublicationStatus.Failed || publication.Attempts >= publication.MaxAttempts)
        {
            var extra = Math.Clamp(request?.ExtraAttempts ?? 1, 1, 5);
            publication.MaxAttempts = publication.Attempts + extra;
        }
        publication.Status = PublicationStatus.Pending;
        publication.ScheduledAt = null;
        publication.NextRetryAt = null;
        publication.ErrorMessage = null;
        publication.UpdatedAt = now;
        _db.SystemLogs.Add(new SystemLog
        {
            Timestamp = now, Level = "Information", Category = "Publisher",
            Message = $"Retentativa manual solicitada para a publicação {publication.Id:N} ({publication.Platform.PtBr()}, tentativa {publication.Attempts + 1}/{publication.MaxAttempts})."
        });
        await _db.SaveChangesAsync(ct);

        var published = await _publishing.PublishByIdAsync(id, ct);
        var refreshed = await _db.Publications.AsNoTracking().FirstOrDefaultAsync(p => p.Id == id, ct);
        if (refreshed is not null)
        {
            var video = await _db.Videos.AsNoTracking().FirstOrDefaultAsync(v => v.Id == refreshed.VideoId, ct);
            if (video is not null) await _publishing.RefreshProductionPublishingStateAsync(video.ProductionId, ct);
        }
        return Ok(new
        {
            success = published,
            message = published ? "Publicação concluída." : $"Nova tentativa realizada sem sucesso: {refreshed?.ErrorMessage ?? "erro desconhecido"}",
            publication = refreshed is null ? null : new
            {
                refreshed.Id, status = refreshed.Status.ToString(), statusLabel = ProductionsController.PublicationStatusLabel(refreshed.Status), refreshed.Attempts, refreshed.MaxAttempts,
                refreshed.NextRetryAt, refreshed.ExternalUrl, refreshed.ErrorMessage, refreshed.PublishedAt
            }
        });
    }

    [HttpPost("{id:guid}/cancel")]
    public async Task<IActionResult> Cancel(Guid id, CancellationToken ct)
    {
        var publication = await _db.Publications.FirstOrDefaultAsync(p => p.Id == id, ct) ?? throw new NotFoundException("Publicação não encontrada.");
        if (publication.Status is not (PublicationStatus.Pending or PublicationStatus.Scheduled))
            throw new ConflictException($"Somente publicações pendentes ou agendadas podem ser canceladas (status atual: {ProductionsController.PublicationStatusLabel(publication.Status)}).");
        publication.Status = PublicationStatus.Cancelled;
        publication.NextRetryAt = null;
        publication.UpdatedAt = _clock.UtcNow;
        await _db.SaveChangesAsync(ct);
        return Ok(new { message = "Publicação cancelada.", status = "Cancelled", statusLabel = "Cancelada" });
    }

    [HttpPost("{id:guid}/schedule")]
    public async Task<IActionResult> Schedule(Guid id, [FromBody] PublishProductionRequest request, CancellationToken ct)
    {
        var publication = await _db.Publications.FirstOrDefaultAsync(p => p.Id == id, ct) ?? throw new NotFoundException("Publicação não encontrada.");
        if (publication.Status is not (PublicationStatus.Pending or PublicationStatus.Scheduled))
            throw new ConflictException($"Somente publicações pendentes podem ser reagendadas (status atual: {ProductionsController.PublicationStatusLabel(publication.Status)}).");
        var now = _clock.UtcNow;
        if (request.ScheduledAt is null)
        {
            publication.Status = PublicationStatus.Pending;
            publication.ScheduledAt = null;
        }
        else
        {
            var when = DateTime.SpecifyKind(request.ScheduledAt.Value.ToUniversalTime(), DateTimeKind.Utc);
            if (when <= now.AddSeconds(30)) throw new ValidationException("O horário de agendamento deve estar no futuro.");
            publication.Status = PublicationStatus.Scheduled;
            publication.ScheduledAt = when;
        }
        publication.NextRetryAt = null;
        publication.UpdatedAt = now;
        await _db.SaveChangesAsync(ct);
        return Ok(new
        {
            message = publication.ScheduledAt is null ? "Agendamento removido; publicação voltará a ser processada imediatamente." : $"Publicação agendada para {publication.ScheduledAt:yyyy-MM-dd HH:mm} UTC.",
            status = publication.Status.ToString(), statusLabel = ProductionsController.PublicationStatusLabel(publication.Status), publication.ScheduledAt
        });
    }

    /// <summary>Edita título e descrição de uma publicação pendente ou agendada.</summary>
    [HttpPatch("{id:guid}")]
    public async Task<IActionResult> Edit(Guid id, [FromBody] UpdatePublicationRequest request, CancellationToken ct)
    {
        var publication = await _db.Publications.FirstOrDefaultAsync(p => p.Id == id, ct) ?? throw new NotFoundException("Publicação não encontrada.");
        if (publication.Status is PublicationStatus.Published or PublicationStatus.Uploading or PublicationStatus.Processing)
            throw new ConflictException($"Não é possível editar uma publicação com status {ProductionsController.PublicationStatusLabel(publication.Status)}.");

        if (!string.IsNullOrWhiteSpace(request.Title)) publication.Title = request.Title;
        if (request.Description is not null) publication.Description = request.Description;
        publication.UpdatedAt = _clock.UtcNow;
        await _db.SaveChangesAsync(ct);

        return Ok(new
        {
            message = "Publicação atualizada.",
            publication = new { publication.Id, publication.Title, publication.Description, publication.Status, publication.ScheduledAt }
        });
    }

    /// <summary>Obtém as configurações de agendamento de um canal.</summary>
    [HttpGet("schedule-settings/{channelId:guid}")]
    public async Task<IActionResult> GetScheduleSettings(Guid channelId, CancellationToken ct)
    {
        var settings = await _scheduling.GetOrCreateSettingsAsync(channelId, ct);
        return Ok(new
        {
            settings.Id, settings.ChannelId, settings.VideosPerDay, settings.PreferredHoursJson,
            TimeZoneId = settings.TimeZone.Id, settings.AutoPublishEnabled, settings.CreatedAt, settings.UpdatedAt
        });
    }

    /// <summary>Atualiza as configurações de agendamento de um canal.</summary>
    [HttpPut("schedule-settings/{channelId:guid}")]
    public async Task<IActionResult> UpdateScheduleSettings(Guid channelId, [FromBody] PublicationScheduleSettingsRequest request, CancellationToken ct)
    {
        await _scheduling.UpdateSettingsAsync(channelId, request.VideosPerDay, request.PreferredHoursJson, request.AutoPublishEnabled, ct);
        var settings = await _scheduling.GetOrCreateSettingsAsync(channelId, ct);
        return Ok(new
        {
            message = "Configurações de agendamento atualizadas.",
            settings.Id, settings.ChannelId, settings.VideosPerDay, settings.PreferredHoursJson,
            TimeZoneId = settings.TimeZone.Id, settings.AutoPublishEnabled, settings.CreatedAt, settings.UpdatedAt
        });
    }
}
