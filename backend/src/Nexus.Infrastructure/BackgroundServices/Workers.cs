using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Nexus.Application.Abstractions;
using Nexus.Application.Common;
using Nexus.Application.Services;
using Nexus.Domain;
using Nexus.Domain.Entities;
using Nexus.Infrastructure.Persistence;
using Nexus.Infrastructure.Providers;

namespace Nexus.Infrastructure.Workers;

/// <summary>Cálculo puro da próxima execução de uma agenda (testável).</summary>
public static class ScheduleCalculator
{
    public static DateTime? NextOccurrence(Schedule schedule, DateTime utcNow, DateTime? afterUtc = null)
    {
        if (!schedule.IsActive) return null;
        TimeZoneInfo tz;
        try { tz = TimeZoneInfo.FindSystemTimeZoneById(schedule.TimeZone); }
        catch { tz = TimeZoneInfo.Utc; }

        var reference = afterUtc ?? utcNow;
        var localNow = TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(reference, DateTimeKind.Utc), tz);
        var minutes = Math.Clamp(schedule.TimeOfDayMinutes, 0, 1439);

        if (schedule.Recurrence == ScheduleRecurrence.Once)
        {
            var once = localNow.Date.AddMinutes(minutes);
            if (once <= localNow) return null;
            return TimeZoneInfo.ConvertTimeToUtc(DateTime.SpecifyKind(once, DateTimeKind.Unspecified), tz);
        }

        var date = localNow.Date;
        for (var i = 0; i < 60; i++)
        {
            if (schedule.Recurrence == ScheduleRecurrence.Weekly && schedule.DayOfWeek.HasValue && (int)date.DayOfWeek != Math.Clamp(schedule.DayOfWeek.Value, 0, 6))
            {
                date = date.AddDays(1);
                continue;
            }
            var candidateLocal = date.AddMinutes(minutes);
            if (candidateLocal > localNow)
            {
                try { return TimeZoneInfo.ConvertTimeToUtc(DateTime.SpecifyKind(candidateLocal, DateTimeKind.Unspecified), tz); }
                catch (ArgumentException) { return candidateLocal; } // horário inexistente no DST
            }
            date = date.AddDays(1);
        }
        return null;
    }
}

internal static class WorkerHelpers
{
    public static bool WorkersEnabled(ProviderEnvironment env) => env.GetBool("WORKERS_ENABLED", true);

    public static int WorkerConcurrency(ProviderEnvironment env) => Math.Clamp((int)env.GetDecimal("WORKER_CONCURRENCY", 1), 1, 8);

    public static int WorkerPollMs(ProviderEnvironment env) => Math.Clamp((int)env.GetDecimal("WORKER_POLL_MS", 2000), 250, 60000);

    public static string NewReferenceCode(string prefix, DateTime now) => $"{prefix}-{now:yyyyMMdd}-{Guid.NewGuid().ToString("N")[..4].ToUpperInvariant()}";
}

