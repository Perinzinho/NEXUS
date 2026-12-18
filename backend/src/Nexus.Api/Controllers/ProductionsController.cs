using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Nexus.Api.Contracts;
using Nexus.Api.Support;
using Nexus.Application.Abstractions;
using Nexus.Application.Agents;
using Nexus.Application.Common;
using Nexus.Application.Services;
using Nexus.Domain;
using Nexus.Domain.Entities;

namespace Nexus.Api.Controllers;

[ApiController]
[Route("api/productions")]
[Authorize]
public sealed class ProductionsController : ControllerBase
{
    private readonly INexusDbContext _db;
    private readonly IClock _clock;
    private readonly SettingsService _settings;
    private readonly BudgetService _budget;
    private readonly PublishingService _publishing;

    public ProductionsController(INexusDbContext db, IClock clock, SettingsService settings, BudgetService budget, PublishingService publishing)
    {
        _db = db;
        _clock = clock;
        _settings = settings;
        _budget = budget;
        _publishing = publishing;
    }

    [HttpGet]
    public async Task<IActionResult> List([FromQuery] string? status, [FromQuery] Guid? channelId, [FromQuery] bool? isDemo, [FromQuery] string? q,
        [FromQuery] int? page, [FromQuery] int? pageSize, CancellationToken ct)
    {
        var query = _db.Productions.AsNoTracking().AsQueryable();
        if (!string.IsNullOrWhiteSpace(status) && Enum.TryParse<ProductionStatus>(status, true, out var st)) query = query.Where(p => p.Status == st);
        if (channelId is not null) query = query.Where(p => p.ChannelId == channelId);
        if (isDemo is not null) query = query.Where(p => p.IsDemo == isDemo);
        if (!string.IsNullOrWhiteSpace(q))
        {
            var needle = q.Trim();
            query = query.Where(p => EF.Functions.ILike(p.ReferenceCode, $"%{needle}%") || (p.TopicHint != null && EF.Functions.ILike(p.TopicHint, $"%{needle}%"))
                || (p.Topic != null && EF.Functions.ILike(p.Topic.Title, $"%{needle}%")));
        }
        query = query.OrderByDescending(p => p.CreatedAt);
        var projected = query.Select(p => new
        {
            p.Id, p.ReferenceCode, p.ChannelId, ChannelName = p.Channel != null ? p.Channel.Name : string.Empty,
            p.TopicId, TopicTitle = p.Topic != null ? p.Topic.Title : p.TopicHint,
            TopicCategory = p.Topic != null ? p.Topic.Category : p.CategoryHint,
            PStatus = p.Status, p.Progress, p.RetryCount, p.MaxRetries, p.RemediationCount, p.IsDemo, p.TopicHint,
            p.CancelRequested, p.ErrorMessage, p.FailedStep, p.ScheduledAt, p.StartedAt, p.CompletedAt, p.CreatedAt, p.UpdatedAt,
            Video = _db.Videos.Where(v => v.ProductionId == p.Id).Select(v => new { v.Id, v.Code, v.QualityStatus, v.DurationSeconds }).FirstOrDefault(),
            PublicationsTotal = _db.Publications.Count(pub => _db.Videos.Any(v => v.ProductionId == p.Id && v.Id == pub.VideoId)),
            PublicationsPublished = _db.Publications.Count(pub => _db.Videos.Any(v => v.ProductionId == p.Id && v.Id == pub.VideoId) && pub.Status == PublicationStatus.Published),
            CostUsd = _db.Costs.Where(c => c.ProductionId == p.Id).Sum(c => (decimal?)c.AmountUsd) ?? 0m
        });
        var paged = await ApiQuery.ToPagedAsync(projected, page, pageSize, ct);
        var items = paged.Items.Select(p => new
        {
            p.Id, p.ReferenceCode, p.ChannelId, p.ChannelName, p.TopicId, p.TopicTitle,
            topicCategory = p.TopicCategory?.ToString(), topicCategoryLabel = p.TopicCategory?.PtBr(),
            status = p.PStatus.ToString(), statusLabel = p.PStatus.PtBr(), p.Progress, p.RetryCount, p.MaxRetries, p.RemediationCount,
            p.IsDemo, p.TopicHint, p.CancelRequested, p.ErrorMessage, p.FailedStep, p.ScheduledAt, p.StartedAt, p.CompletedAt, p.CreatedAt, p.UpdatedAt,
            video = p.Video is null ? null : new { p.Video.Id, p.Video.Code, qualityStatus = p.Video.QualityStatus.ToString(), p.Video.DurationSeconds },
            p.PublicationsTotal, p.PublicationsPublished, p.CostUsd
        }).Cast<object>().ToList();
        return Ok(new PagedResult<object>(items, paged.Total, paged.Page, paged.PageSize, paged.TotalPages));
    }

