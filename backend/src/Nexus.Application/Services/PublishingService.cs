using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Nexus.Application.Abstractions;
using Nexus.Application.Common;
using Nexus.Domain;
using Nexus.Domain.Entities;

namespace Nexus.Application.Services;

public sealed record PublicationPlan(IReadOnlyList<Guid> PublicationIds, string Message);
public sealed record PublicationBatchResult(bool AllPublished, bool AnyPublished, string Message);

/// <summary>
/// Publisher Agent: cria registros de publicação idempotentes por vídeo/plataforma/conta,
/// publica somente vídeos aprovados no QC, usa tokens OAuth cifrados e mantém histórico de tentativas.
/// </summary>
public sealed class PublishingService
{
    public const int MaxBackoffSeconds = 3600;

    private readonly INexusDbContext _db;
    private readonly IPublisherRouter _router;
    private readonly ICredentialProtector _protector;
    private readonly IStorageService _storage;
    private readonly AgentRunner _runner;
    private readonly IClock _clock;
    private readonly ILogger<PublishingService> _logger;

    public PublishingService(INexusDbContext db, IPublisherRouter router, ICredentialProtector protector, IStorageService storage, AgentRunner runner, IClock clock, ILogger<PublishingService> logger)
    {
        _db = db;
        _router = router;
        _protector = protector;
        _storage = storage;
        _runner = runner;
        _clock = clock;
        _logger = logger;
    }

    public static string BuildIdempotencyKey(Guid videoId, Platform platform, Guid? accountId)
        => $"pub:{videoId:N}:{platform}:{(accountId.HasValue ? accountId.Value.ToString("N") : "demo")}";