/// <summary>
/// Worker de produção: reivindica produções pendentes de forma atômica (FOR UPDATE SKIP LOCKED),
/// executa o pipeline com cancelamento cooperativo e recupera produções interrompidas por queda.
/// </summary>
public sealed class ProductionWorker : BackgroundService
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ProviderEnvironment _env;
    private readonly ILogger<ProductionWorker> _logger;

    public ProductionWorker(IServiceScopeFactory scopeFactory, ProviderEnvironment env, ILogger<ProductionWorker> logger)
    {
        _scopeFactory = scopeFactory;
        _env = env;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!WorkerHelpers.WorkersEnabled(_env)) { _logger.LogInformation("Workers desativados (WORKERS_ENABLED=false)."); return; }
        await Task.Delay(TimeSpan.FromSeconds(2), stoppingToken);
        try { await RecoverInterruptedAsync(stoppingToken); }
        catch (Exception ex) when (ex is not OperationCanceledException) { _logger.LogWarning(ex, "Falha na recuperação de produções interrompidas."); }

        var concurrency = WorkerHelpers.WorkerConcurrency(_env);
        var poll = WorkerHelpers.WorkerPollMs(_env);
        var loops = Enumerable.Range(0, concurrency).Select(i => RunLoopAsync(i, poll, stoppingToken)).ToArray();
        await Task.WhenAll(loops);
    }

    private async Task RunLoopAsync(int slot, int pollMs, CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var claimed = await TryClaimAsync(stoppingToken);
                if (claimed == Guid.Empty) { await Task.Delay(pollMs, stoppingToken); continue; }
                await ProcessAsync(claimed, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Erro no worker de produção (slot {Slot}).", slot);
                try { await Task.Delay(3000, stoppingToken); } catch (OperationCanceledException) { break; }
            }
        }
    }

    private async Task RecoverInterruptedAsync(CancellationToken ct)
    {
        using var scope = _scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<NexusDbContext>();
        var clock = scope.ServiceProvider.GetRequiredService<IClock>();
        var now = clock.UtcNow;
        var interrupted = await db.Productions.Where(p => p.Status == ProductionStatus.Researching || p.Status == ProductionStatus.ScriptGeneration || p.Status == ProductionStatus.Storyboarding
            || p.Status == ProductionStatus.AudioGeneration || p.Status == ProductionStatus.VisualGeneration || p.Status == ProductionStatus.Rendering
            || p.Status == ProductionStatus.QualityCheck || p.Status == ProductionStatus.Publishing).ToListAsync(ct);
        foreach (var production in interrupted)
        {
            if (production.CancelRequested) { production.Cancel(now); continue; }
            if (production.RetryCount < production.MaxRetries + 2)
            {
                production.RecoverToQueue(now);
                db.SystemLogs.Add(new SystemLog { Timestamp = now, Level = "Warning", Category = "Recovery", Message = $"[{production.ReferenceCode}] Produção interrompida por queda/reinício devolvida à fila (tentativa {production.RetryCount}).", ProductionId = production.Id, CorrelationId = production.ReferenceCode });
            }
            else production.Fail(production.Status.ToString(), "Produção interrompida repetidas vezes; requer intervenção manual.", now);
        }
        if (interrupted.Count > 0)
        {
            await db.SaveChangesAsync(ct);
            _logger.LogWarning("{Count} produção(ões) recuperada(s) após interrupção.", interrupted.Count);
        }
    }

    private async Task<Guid> TryClaimAsync(CancellationToken ct)
    {
        using var scope = _scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<NexusDbContext>();
        var settings = scope.ServiceProvider.GetRequiredService<SettingsService>();
        var budget = scope.ServiceProvider.GetRequiredService<BudgetService>();

        // Pausa manual bloqueia tudo; orçamento/limites bloqueiam apenas produções reais.
        if (await settings.GetBoolAsync(SettingKeys.Paused, ct))
        {
            var auto = await settings.GetBoolAsync(SettingKeys.PauseIsAuto, ct);
            if (!auto) return Guid.Empty;
            await budget.EvaluateAutoPausesAsync(ct);
            if (await settings.GetBoolAsync(SettingKeys.Paused, ct)) return Guid.Empty;
        }
        var status = await budget.GetStatusAsync(ct);
        var allowReal = status.CanStartRealProduction;
        var allowDemo = await settings.GetBoolAsync(SettingKeys.DemoModeEnabled, ct);

        var pending = (int)ProductionStatus.Pending;
        var researching = (int)ProductionStatus.Researching;
        var progress = ProductionWorkflow.ProgressFor(ProductionStatus.Researching);
        // Reivindicação atômica: uma única instância consegue atualizar a linha (SKIP LOCKED evita contenção).
        var sql = $@"
UPDATE productions SET status = {researching}, progress = GREATEST(progress, {progress}), previous_status = {pending},
    started_at = COALESCE(started_at, NOW()), last_heartbeat_at = NOW(), updated_at = NOW()
WHERE id = (
    SELECT id FROM productions
    WHERE status = {pending} AND cancel_requested = false
      AND (scheduled_at IS NULL OR scheduled_at <= NOW())
      AND (next_attempt_at IS NULL OR next_attempt_at <= NOW())
      AND (is_demo = false OR {(allowDemo ? "true" : "false")})
      AND (is_demo = true OR {(allowReal ? "true" : "false")})
    ORDER BY created_at
    LIMIT 1
    FOR UPDATE SKIP LOCKED
) RETURNING id";
        var ids = await db.Database.SqlQueryRaw<Guid>(sql).ToListAsync(ct);
        return ids.Count > 0 ? ids[0] : Guid.Empty;
    }

    private async Task ProcessAsync(Guid productionId, CancellationToken stoppingToken)
    {
        using var scope = _scopeFactory.CreateScope();
        var pipeline = scope.ServiceProvider.GetRequiredService<ProductionPipeline>();
        var db = scope.ServiceProvider.GetRequiredService<NexusDbContext>();
        var budget = scope.ServiceProvider.GetRequiredService<BudgetService>();
        var logger = scope.ServiceProvider.GetRequiredService<ILoggerFactory>().CreateLogger("ProductionWorker.Job");

        using var jobCts = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
        // Cancelamento cooperativo: consulta periodicamente se o operador pediu cancelamento.
        var pollTask = Task.Run(async () =>
        {
            while (!jobCts.IsCancellationRequested)
            {
                try
                {
                    await Task.Delay(1500, jobCts.Token);
                    // Escopo próprio: o DbContext do pipeline não é thread-safe e está em uso pela execução principal.
                    using var pollScope = _scopeFactory.CreateScope();
                    var pollDb = pollScope.ServiceProvider.GetRequiredService<NexusDbContext>();
                    var cancel = await pollDb.Productions.AsNoTracking().Where(p => p.Id == productionId).Select(p => p.CancelRequested).FirstOrDefaultAsync(jobCts.Token);
                    if (cancel) { jobCts.Cancel(); break; }
                }
                catch (OperationCanceledException) { break; }
                catch { /* ignora falha transitória do monitor */ }
            }
        });

        try
        {
            var result = await pipeline.RunAsync(productionId, jobCts.Token);
            logger.LogInformation("Produção {Id}: resultado {Outcome} ({Status}) {Message}", productionId, result.Outcome, result.Status, result.Message);
            if (result.Outcome == ProductionRunOutcome.Finished)
            {
                var isDemo = await db.Productions.AsNoTracking().Where(p => p.Id == productionId).Select(p => p.IsDemo).FirstOrDefaultAsync(CancellationToken.None);
                if (!isDemo) await budget.ResetConsecutiveFailuresAsync(CancellationToken.None);
            }
        }
        catch (OperationCanceledException)
        {
            db.ClearChangeTracker();
            var production = await db.Productions.FirstOrDefaultAsync(p => p.Id == productionId, CancellationToken.None);
            if (production is not null && !ProductionWorkflow.IsTerminal(production.Status))
            {
                var now = DateTime.UtcNow;
                if (production.CancelRequested)
                {
                    production.Cancel(now);
                    db.SystemLogs.Add(new SystemLog { Timestamp = now, Level = "Information", Category = "Pipeline", Message = $"[{production.ReferenceCode}] Produção cancelada durante a execução.", ProductionId = production.Id, CorrelationId = production.ReferenceCode });
                }
                else
                {
                    production.RecoverToQueue(now);
                    db.SystemLogs.Add(new SystemLog { Timestamp = now, Level = "Warning", Category = "Recovery", Message = $"[{production.ReferenceCode}] Execução interrompida pelo encerramento do servidor; produção devolvida à fila.", ProductionId = production.Id, CorrelationId = production.ReferenceCode });
                }
                await db.SaveChangesAsync(CancellationToken.None);
            }
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Erro inesperado ao processar a produção {Id}", productionId);
        }
        finally
        {
            jobCts.Cancel();
            try { await pollTask; } catch { /* ignore */ }
        }
    }
}

