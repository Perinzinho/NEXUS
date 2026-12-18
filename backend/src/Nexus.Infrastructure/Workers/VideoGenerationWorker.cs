using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.DependencyInjection;
using Nexus.Application.Agents;
using Nexus.Application.Abstractions;
using Nexus.Infrastructure.Persistence;
using Nexus.Application.Common;
using Nexus.Domain;
using Nexus.Domain.Entities;
using System.Text.Json;

namespace Nexus.Infrastructure.Workers;

/// <summary>
/// Worker de processamento assíncrono do NEXUS Video Engine.
/// Processa tarefas de geração de vídeo (cenas) com fallback automático,
/// respeitando cancelamento, retry e limites de concorrência.
/// </summary>
public sealed class VideoGenerationWorker : BackgroundService
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<VideoGenerationWorker> _logger;
    private readonly int _maxConcurrency;

    public VideoGenerationWorker(IServiceScopeFactory scopeFactory, ILogger<VideoGenerationWorker> logger)
    {
        _scopeFactory = scopeFactory;
        _logger = logger;
        _maxConcurrency = Math.Max(1, Environment.GetEnvironmentVariable("WORKER_CONCURRENCY") is var v && int.TryParse(v, out var c) ? c : 1);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _logger.LogInformation("VideoGenerationWorker iniciado (concorrência {Concurrency}).", _maxConcurrency);

        // Canal simples de tarefas: escaneia o banco periodicamente por tarefas pendentes.
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                using var scope = _scopeFactory.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<NexusDbContext>();
                var clock = scope.ServiceProvider.GetRequiredService<IClock>();
                var now = clock.UtcNow;

                var pendingTasks = await db.VideoGenerationTasks
                    .Include(t => t.VideoScene)
                    .ThenInclude(s => s!.VideoProduction)
                    .Where(t => t.Status == VideoGenerationStatus.Pending && (t.NextRetryAt == null || t.NextRetryAt <= now))
                    .Take(_maxConcurrency)
                    .ToListAsync(stoppingToken);

                foreach (var task in pendingTasks)
                {
                    if (stoppingToken.IsCancellationRequested) break;
                    _ = ProcessTaskAsync(scope, task, stoppingToken);
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Erro no ciclo do VideoGenerationWorker.");
            }

            await Task.Delay(TimeSpan.FromSeconds(Environment.GetEnvironmentVariable("WORKER_POLL_MS") is var pms && int.TryParse(pms, out var ms) ? ms : 5000), stoppingToken);
        }
    }

    private async Task ProcessTaskAsync(IServiceScope scope, VideoGenerationTask task, CancellationToken ct)
    {
        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        try
        {
            var scene = task.VideoScene;
            if (scene is null || scene.VideoProduction is null)
            {
                task.Status = VideoGenerationStatus.Failed;
                task.ErrorMessage = "Cena ou produção não encontrada.";
                task.ErrorType = GenerationErrorType.Processing;
                task.UpdatedAt = scope.ServiceProvider.GetRequiredService<IClock>().UtcNow;
                await scope.ServiceProvider.GetRequiredService<NexusDbContext>().SaveChangesAsync(ct);
                return;
            }

            // Busca a duração estimada da cena
            var durationSeconds = (int)Math.Max(1, scene.EstimatedDurationSeconds);

            var agent = scope.ServiceProvider.GetRequiredService<VideoGenerationAgent>();
            var result = await agent.GenerateSceneAsync(
                task.VideoProductionId,
                task.VideoSceneId!.Value,
                task.TaskType,
                scene.VisualStyle,
                durationSeconds,
                1080,
                1920,
                task.MaxAttempts,
                task.IsDemo,
                linkedCts.Token);

            task.Status = result.Success ? VideoGenerationStatus.Completed : VideoGenerationStatus.Failed;
            task.ErrorMessage = result.Error;
            task.ErrorType = result.ErrorType;
            task.CostUsd = result.CostUsd;
            task.CompletedAt = scope.ServiceProvider.GetRequiredService<IClock>().UtcNow;
            task.UpdatedAt = task.CompletedAt.Value;
            task.ResultFileRelativePath = result.FileRelativePath;

            if (result.Success)
            {
                scene.Status = VideoGenerationStatus.Completed;
                scene.UsedProvider = result.ProviderName;
                scene.UsedModel = result.ModelId;
                scene.ResultFileRelativePath = result.FileRelativePath;
                scene.CostUsd = result.CostUsd;
                scene.UpdatedAt = task.CompletedAt.Value;
            }
            else
            {
                scene.Status = VideoGenerationStatus.Failed;
                scene.LastError = result.Error;
                scene.LastErrorType = result.ErrorType;
                scene.AttemptCount = result.Attempts;
                scene.UpdatedAt = task.CompletedAt.Value;

                // Agenda próxima tentativa se ainda houver tentativas e o erro for retentável
                var canRetry = result.Attempts < task.MaxAttempts && result.ErrorType is not GenerationErrorType.Authentication and not GenerationErrorType.CreditsExhausted and not GenerationErrorType.NotConfigured;
                if (canRetry)
                {
                    task.Status = VideoGenerationStatus.Pending;
                    task.NextRetryAt = DateTime.UtcNow.AddSeconds(Math.Min(300, 10 * Math.Pow(2, result.Attempts - 1)));
                    scene.Status = VideoGenerationStatus.Pending;
                }
            }

            await scope.ServiceProvider.GetRequiredService<NexusDbContext>().SaveChangesAsync(ct);

            _logger.LogInformation("Tarefa {TaskId} ({SceneNumber}) concluída: Sucesso={Sucesso}, Provedor={Provedor}, Custo={Custo:F4} USD",
                task.Id, scene.Number, result.Success, result.ProviderName, result.CostUsd);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // Cancelamento normal
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Falha ao processar tarefa de geração {TaskId}", task.Id);
            try
            {
                task.Status = VideoGenerationStatus.Failed;
                task.ErrorMessage = ex.Message;
                task.ErrorType = GenerationErrorType.Processing;
                task.UpdatedAt = scope.ServiceProvider.GetRequiredService<IClock>().UtcNow;
                await scope.ServiceProvider.GetRequiredService<NexusDbContext>().SaveChangesAsync(ct);
            }
            catch (Exception saveEx)
            {
                _logger.LogError(saveEx, "Falha ao salvar erro da tarefa {TaskId}", task.Id);
            }
        }
    }
}