    /// <summary>
    /// Monta a URL pública HTTPS do vídeo para a publicação no Instagram (a API exige que a plataforma baixe o arquivo).
    /// Usa PUBLIC_VIDEO_URL_TEMPLATE com {videoFile} (ou {videoId}); sem template retorna null e o publicador explica o bloqueio.
    /// </summary>
    public static string? BuildPublicVideoUrl(string? template, Video video)
    {
        if (string.IsNullOrWhiteSpace(template)) return null;
        var trimmed = template.Trim();
        var fileName = string.IsNullOrWhiteSpace(video.FileName) ? Path.GetFileName(video.RelativePath ?? string.Empty) : video.FileName!.Trim();
        if (trimmed.Contains("{videoFile}", StringComparison.Ordinal))
            return trimmed.Replace("{videoFile}", Uri.EscapeDataString(fileName ?? string.Empty), StringComparison.Ordinal);
        if (trimmed.Contains("{videoId}", StringComparison.Ordinal))
            return trimmed.Replace("{videoId}", video.Id.ToString("N"), StringComparison.Ordinal);
        if (trimmed.Contains("{relativePath}", StringComparison.Ordinal))
            return trimmed.Replace("{relativePath}", string.Join('/', (video.RelativePath ?? string.Empty).Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries).Select(Uri.EscapeDataString)), StringComparison.Ordinal);
        return trimmed.TrimEnd('/') + "/" + Uri.EscapeDataString(fileName ?? string.Empty);
    }

    public static DateTime NextBackoff(DateTime now, int attemptsDone)
    {
        var seconds = Math.Min(MaxBackoffSeconds, 30 * Math.Pow(2, Math.Min(attemptsDone, 10)));
        return now.AddSeconds(seconds);
    }

    /// <summary>Cria (de forma idempotente) as publicações pendentes de um vídeo pronto, conforme as contas conectadas do canal.</summary>
    public async Task<PublicationPlan> PreparePublicationsAsync(Production production, Channel channel, Video video, CancellationToken ct, bool bypassAutoPublish = false)
    {
        if (video.QualityStatus != VideoQualityStatus.Passed)
            throw new ContentPolicyException("Publicação bloqueada: o vídeo não foi aprovado no controle de qualidade.");

        if (!bypassAutoPublish && !channel.AutoPublish)
            return new PublicationPlan([], "Publicação automática desativada para este canal.");

        var now = _clock.UtcNow;
        var targets = new List<(Platform Platform, Guid? AccountId)>();
        if (production.IsDemo)
        {
            targets.AddRange([(Platform.YouTubeShorts, (Guid?)null), (Platform.InstagramReels, null), (Platform.TikTok, null)]);
        }
        else
        {
            var accounts = await _db.PlatformAccounts
                .Where(a => a.ChannelId == channel.Id && (a.Status == AccountStatus.Connected || a.Status == AccountStatus.NeedsReauth))
                .OrderBy(a => a.Platform).ToListAsync(ct);
            foreach (var account in accounts)
                targets.Add((account.Platform, account.Id));
        }

        if (targets.Count == 0)
            return new PublicationPlan([], "Nenhuma conta de plataforma conectada para este canal.");

        var existing = await _db.Publications.Where(p => p.VideoId == video.Id).ToListAsync(ct);
        var ids = new List<Guid>();
        foreach (var (platform, accountId) in targets)
        {
            var key = BuildIdempotencyKey(video.Id, platform, accountId);
            var publication = existing.FirstOrDefault(p => p.IdempotencyKey == key);
            if (publication is null)
            {
                publication = new Publication
                {
                    VideoId = video.Id,
                    ChannelId = channel.Id,
                    PlatformAccountId = accountId,
                    Platform = platform,
                    Status = PublicationStatus.Pending,
                    Title = video.Title,
                    Description = video.Description,
                    IdempotencyKey = key,
                    IsDemo = production.IsDemo,
                    CreatedAt = now,
                    UpdatedAt = now
                };
                _db.Publications.Add(publication);
                existing.Add(publication);
            }
            if (publication.Status is PublicationStatus.Failed or PublicationStatus.Cancelled)
                continue;
            ids.Add(publication.Id);
        }
        await _db.SaveChangesAsync(ct);
        var labels = string.Join(", ", existing.Where(p => ids.Contains(p.Id)).Select(p => p.Platform.PtBr()));
        return new PublicationPlan(ids, production.IsDemo ? $"Modo demonstração (simulado): {labels}" : labels);
    }

    /// <summary>Publica todas as publicações pendentes de um vídeo (usado pelo pipeline).</summary>
    public async Task<PublicationBatchResult> PublishAllForProductionAsync(Production production, Video video, Channel channel, CancellationToken ct)
    {
        var now = _clock.UtcNow;
        var publications = await _db.Publications.Where(p => p.VideoId == video.Id).OrderBy(p => p.Platform).ToListAsync(ct);
        var messages = new List<string>();

        foreach (var publication in publications.Where(p => p.Status is PublicationStatus.Pending or PublicationStatus.Scheduled))
        {
            if (publication.NextRetryAt is DateTime next && next > now) { messages.Add($"{publication.Platform.PtBr()}: aguardando retentativa"); continue; }
            await PublishTrackedAsync(publication, production, video, channel, ct);
        }

        var tracker = await _db.Publications.AsNoTracking().Where(p => p.VideoId == video.Id).ToListAsync(ct);
        var published = tracker.Where(p => p.Status == PublicationStatus.Published).ToList();
        var failed = tracker.Where(p => p.Status is PublicationStatus.Failed).ToList();
        var pending = tracker.Where(p => p.Status is PublicationStatus.Pending or PublicationStatus.Scheduled or PublicationStatus.Uploading or PublicationStatus.Processing).ToList();
        var all = tracker.Count > 0 && published.Count == tracker.Count;
        foreach (var p in tracker)
            messages.Add($"{p.Platform.PtBr()}: {p.Status}{(p.ExternalUrl is not null ? $" ({p.ExternalUrl})" : "")}{(!string.IsNullOrWhiteSpace(p.ErrorMessage) ? $" — {p.ErrorMessage}" : "")}");
        return new PublicationBatchResult(all, published.Count > 0, string.Join("; ", messages));
    }

    /// <summary>Publica uma publicação específica pelo id (usado pelo worker e pelo endpoint de publicação manual).</summary>
    public async Task<bool> PublishByIdAsync(Guid publicationId, CancellationToken ct)
    {
        _db.ClearChangeTracker();
        var publication = await _db.Publications.FirstOrDefaultAsync(p => p.Id == publicationId, ct);
        if (publication is null) return false;
        if (publication.Status == PublicationStatus.Published) return true;
        if (publication.Status is PublicationStatus.Cancelled) return false;
        var video = await _db.Videos.FirstOrDefaultAsync(v => v.Id == publication.VideoId, ct);
        var channel = await _db.Channels.FirstOrDefaultAsync(c => c.Id == publication.ChannelId, ct);
        var production = await _db.Productions.FirstOrDefaultAsync(p => p.Id == video!.ProductionId, ct);
        if (video is null || channel is null || production is null) return false;
        if (publication.NextRetryAt is DateTime next && next > _clock.UtcNow) return false;

        await PublishTrackedAsync(publication, production, video, channel, ct);
        await RefreshProductionPublishingStateAsync(production.Id, ct);
        return publication.Status == PublicationStatus.Published;
    }

    /// <summary>Atualiza o estado da produção conforme o conjunto de publicações (ex.: todas publicadas → Published).</summary>
    public async Task RefreshProductionPublishingStateAsync(Guid productionId, CancellationToken ct)
    {
        var production = await _db.Productions.FirstOrDefaultAsync(p => p.Id == productionId, ct);
        if (production is null) return;
        var video = await _db.Videos.AsNoTracking().FirstOrDefaultAsync(v => v.ProductionId == productionId, ct);
        if (video is null) return;
        var pubs = await _db.Publications.AsNoTracking().Where(p => p.VideoId == video.Id).ToListAsync(ct);
        if (pubs.Count == 0) return;

        if (pubs.All(p => p.Status == PublicationStatus.Published))
        {
            if (production.Status is ProductionStatus.Publishing or ProductionStatus.ReadyToPublish)
            {
                if (production.Status == ProductionStatus.ReadyToPublish) production.Transition(ProductionStatus.Publishing, _clock.UtcNow);
                production.Transition(ProductionStatus.Published, _clock.UtcNow);
                _db.SystemLogs.Add(new SystemLog
                {
                    Timestamp = _clock.UtcNow,
                    Level = "Information",
                    Category = "Publisher",
                    Message = $"[{production.ReferenceCode}] Todas as publicações foram concluídas.",
                    ProductionId = production.Id,
                    CorrelationId = production.ReferenceCode
                });
                await _db.SaveChangesAsync(ct);
            }
        }
        else if (production.Status == ProductionStatus.Publishing && pubs.All(p => p.Status is PublicationStatus.Published or PublicationStatus.Failed))
        {
            // Nem tudo publicou e não há mais tentativas: volta para "pronto para publicar" e registra o motivo.
            production.Transition(ProductionStatus.ReadyToPublish, _clock.UtcNow);
            var errors = string.Join("; ", pubs.Where(p => p.Status == PublicationStatus.Failed).Select(p => $"{p.Platform.PtBr()}: {p.ErrorMessage}"));
            _db.SystemLogs.Add(new SystemLog
            {
                Timestamp = _clock.UtcNow,
                Level = "Warning",
                Category = "Publisher",
                Message = $"[{production.ReferenceCode}] Publicação parcial: {errors}",
                ProductionId = production.Id,
                CorrelationId = production.ReferenceCode
            });
            await _db.SaveChangesAsync(ct);
        }
    }

    public async Task CancelPendingAsync(Guid productionId, CancellationToken ct)
    {
        var video = await _db.Videos.AsNoTracking().FirstOrDefaultAsync(v => v.ProductionId == productionId, ct);
        if (video is null) return;
        var pending = await _db.Publications.Where(p => p.VideoId == video.Id && (p.Status == PublicationStatus.Pending || p.Status == PublicationStatus.Scheduled)).ToListAsync(ct);
        foreach (var p in pending) { p.Status = PublicationStatus.Cancelled; p.UpdatedAt = _clock.UtcNow; }
        if (pending.Count > 0) await _db.SaveChangesAsync(ct);
    }

    private async Task PublishTrackedAsync(Publication publication, Production production, Video video, Channel channel, CancellationToken ct)
    {
        if (video.QualityStatus != VideoQualityStatus.Passed)
        {
            publication.Status = PublicationStatus.Failed;
            publication.ErrorMessage = "Publicação bloqueada: vídeo reprovado ou não aprovado no controle de qualidade.";
            publication.UpdatedAt = _clock.UtcNow;
            await _db.SaveChangesAsync(ct);
            return;
        }

        publication.Status = PublicationStatus.Uploading;
        publication.UpdatedAt = _clock.UtcNow;
        await _db.SaveChangesAsync(ct);

        var videoAbsolute = _storage.GetAbsolutePath(video.RelativePath);
        var ctx = new AgentContext { ProductionId = production.Id, ChannelId = channel.Id, IsDemo = publication.IsDemo, CorrelationId = production.ReferenceCode, Attempt = publication.Attempts + 1 };

        try
        {
            await _runner.RunAsync(AgentType.Publisher, ctx, $"{publication.Platform.PtBr()}: {publication.Title}",
                async (agent, token) =>
                {
                    publication.Attempts++;
                    var attemptNo = publication.Attempts;
                    var publisher = _router.Resolve(publication.Platform, publication.IsDemo);
                    var accessToken = string.Empty;
                    string? externalAccountId = null;
                    PlatformAccount? account = null;

                    if (!publication.IsDemo)
                    {
                        if (!publisher.IsConfigured)
                            throw new ProviderNotConfiguredException($"{publication.Platform.PtBr()} Publisher", publisher.MissingConfiguration);
                        account = publication.PlatformAccountId is Guid accountId
                            ? await _db.PlatformAccounts.FirstOrDefaultAsync(a => a.Id == accountId, token)
                            : null;
                        if (account is null)
                            throw new NexusException("Conta de plataforma não encontrada para esta publicação.", retryable: false, statusCode: 409);

                        accessToken = string.IsNullOrWhiteSpace(account.AccessTokenEncrypted) ? string.Empty : SafeUnprotect(account.AccessTokenEncrypted);
                        var now = _clock.UtcNow;
                        if ((string.IsNullOrWhiteSpace(accessToken) || (account.TokenExpiresAt is DateTime exp && exp <= now.AddMinutes(2))) && !string.IsNullOrWhiteSpace(account.RefreshTokenEncrypted))
                        {
                            var refreshToken = SafeUnprotect(account.RefreshTokenEncrypted);
                            var refreshed = await publisher.RefreshAsync(refreshToken, token);
                            if (refreshed is not null && !string.IsNullOrWhiteSpace(refreshed.AccessToken))
                            {
                                accessToken = refreshed.AccessToken;
                                account.AccessTokenEncrypted = _protector.Protect(refreshed.AccessToken);
                                account.TokenExpiresAt = refreshed.ExpiresAt;
                                if (!string.IsNullOrWhiteSpace(refreshed.RefreshToken)) account.RefreshTokenEncrypted = _protector.Protect(refreshed.RefreshToken);
                                account.Status = AccountStatus.Connected;
                                account.UpdatedAt = now;
                            }
                        }
                        if (string.IsNullOrWhiteSpace(accessToken))
                            throw new NexusException("Conta sem token de acesso válido. Reconecte a conta nas configurações.", retryable: false, statusCode: 409);
                        externalAccountId = account.ExternalAccountId;
                    }

                    var request = new PublishRequest
                    {
                        PublicationId = publication.Id,
                        Platform = publication.Platform,
                        VideoAbsolutePath = videoAbsolute,
                        Title = publication.Title,
                        Description = publication.Description,
                        AccessToken = accessToken,
                        ExternalAccountId = externalAccountId,
                        IsDemo = publication.IsDemo,
                        PublicVideoUrl = publication.IsDemo ? null : BuildPublicVideoUrl(Environment.GetEnvironmentVariable("PUBLIC_VIDEO_URL_TEMPLATE"), video)
                    };

                    PublishResult result;
                    try
                    {
                        result = await publisher.PublishAsync(request, token);
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        result = PublishResult.Fail(ex.Message, retryable: true);
                    }

                    var finished = _clock.UtcNow;
                    if (result.Success)
                    {
                        publication.Status = PublicationStatus.Published;
                        publication.PublishedAt = finished;
                        publication.ExternalId = result.ExternalId;
                        publication.ExternalUrl = result.ExternalUrl;
                        publication.ErrorMessage = null;
                        publication.NextRetryAt = null;
                        if (account is not null) { account.Status = AccountStatus.Connected; account.UpdatedAt = finished; }
                    }
                    else
                    {
                        var canRetry = result.Retryable && publication.Attempts < publication.MaxAttempts;
                        publication.Status = canRetry ? PublicationStatus.Pending : PublicationStatus.Failed;
                        publication.ErrorMessage = TextAnalysis.Truncate(result.Error ?? "Falha desconhecida na publicação.", 900);
                        publication.NextRetryAt = canRetry ? NextBackoff(finished, publication.Attempts) : null;
                    }
                    publication.UpdatedAt = finished;

                    _db.PublicationAttempts.Add(new PublicationAttempt
                    {
                        PublicationId = publication.Id,
                        Attempt = attemptNo,
                        Status = result.Success ? "Published" : (publication.Status == PublicationStatus.Pending ? "RetryScheduled" : "Failed"),
                        HttpStatus = result.HttpStatus,
                        RequestSummary = $"{(publication.IsDemo ? "[DEMO] " : "")}{publication.Platform.PtBr()} — vídeo {video.Code} ({new FileInfo(videoAbsolute).Length / 1024.0 / 1024.0:0.00} MB), título: {TextAnalysis.Truncate(publication.Title, 100)}",
                        ResponseSummary = TextAnalysis.Truncate(result.ResponseSummary, 1500),
                        Error = result.Error is null ? null : TextAnalysis.Truncate(result.Error, 1500),
                        CreatedAt = finished
                    });
                    await _db.SaveChangesAsync(CancellationToken.None);

                    return (result, new AgentRunOutput
                    {
                        OutputSummary = result.Success
                            ? $"{publication.Platform.PtBr()} publicada{(publication.IsDemo ? " (SIMULADO — modo demonstração)" : "")}: {publication.ExternalUrl ?? publication.ExternalId}"
                            : $"Falha ao publicar em {publication.Platform.PtBr()}: {publication.ErrorMessage}",
                        Provider = publisher.Name
                    });
                }, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            var now = _clock.UtcNow;
            var retryable = ex is not NexusException nexus || nexus.Retryable;
            if (ex is ProviderNotConfiguredException or AgentDisabledException) retryable = false;
            var canRetry = retryable && publication.Attempts < publication.MaxAttempts;
            publication.Status = canRetry ? PublicationStatus.Pending : PublicationStatus.Failed;
            publication.ErrorMessage = TextAnalysis.Truncate(ex.Message, 900);
            publication.NextRetryAt = canRetry ? NextBackoff(now, Math.Max(1, publication.Attempts)) : null;
            publication.UpdatedAt = now;
            _db.PublicationAttempts.Add(new PublicationAttempt
            {
                PublicationId = publication.Id,
                Attempt = publication.Attempts,
                Status = canRetry ? "RetryScheduled" : "Failed",
                RequestSummary = $"{publication.Platform.PtBr()} — vídeo {video.Code}",
                ResponseSummary = string.Empty,
                Error = TextAnalysis.Truncate(ex.Message, 1500),
                CreatedAt = now
            });
            await _db.SaveChangesAsync(CancellationToken.None);
            _logger.LogWarning(ex, "Falha ao publicar {PublicationId} em {Platform}", publication.Id, publication.Platform);
        }
    }

    private string SafeUnprotect(string encrypted)
    {
        try { return _protector.Unprotect(encrypted); }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Não foi possível decifrar um token OAuth armazenado.");
            return string.Empty;
        }
    }
}