/// <summary>Worker de publicação: processa publicações pendentes/agendadas com retentativa e backoff.</summary>
public sealed class PublicationWorker : BackgroundService
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ProviderEnvironment _env;
    private readonly ILogger<PublicationWorker> _logger;

    public PublicationWorker(IServiceScopeFactory scopeFactory, ProviderEnvironment env, ILogger<PublicationWorker> logger)
    {
        _scopeFactory = scopeFactory;
        _env = env;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!WorkerHelpers.WorkersEnabled(_env)) return;
        var poll = Math.Max(WorkerHelpers.WorkerPollMs(_env) * 2, 4000);
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                using var scope = _scopeFactory.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<NexusDbContext>();
                var settings = scope.ServiceProvider.GetRequiredService<SettingsService>();
                var publishing = scope.ServiceProvider.GetRequiredService<PublishingService>();
                var clock = scope.ServiceProvider.GetRequiredService<IClock>();
                var now = clock.UtcNow;

                if (await settings.GetBoolAsync(SettingKeys.Paused, stoppingToken))
                {
                    // Pausa administrativa: publicações agendadas aguardam; publicações imediatas já pendentes também.
                    await Task.Delay(poll, stoppingToken);
                    continue;
                }

                // Publicações travadas em Uploading por mais de 10 minutos voltam para a fila.
                var stale = await db.Publications.Where(p => p.Status == PublicationStatus.Uploading && p.UpdatedAt < now.AddMinutes(-10)).ToListAsync(stoppingToken);
                foreach (var p in stale) { p.Status = PublicationStatus.Pending; p.UpdatedAt = now; }
                if (stale.Count > 0) await db.SaveChangesAsync(stoppingToken);

                var due = await db.Publications.AsNoTracking()
                    .Where(p => (p.Status == PublicationStatus.Pending || (p.Status == PublicationStatus.Scheduled && p.ScheduledAt != null && p.ScheduledAt <= now))
                                && (p.NextRetryAt == null || p.NextRetryAt <= now))
                    .Where(p => p.Status != PublicationStatus.Pending || p.ScheduledAt == null || p.ScheduledAt <= now)
                    .OrderBy(p => p.CreatedAt).Select(p => new { p.Id, p.VideoId }).Take(5).ToListAsync(stoppingToken);

                foreach (var item in due)
                {
                    if (stoppingToken.IsCancellationRequested) break;
                    // Publicações agendadas para o futuro não são processadas.
                    var stillDue = await db.Publications.AsNoTracking().AnyAsync(p => p.Id == item.Id && (p.ScheduledAt == null || p.ScheduledAt <= now) && (p.Status == PublicationStatus.Pending || p.Status == PublicationStatus.Scheduled), stoppingToken);
                    if (!stillDue) continue;
                    await publishing.PublishByIdAsync(item.Id, stoppingToken);
                    var video = await db.Videos.AsNoTracking().Where(v => v.Id == item.VideoId).Select(v => new { v.ProductionId }).FirstOrDefaultAsync(stoppingToken);
                    if (video is not null) await publishing.RefreshProductionPublishingStateAsync(video.ProductionId, stoppingToken);
                }
                await Task.Delay(due.Count > 0 ? 1000 : poll, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Erro no worker de publicação.");
                try { await Task.Delay(5000, stoppingToken); } catch (OperationCanceledException) { break; }
            }
        }
    }
}

