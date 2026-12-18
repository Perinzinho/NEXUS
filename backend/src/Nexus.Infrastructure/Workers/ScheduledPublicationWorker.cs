using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.DependencyInjection;
using Nexus.Application.Abstractions;
using Nexus.Application.Services;
using Nexus.Domain;
using Nexus.Domain.Entities;
using Nexus.Infrastructure.Persistence;

namespace Nexus.Infrastructure.Workers;

/// <summary>
/// Worker de publicação agendada: periodicamente verifica quais publicações
/// têm ScheduledAt <= agora e status Scheduled, e dispara a publicação via PublishingService.
/// Também processa o agendamento automático baseado na frequência configurada por canal.
/// </summary>
public sealed class ScheduledPublicationWorker : BackgroundService
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<ScheduledPublicationWorker> _logger;
    private readonly TimeSpan _interval;

    public ScheduledPublicationWorker(IServiceScopeFactory scopeFactory, ILogger<ScheduledPublicationWorker> logger)
    {
        _scopeFactory = scopeFactory;
        _logger = logger;
        _interval = TimeSpan.FromSeconds(
            Environment.GetEnvironmentVariable("SCHEDULE_POLL_MS") is var v && int.TryParse(v, out var ms) ? ms : 30000);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _logger.LogInformation("ScheduledPublicationWorker iniciado (intervalo {IntervalMs}ms).", (int)_interval.TotalMilliseconds);

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                using var scope = _scopeFactory.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<NexusDbContext>();
                var publishing = scope.ServiceProvider.GetRequiredService<PublishingService>();
                var scheduling = scope.ServiceProvider.GetRequiredService<PublicationSchedulingService>();
                var clock = scope.ServiceProvider.GetRequiredService<IClock>();
                var now = clock.UtcNow;

                // 1) Processar publicações agendadas cujo horário já chegou.
                var due = await db.Publications
                    .Where(p => p.Status == PublicationStatus.Scheduled && p.ScheduledAt != null && p.ScheduledAt <= now)
                    .OrderBy(p => p.ScheduledAt)
                    .Take(20)
                    .ToListAsync(stoppingToken);

                foreach (var pub in due)
                {
                    if (stoppingToken.IsCancellationRequested) break;
                    try
                    {
                        await publishing.PublishByIdAsync(pub.Id, stoppingToken);
                    }
                    catch (Exception ex)
                    {
                        _logger.LogWarning(ex, "Falha ao publicar publicação agendada {PublicationId}", pub.Id);
                    }
                }

                // 2) Processar agendamento automático por canal (frequência 1-3 vídeos/dia).
                var channels = await db.Channels
                    .Where(c => c.AutoPublish)
                    .Select(c => c.Id)
                    .ToListAsync(stoppingToken);

                foreach (var channelId in channels)
                {
                    if (stoppingToken.IsCancellationRequested) break;
                    try
                    {
                        await scheduling.SchedulePendingVideosAsync(channelId, stoppingToken);
                    }
                    catch (Exception ex)
                    {
                        _logger.LogWarning(ex, "Falha ao agendar publicações para o canal {ChannelId}", channelId);
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Erro no ciclo do ScheduledPublicationWorker.");
            }

            await Task.Delay(_interval, stoppingToken);
        }
    }
}