    [HttpGet("{id:guid}")]
    public async Task<IActionResult> Get(Guid id, CancellationToken ct)
    {
        var p = await _db.Productions.AsNoTracking()
            .Include(x => x.Channel).Include(x => x.Topic)
            .FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException("Produção não encontrada.");

        var research = p.ResearchId is null ? null : await _db.Researches.AsNoTracking().FirstOrDefaultAsync(r => r.Id == p.ResearchId, ct);
        var sources = research is null ? [] : await _db.Sources.AsNoTracking().Where(s => s.ResearchId == research.Id).OrderByDescending(s => s.Reliability).ToListAsync(ct);
        var script = p.ScriptId is null ? null : await _db.Scripts.AsNoTracking().Include(s => s.Topic).FirstOrDefaultAsync(s => s.Id == p.ScriptId, ct);
        var scenes = script is null ? [] : await _db.Scenes.AsNoTracking().Where(s => s.ScriptId == script.Id).OrderBy(s => s.Number).ToListAsync(ct);
        var video = await _db.Videos.AsNoTracking().FirstOrDefaultAsync(v => v.ProductionId == id, ct);
        var publications = await _db.Publications.AsNoTracking().Where(pub => video != null && pub.VideoId == video.Id).OrderBy(pub => pub.Platform).ToListAsync(ct);
        var pubIds = publications.Select(pub => pub.Id).ToList();
        var attempts = await _db.PublicationAttempts.AsNoTracking().Where(a => pubIds.Contains(a.PublicationId)).OrderByDescending(a => a.CreatedAt).ToListAsync(ct);
        var executions = await _db.AgentExecutions.AsNoTracking().Where(e => e.ProductionId == id).OrderByDescending(e => e.StartedAt).Take(60).ToListAsync(ct);
        var agentNames = await _db.Agents.AsNoTracking().ToDictionaryAsync(a => a.Id, a => a.Name, ct);
        var costs = await _db.Costs.AsNoTracking().Where(c => c.ProductionId == id).OrderByDescending(c => c.CreatedAt).ToListAsync(ct);
        var logs = await _db.SystemLogs.AsNoTracking().Where(l => l.ProductionId == id).OrderByDescending(l => l.Timestamp).Take(80).ToListAsync(ct);
        var assetIds = scenes.SelectMany(s => new[] { s.ImageAssetId, s.NarrationAssetId }).Where(x => x != null).Select(x => x!.Value).Distinct().ToList();
        var assets = await _db.Assets.AsNoTracking().Where(a => assetIds.Contains(a.Id)).ToDictionaryAsync(a => a.Id, ct);

        var steps = ProductionWorkflow.PipelineSteps.Select(step => new
        {
            status = step.ToString(),
            label = step.PtBr(),
            progress = ProductionWorkflow.ProgressFor(step),
            state = StepState(p, step)
        }).ToList();

        object? SceneAsset(Guid? assetId)
        {
            if (assetId is null || !assets.TryGetValue(assetId.Value, out var a)) return null;
            return new { a.Id, a.Kind, a.MimeType, a.DurationSeconds, a.Width, a.Height, a.Provider, a.IsDemo, a.License, url = $"/api/assets/{a.Id}/content" };
        }

        return Ok(new
        {
            production = new
            {
                p.Id, p.ReferenceCode, p.ChannelId, channelName = p.Channel?.Name, channelSlug = p.Channel?.Slug,
                p.TopicId, topicTitle = p.Topic?.Title, topicCategory = p.Topic?.Category.ToString(), topicCategoryLabel = p.Topic?.Category.PtBr(),
                status = p.Status.ToString(), statusLabel = p.Status.PtBr(), previousStatus = p.PreviousStatus?.ToString(), p.Progress,
                p.RetryCount, p.MaxRetries, p.RemediationCount, p.IsDemo, p.TopicHint, p.CategoryHint, p.IdempotencyKey, p.ErrorMessage, p.FailedStep,
                p.CancelRequested, p.ScheduledAt, p.StartedAt, p.CompletedAt, p.LastHeartbeatAt, p.NextAttemptAt, p.CreatedAt, p.UpdatedAt,
                isTerminal = ProductionWorkflow.IsTerminal(p.Status)
            },
            steps,
            research = research is null ? null : ResearchesController.ToResearchView(research, sources),
            script = script is null ? null : new
            {
                script.Id, script.Title, script.Hook, script.Narration, script.Description, hashtags = RequestHelpers.ParseTags(script.HashtagsJson),
                script.EstimatedDurationSeconds, status = script.Status.ToString(), script.CurrentVersion, script.LlmProvider, script.Model, script.IsDemo, script.UpdatedAt,
                scenes = scenes.Select(s => new
                {
                    s.Id, s.Number, s.NarrationExcerpt, s.DurationSeconds, s.StartSeconds, s.EndSeconds, s.VisualDescription, s.ImagePrompt,
                    s.CameraMovement, s.Transition, status = s.Status.ToString(), s.ImageAssetId, s.NarrationAssetId,
                    image = SceneAsset(s.ImageAssetId), narration = SceneAsset(s.NarrationAssetId)
                })
            },
            video = video is null ? null : new
            {
                video.Id, video.Code, video.Title, video.Description, video.Category, video.FileName, video.FileSizeBytes, video.DurationSeconds,
                video.Width, video.Height, video.Fps, qualityStatus = video.QualityStatus.ToString(),
                video.QualityScore, qualityReport = JsonText.ParseOrDefault<QualityReport>(video.QualityReportJson, null) ?? ParseQuality(video.QualityReportJson),
                video.IsDemo, video.Version, video.CreatedAt,
                streamUrl = $"/api/videos/{video.Id}/stream", downloadUrl = $"/api/videos/{video.Id}/download"
            },
            publications = publications.Select(pub => PublicationView(pub, attempts.Where(a => a.PublicationId == pub.Id).Take(10))),
            executions = executions.Select(e => new
            {
                e.Id, agentId = e.AgentId, agentName = agentNames.TryGetValue(e.AgentId, out var n) ? n : "Agente", status = e.Status.ToString(),
                e.InputSummary, e.OutputSummary, e.ErrorMessage, e.TokensIn, e.TokensOut, e.CostUsd, e.Attempt, e.StartedAt, e.FinishedAt, e.DurationMs
            }),
            costs = new
            {
                totalUsd = costs.Sum(c => c.AmountUsd),
                realUsd = costs.Where(c => !c.IsDemo).Sum(c => c.AmountUsd),
                demoUsd = costs.Where(c => c.IsDemo).Sum(c => c.AmountUsd),
                items = costs.Select(c => new { c.Id, category = c.Category.ToString(), c.Provider, c.Model, c.Description, c.Quantity, c.Unit, c.AmountUsd, c.IsDemo, c.CreatedAt })
            },
            logs = logs.Select(l => new { l.Id, l.Timestamp, l.Level, l.Category, l.Message, l.CorrelationId })
        });
    }