/// <summary>Worker de analytics: coleta métricas reais periodicamente e gera recomendações.</summary>
public sealed class AnalyticsWorker : BackgroundService
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ProviderEnvironment _env;
    private readonly ILogger<AnalyticsWorker> _logger;

    public AnalyticsWorker(IServiceScopeFactory scopeFactory, ProviderEnvironment env, ILogger<AnalyticsWorker> logger)
    {
        _scopeFactory = scopeFactory;
        _env = env;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!WorkerHelpers.WorkersEnabled(_env) || !_env.GetBool("ANALYTICS_WORKER_ENABLED", true)) return;
        var intervalMinutes = Math.Clamp((int)_env.GetDecimal("ANALYTICS_INTERVAL_MINUTES", 180), 5, 1440);
        await Task.Delay(TimeSpan.FromSeconds(20), stoppingToken);
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                using var scope = _scopeFactory.CreateScope();
                var analytics = scope.ServiceProvider.GetRequiredService<AnalyticsService>();
                var summary = await analytics.CollectAsync(stoppingToken);
                _logger.LogInformation("Analytics: {Message}", summary.Message);
                if (summary.PublicationsChecked > 0)
                {
                    var llm = scope.ServiceProvider.GetRequiredService<ILlmRouter>().ResolveOptional(null);
                    await analytics.GenerateRecommendationsAsync(includeLlm: llm is not null, stoppingToken);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Falha na coleta periódica de métricas.");
            }
            try { await Task.Delay(TimeSpan.FromMinutes(intervalMinutes), stoppingToken); } catch (OperationCanceledException) { break; }
        }
    }
}