    [HttpPost]
    public async Task<IActionResult> Start([FromBody] StartProductionRequest request, CancellationToken ct)
    {
        var now = _clock.UtcNow;
        var idempotencyKey = request.IdempotencyKey.Optional(160);
        if (idempotencyKey is not null)
        {
            var existing = await _db.Productions.AsNoTracking().FirstOrDefaultAsync(p => p.IdempotencyKey == idempotencyKey, ct);
            if (existing is not null)
            {
                return Ok(new
                {
                    deduplicated = true,
                    production = new
                    {
                        existing.Id, existing.ReferenceCode, status = existing.Status.ToString(), statusLabel = existing.Status.PtBr(), existing.IsDemo,
                        existing.Progress, existing.ChannelId, existing.TopicHint, existing.ScheduledAt, existing.CreatedAt
                    }
                });
            }
        }

        var channel = request.ChannelId is Guid cid
            ? await _db.Channels.FirstOrDefaultAsync(c => c.Id == cid, ct) ?? throw new ValidationException("Canal informado não existe.")
            : await _db.Channels.OrderBy(c => c.CreatedAt).FirstOrDefaultAsync(ct) ?? throw new ValidationException("Nenhum canal cadastrado. Crie um canal antes de iniciar produções.");
        if (!channel.IsActive) throw new ValidationException($"O canal '{channel.Name}' está inativo.");

        var isDemo = request.IsDemo ?? false;
        if (isDemo)
        {
            if (!await _settings.GetBoolAsync(SettingKeys.DemoModeEnabled, ct))
                throw new ConflictException("O modo demonstração está desativado nas configurações.");
        }
        else
        {
            await _budget.EnsureCanStartRealProductionAsync(ct);
        }

        var scheduledAt = request.ScheduledAt is DateTime s && s.ToUniversalTime() > now.AddSeconds(30) ? DateTime.SpecifyKind(s.ToUniversalTime(), DateTimeKind.Utc) : (DateTime?)null;
        var maxRetries = Math.Clamp(await _settings.GetIntAsync(SettingKeys.DefaultMaxRetries, ct), 0, 10);

        string reference;
        do { reference = $"PRD-{now:yyyyMMdd}-{Guid.NewGuid().ToString("N")[..4].ToUpperInvariant()}"; }
        while (await _db.Productions.AnyAsync(p => p.ReferenceCode == reference, ct));

        var production = new Production
        {
            ReferenceCode = reference,
            ChannelId = channel.Id,
            IsDemo = isDemo,
            TopicHint = request.TopicHint.Optional(300),
            CategoryHint = request.CategoryHint,
            IdempotencyKey = idempotencyKey,
            MaxRetries = maxRetries,
            Status = ProductionStatus.Pending,
            ScheduledAt = scheduledAt,
            CreatedAt = now,
            UpdatedAt = now
        };
        _db.Productions.Add(production);
        _db.SystemLogs.Add(new SystemLog
        {
            Timestamp = now,
            Level = "Information",
            Category = "Pipeline",
            Message = $"[{production.ReferenceCode}] Produção {(isDemo ? "DEMO (simulada, sem custo)" : "real")} enfileirada no canal \"{channel.Name}\"{(scheduledAt is not null ? $" para {scheduledAt:yyyy-MM-dd HH:mm} UTC" : string.Empty)}.",
            ProductionId = production.Id,
            CorrelationId = production.ReferenceCode
        });
        await _db.SaveChangesAsync(ct);

        return CreatedAtAction(nameof(Get), new { id = production.Id }, new
        {
            production = new
            {
                production.Id, production.ReferenceCode, status = production.Status.ToString(), statusLabel = production.Status.PtBr(), production.IsDemo,
                production.Progress, production.ChannelId, channelName = channel.Name, production.TopicHint, production.ScheduledAt, production.CreatedAt
            }
        });
    }