/// <summary>Worker de agenda: cria produções nos horários programados e dispara publicações agendadas.</summary>
public sealed class SchedulerWorker : BackgroundService
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ProviderEnvironment _env;
    private readonly ILogger<SchedulerWorker> _logger;

    public SchedulerWorker(IServiceScopeFactory scopeFactory, ProviderEnvironment env, ILogger<SchedulerWorker> logger)
    {
        _scopeFactory = scopeFactory;
        _env = env;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!WorkerHelpers.WorkersEnabled(_env)) return;
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                using var scope = _scopeFactory.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<NexusDbContext>();
                var clock = scope.ServiceProvider.GetRequiredService<IClock>();
                var settings = scope.ServiceProvider.GetRequiredService<SettingsService>();
                var budget = scope.ServiceProvider.GetRequiredService<BudgetService>();
                var now = clock.UtcNow;

                var due = await db.Schedules.Include(s => s.Channel).Where(s => s.IsActive && s.NextRunAt != null && s.NextRunAt <= now).ToListAsync(stoppingToken);
                foreach (var schedule in due)
                {
                    var channel = schedule.Channel;
                    if (channel is null) { schedule.IsActive = false; continue; }
                    var occurrenceKey = $"schedule:{schedule.Id:N}:{now:yyyyMMddHHmm}";
                    if (schedule.Kind == ScheduleKind.Production)
                    {
                        var already = await db.Productions.AnyAsync(p => p.IdempotencyKey == occurrenceKey, stoppingToken);
                        if (!already)
                        {
                            var paused = await settings.GetBoolAsync(SettingKeys.Paused, stoppingToken);
                            var budgetStatus = await budget.GetStatusAsync(stoppingToken);
                            if (paused || (!schedule.IsDemo && !budgetStatus.CanStartRealProduction) || !channel.IsActive)
                            {
                                db.SystemLogs.Add(new SystemLog { Timestamp = now, Level = "Warning", Category = "Scheduler", Message = $"Agenda \"{schedule.Name}\" ignorada neste horário: {(paused ? "automação pausada" : !channel.IsActive ? "canal inativo" : budgetStatus.BlockReason)}." });
                            }
                            else
                            {
                                var maxRetries = await settings.GetIntAsync(SettingKeys.DefaultMaxRetries, stoppingToken);
                                var production = new Production
                                {
                                    ReferenceCode = WorkerHelpers.NewReferenceCode("PRD", now),
                                    ChannelId = channel.Id,
                                    IsDemo = schedule.IsDemo,
                                    IdempotencyKey = occurrenceKey,
                                    MaxRetries = Math.Max(0, maxRetries),
                                    Status = ProductionStatus.Pending,
                                    ScheduledAt = now,
                                    CreatedAt = now,
                                    UpdatedAt = now
                                };
                                db.Productions.Add(production);
                                db.SystemLogs.Add(new SystemLog { Timestamp = now, Level = "Information", Category = "Scheduler", Message = $"Agenda \"{schedule.Name}\" criou a produção {production.ReferenceCode}{(schedule.IsDemo ? " (DEMO)" : "")}.", ProductionId = production.Id, CorrelationId = production.ReferenceCode });
                            }
                        }
                    }
                    schedule.LastRunAt = now;
                    schedule.NextRunAt = ScheduleCalculator.NextOccurrence(schedule, now, now.AddMinutes(1));
                    if (schedule.Recurrence == ScheduleRecurrence.Once) schedule.IsActive = false;
                    schedule.UpdatedAt = now;
                    await db.SaveChangesAsync(stoppingToken);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Falha no worker de agenda.");
            }
            try { await Task.Delay(TimeSpan.FromSeconds(20), stoppingToken); } catch (OperationCanceledException) { break; }
        }
    }
}