    [HttpPost("{id:guid}/cancel")]
    public async Task<IActionResult> Cancel(Guid id, CancellationToken ct)
    {
        var production = await _db.Productions.FirstOrDefaultAsync(p => p.Id == id, ct) ?? throw new NotFoundException("Produção não encontrada.");
        if (production.Status is ProductionStatus.Published or ProductionStatus.Failed)
            throw new ConflictException($"A produção já foi finalizada ({production.Status.PtBr()}) e não pode ser cancelada.");
        if (production.Status == ProductionStatus.Cancelled)
            return Ok(new { message = "Produção já está cancelada.", status = "Cancelled" });

        var now = _clock.UtcNow;
        if (production.Status is ProductionStatus.Pending or ProductionStatus.ReadyToPublish)
        {
            production.Cancel(now);
            _db.SystemLogs.Add(new SystemLog { Timestamp = now, Level = "Information", Category = "Pipeline", Message = $"[{production.ReferenceCode}] Produção cancelada a pedido do operador.", ProductionId = production.Id, CorrelationId = production.ReferenceCode });
            await _db.SaveChangesAsync(ct);
            await _publishing.CancelPendingAsync(production.Id, ct);
            return Ok(new { message = "Produção cancelada.", status = "Cancelled" });
        }

        production.CancelRequested = true;
        production.UpdatedAt = now;
        _db.SystemLogs.Add(new SystemLog { Timestamp = now, Level = "Warning", Category = "Pipeline", Message = $"[{production.ReferenceCode}] Cancelamento solicitado pelo operador; aguardando a etapa atual ser interrompida.", ProductionId = production.Id, CorrelationId = production.ReferenceCode });
        await _db.SaveChangesAsync(ct);
        return Ok(new { message = "Cancelamento solicitado. A produção será interrompida na próxima verificação (alguns segundos).", status = production.Status.ToString(), cancelRequested = true });
    }

    [HttpPost("{id:guid}/retry")]
    public async Task<IActionResult> Retry(Guid id, CancellationToken ct)
    {
        var production = await _db.Productions.FirstOrDefaultAsync(p => p.Id == id, ct) ?? throw new NotFoundException("Produção não encontrada.");
        if (production.Status != ProductionStatus.Failed)
            throw new ConflictException("Somente produções que falharam podem ser reenfileiradas.");
        if (production.IsDemo)
        {
            if (!await _settings.GetBoolAsync(SettingKeys.DemoModeEnabled, ct)) throw new ConflictException("O modo demonstração está desativado nas configurações.");
        }
        else
        {
            await _budget.EnsureCanStartRealProductionAsync(ct);
        }

        var now = _clock.UtcNow;
        if (!production.TryRetry(now))
        {
            // Retentativa manual explícita do operador: renova o orçamento de tentativas automáticas.
            var extra = Math.Clamp(await _settings.GetIntAsync(SettingKeys.DefaultMaxRetries, ct), 1, 10);
            production.MaxRetries = production.RetryCount + extra;
            if (!production.TryRetry(now)) throw new ConflictException("Não foi possível reenfileirar a produção.");
        }
        production.NextAttemptAt = now;
        _db.SystemLogs.Add(new SystemLog { Timestamp = now, Level = "Information", Category = "Pipeline", Message = $"[{production.ReferenceCode}] Produção reenfileirada manualmente pelo operador (tentativa {production.RetryCount}/{production.MaxRetries}).", ProductionId = production.Id, CorrelationId = production.ReferenceCode });
        await _db.SaveChangesAsync(ct);
        return Ok(new { message = "Produção reenfileirada.", status = production.Status.ToString(), statusLabel = production.Status.PtBr(), production.RetryCount, production.MaxRetries });
    }

    [HttpPost("{id:guid}/publish")]
    public async Task<IActionResult> Publish(Guid id, [FromBody] PublishProductionRequest? request, CancellationToken ct)
    {
        var production = await _db.Productions.FirstOrDefaultAsync(p => p.Id == id, ct) ?? throw new NotFoundException("Produção não encontrada.");
        if (production.Status == ProductionStatus.Published) throw new ConflictException("A produção já foi publicada.");
        if (production.Status != ProductionStatus.ReadyToPublish) throw new ConflictException($"A produção precisa estar 'Pronta para publicar' para publicação manual (status atual: {production.Status.PtBr()}).");
        var channel = await _db.Channels.FirstOrDefaultAsync(c => c.Id == production.ChannelId, ct) ?? throw new NotFoundException("Canal não encontrado.");
        var video = await _db.Videos.FirstOrDefaultAsync(v => v.ProductionId == id, ct) ?? throw new ContentPolicyException("Vídeo da produção não encontrado.");
        if (video.QualityStatus != VideoQualityStatus.Passed) throw new ContentPolicyException("Publicação bloqueada: o vídeo não foi aprovado no controle de qualidade.");

        var now = _clock.UtcNow;
        var plan = await _publishing.PreparePublicationsAsync(production, channel, video, ct, bypassAutoPublish: true);
        if (plan.PublicationIds.Count == 0)
            throw new ConflictException($"Nenhuma publicação pendente pôde ser criada: {plan.Message}. Para publicações que falharam, use 'Tentar novamente' na publicação; para produção real, conecte uma conta de plataforma ao canal.");

        var scheduledAt = request?.ScheduledAt is DateTime s && s.ToUniversalTime() > now.AddSeconds(30) ? DateTime.SpecifyKind(s.ToUniversalTime(), DateTimeKind.Utc) : (DateTime?)null;
        if (scheduledAt is not null)
        {
            var pubs = await _db.Publications.Where(p => plan.PublicationIds.Contains(p.Id)).ToListAsync(ct);
            foreach (var pub in pubs) { pub.Status = PublicationStatus.Scheduled; pub.ScheduledAt = scheduledAt; pub.UpdatedAt = now; }
        }
        production.Transition(ProductionStatus.Publishing, now);
        _db.SystemLogs.Add(new SystemLog
        {
            Timestamp = now, Level = "Information", Category = "Publisher",
            Message = $"[{production.ReferenceCode}] Publicação manual {(scheduledAt is not null ? $"agendada para {scheduledAt:yyyy-MM-dd HH:mm} UTC" : "iniciada")}: {plan.Message}.",
            ProductionId = production.Id, CorrelationId = production.ReferenceCode
        });
        await _db.SaveChangesAsync(ct);
        return Ok(new
        {
            message = scheduledAt is not null ? $"Publicações agendadas para {scheduledAt:yyyy-MM-dd HH:mm} UTC." : "Publicação enfileirada. O worker de publicação processará em instantes.",
            productionStatus = production.Status.ToString(), statusLabel = production.Status.PtBr(), publicationIds = plan.PublicationIds, scheduledAt
        });
    }

    public static object PublicationView(Publication pub, IEnumerable<PublicationAttempt>? attempts = null) => new
    {
        pub.Id, pub.VideoId, pub.ChannelId, pub.PlatformAccountId, platform = pub.Platform.ToString(), platformLabel = pub.Platform.PtBr(),
        status = pub.Status.ToString(), statusLabel = PublicationStatusLabel(pub.Status), pub.ScheduledAt, pub.PublishedAt, pub.ExternalId, pub.ExternalUrl,
        pub.Title, pub.Description, pub.ErrorMessage, pub.Attempts, pub.MaxAttempts, pub.NextRetryAt, pub.IdempotencyKey, pub.IsDemo, pub.CreatedAt, pub.UpdatedAt,
        attemptLogs = (attempts ?? []).Select(a => new { a.Id, a.Attempt, a.Status, a.HttpStatus, a.RequestSummary, a.ResponseSummary, a.Error, a.CreatedAt })
    };

    public static string PublicationStatusLabel(PublicationStatus status) => status switch
    {
        PublicationStatus.Pending => "Pendente",
        PublicationStatus.Scheduled => "Agendada",
        PublicationStatus.Uploading => "Enviando",
        PublicationStatus.Processing => "Processando",
        PublicationStatus.Published => "Publicada",
        PublicationStatus.Failed => "Falhou",
        PublicationStatus.Cancelled => "Cancelada",
        _ => status.ToString()
    };

    private static string StepState(Production p, ProductionStatus step)
    {
        if (p.Status == ProductionStatus.Failed) return p.FailedStep == step.ToString() ? "failed" : "pending";
        if (p.Status == ProductionStatus.Cancelled) return p.PreviousStatus == step ? "cancelled" : "pending";
        if (p.Status == step) return "current";
        if (ProductionWorkflow.IsTerminal(p.Status)) return "done";
        return ProductionWorkflow.ProgressFor(p.Status) > ProductionWorkflow.ProgressFor(step) ? "done" : "pending";
    }

    private static QualityReport? ParseQuality(string json)
    {
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != System.Text.Json.JsonValueKind.Object) return null;
            return System.Text.Json.JsonSerializer.Deserialize<QualityReport>(json, new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web) { PropertyNameCaseInsensitive = true, Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() } });
        }
        catch { return null; }
    }
}
