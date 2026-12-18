using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Nexus.Application.Abstractions;
using Nexus.Application.Common;
using Nexus.Application.Services;
using Nexus.Domain;
using Nexus.Domain.Entities;
using System.Text.Json;

namespace Nexus.Application.Agents;

/// <summary>
/// Video Generation Agent: orquestra a geração de cenas usando diferentes provedores,
/// com fallback automático quando um provedor falha, reprova na qualidade ou esgota créditos.
/// Diferencia falha técnica de reprovação de qualidade.
/// </summary>
public sealed class VideoGenerationAgent
{
    private readonly INexusDbContext _db;
    private readonly IVideoGenerationRouter _router;
    private readonly IVideoQualityEvaluator _qualityEvaluator;
    private readonly ModelRouterService _modelRouter;
    private readonly CostManager _costManager;
    private readonly IStorageService _storage;
    private readonly IClock _clock;
    private readonly ILogger<VideoGenerationAgent> _logger;

    public VideoGenerationAgent(
        INexusDbContext db,
        IVideoGenerationRouter router,
        IVideoQualityEvaluator qualityEvaluator,
        ModelRouterService modelRouter,
        CostManager costManager,
        IStorageService storage,
        IClock clock,
        ILogger<VideoGenerationAgent> logger)
    {
        _db = db;
        _router = router;
        _qualityEvaluator = qualityEvaluator;
        _modelRouter = modelRouter;
        _costManager = costManager;
        _storage = storage;
        _clock = clock;
        _logger = logger;
    }

    /// <summary>Gera uma cena tentando provedores em ordem de prioridade, com fallback automático.</summary>
    public async Task<SceneGenerationResult> GenerateSceneAsync(
        Guid videoProductionId,
        Guid videoSceneId,
        string taskType,
        VisualStyle visualStyle,
        int durationSeconds,
        int width,
        int height,
        int maxAttempts,
        bool isDemo,
        CancellationToken ct)
    {
        var scene = await _db.VideoScenes
            .Include(s => s.VideoProduction)
            .FirstOrDefaultAsync(s => s.Id == videoSceneId, ct)
            ?? throw new NotFoundException($"Cena de vídeo {videoSceneId} não encontrada.");

        var production = scene.VideoProduction!;
        var minScore = await _settings_GetMinQualityScoreAsync(ct);

        var routing = await _modelRouter.RouteSceneAsync(
            videoProductionId, scene.Number, taskType, visualStyle, durationSeconds, width, height, isDemo, ct);

        var lastError = string.Empty;
        GenerationErrorType? lastErrorType = null;

        for (var attempt = 1; attempt <= maxAttempts; attempt++)
        {
            ct.ThrowIfCancellationRequested();

            // Se não é a primeira tentativa e há alternativas, tenta o próximo provedor
            if (attempt > 1 && routing.Alternatives.Count > 0)
            {
                var nextProviderName = routing.Alternatives[attempt - 2];
                var fallbackProvider = _router.Resolve(ParseKind(nextProviderName), isDemo);
                if (fallbackProvider is null) continue;
                routing = new RoutingDecision
                {
                    ProviderName = fallbackProvider.Name,
                    ProviderKind = fallbackProvider.Kind,
                    ModelId = fallbackProvider.SupportedModels.FirstOrDefault(),
                    EstimatedCostUsd = routing.EstimatedCostUsd,
                    EstimatedSeconds = routing.EstimatedSeconds,
                    Reason = $"Fallback tentativa {attempt}: provedor {fallbackProvider.Name} (substitui {routing.ProviderName})",
                    Alternatives = routing.Alternatives.Where(a => a != fallbackProvider.Name).ToList()
                };
            }

            var provider = _router.Resolve(routing.ProviderKind, isDemo);
            if (provider is null)
            {
                lastError = $"Provedor {routing.ProviderName} não encontrado.";
                lastErrorType = GenerationErrorType.NotConfigured;
                continue;
            }

            // Verifica orçamento antes de operações pagas
            if (!provider.IsDemo && routing.EstimatedCostUsd > 0)
            {
                if (!await _costManager.CanSpendAsync(routing.EstimatedCostUsd, ct))
                {
                    lastError = "Orçamento atingido. Operação paga bloqueada.";
                    lastErrorType = GenerationErrorType.CreditsExhausted;
                    break;
                }
            }

            var request = BuildRequest(scene, production, routing, taskType, durationSeconds, width, height, isDemo);

            var startedAt = _clock.UtcNow;
            VideoGenerationResult result;
            try
            {
                result = await provider.GenerateAsync(request, ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (ExternalServiceException ex)
            {
                result = VideoGenerationResult.Fail(
                    ex.Message,
                    ex.HttpStatus switch
                    {
                        401 or 403 => GenerationErrorType.Authentication,
                        402 or 429 => GenerationErrorType.CreditsExhausted,
                        408 or 504 => GenerationErrorType.Timeout,
                        422 => GenerationErrorType.Processing,
                        _ => GenerationErrorType.Temporary
                    },
                    ex.Retryable,
                    provider.Name,
                    null,
                    ex.HttpStatus);
            }
            catch (Exception ex)
            {
                result = VideoGenerationResult.Fail(ex.Message, GenerationErrorType.Processing, true, provider.Name);
            }

            var durationMs = (int)(_clock.UtcNow - startedAt).TotalMilliseconds;

            // Registra a tentativa
            var task = await CreateOrGetTaskAsync(videoProductionId, videoSceneId, routing.ProviderName, routing.ModelId, taskType, request, isDemo, ct);
            var attemptNo = task.Attempts.Count + 1;
            task.Attempt = attemptNo;
            task.UpdatedAt = _clock.UtcNow;

            var attemptRecord = new VideoGenerationAttempt
            {
                VideoGenerationTaskId = task.Id,
                AttemptNumber = attemptNo,
                ProviderName = provider.Name,
                ModelId = routing.ModelId ?? string.Empty,
                Status = result.Success ? VideoGenerationStatus.Completed : VideoGenerationStatus.Failed,
                ErrorType = result.ErrorType,
                ErrorMessage = result.Error,
                HttpStatus = result.HttpStatus,
                DurationMs = durationMs,
                CostUsd = result.CostUsd,
                ResultFileRelativePath = result.FileRelativePath,
                ResponseSummary = result.ResponseSummary,
                CreatedAt = _clock.UtcNow
            };
            _db.VideoGenerationAttempts.Add(attemptRecord);

            if (result.Success && result.FileRelativePath is not null)
            {
                // Sucesso na geração: avalia qualidade
                var absolutePath = _storage.GetAbsolutePath(result.FileRelativePath);
                var qualityResult = await _qualityEvaluator.EvaluateAsync(
                    absolutePath, scene.NarrationExcerpt, scene.VisualDescription, visualStyle, minScore, ct);

                if (qualityResult.Passed)
                {
                    // Cena aprovada: atualiza cena e task
                    scene.Status = VideoGenerationStatus.Completed;
                    scene.UsedProvider = provider.Name;
                    scene.UsedModel = routing.ModelId;
                    scene.ResultFileRelativePath = result.FileRelativePath;
                    scene.ResultFileSizeBytes = result.FileBytes?.Length ?? 0;
                    scene.CostUsd = result.CostUsd;
                    scene.UpdatedAt = _clock.UtcNow;

                    task.Status = VideoGenerationStatus.Completed;
                    task.ResultFileRelativePath = result.FileRelativePath;
                    task.CostUsd = result.CostUsd;
                    task.CompletedAt = _clock.UtcNow;
                    task.UpdatedAt = _clock.UtcNow;

                    await _costManager.RecordCostAsync(
                        videoProductionId, provider.Name, routing.ModelId, taskType,
                        $"Cena {scene.Number} via {provider.Name}", 1, "scene", result.CostUsd, result.CostUsd, isDemo, ct);

                    await _db.SaveChangesAsync(ct);

                    _logger.LogInformation("Cena {SceneNumber} gerada por {Provider} (tentativa {Attempt}, score {Score}).", scene.Number, provider.Name, attemptNo, qualityResult.Score);
                    return new SceneGenerationResult(true, provider.Name, routing.ModelId, result.FileRelativePath, result.CostUsd, qualityResult.Score, qualityResult.Passed, attemptNo);
                }

                // Reprovado na qualidade: tenta próximo provedor se houver tentativas restantes
                lastError = $"Qualidade reprovada (score {qualityResult.Score}/{minScore}): {qualityResult.Summary}";
                lastErrorType = GenerationErrorType.QualityRejected;
                scene.LastError = lastError;
                scene.LastErrorType = lastErrorType;
                scene.AttemptCount = attempt;
                scene.UpdatedAt = _clock.UtcNow;

                _logger.LogWarning("Cena {SceneNumber} reprovada na qualidade por {Provider} (score {Score}).", scene.Number, provider.Name, qualityResult.Score);
            }
            else
            {
                // Falha técnica
                lastError = result.Error ?? "Erro desconhecido na geração.";
                lastErrorType = result.ErrorType;
                scene.LastError = lastError;
                scene.LastErrorType = lastErrorType;
                scene.AttemptCount = attempt;
                scene.UpdatedAt = _clock.UtcNow;

                task.Status = VideoGenerationStatus.Failed;
                task.ErrorMessage = lastError;
                task.ErrorType = lastErrorType;
                task.UpdatedAt = _clock.UtcNow;

                if (!result.Retryable || lastErrorType is GenerationErrorType.Authentication or GenerationErrorType.CreditsExhausted or GenerationErrorType.NotConfigured)
                {
                    _logger.LogWarning("Erro permanente com {Provider}: {Error} (tipo {Type})", provider.Name, lastError, lastErrorType);
                }
                else
                {
                    _logger.LogWarning("Erro temporário com {Provider}: {Error} (tipo {Type})", provider.Name, lastError, lastErrorType);
                }
            }

            await _db.SaveChangesAsync(ct);

            if (attempt >= maxAttempts) break;
        }

        scene.Status = VideoGenerationStatus.Failed;
        scene.LastError = lastError;
        scene.LastErrorType = lastErrorType;
        scene.UpdatedAt = _clock.UtcNow;
        await _db.SaveChangesAsync(ct);

        return new SceneGenerationResult(false, routing.ProviderName, routing.ModelId, null, 0, 0, false, maxAttempts, lastError, lastErrorType);
    }

    private VideoGenerationRequest BuildRequest(
        VideoScene scene,
        VideoProduction production,
        RoutingDecision routing,
        string taskType,
        int durationSeconds,
        int width,
        int height,
        bool isDemo)
    {
        return new VideoGenerationRequest
        {
            TaskType = taskType,
            Prompt = string.IsNullOrWhiteSpace(scene.VideoPrompt) ? scene.VisualDescription : scene.VideoPrompt,
            Width = width,
            Height = height,
            DurationSeconds = (int)Math.Max(1, scene.EstimatedDurationSeconds),
            AspectRatio = $"{width}:{height}",
            Fps = 30,
            Style = production.VisualStyle.PtBr(),
            CameraMovement = scene.CameraMovement,
            Transition = scene.Transition,
            EffectsJson = scene.EffectsJson,
            NarrationText = scene.NarrationExcerpt,
            Language = "pt-BR",
            IsDemo = isDemo,
            TimeoutSeconds = 300,
            Priority = scene.Number
        };
    }

    private async Task<VideoGenerationTask> CreateOrGetTaskAsync(
        Guid videoProductionId,
        Guid? videoSceneId,
        string providerName,
        string? modelId,
        string taskType,
        VideoGenerationRequest request,
        bool isDemo,
        CancellationToken ct)
    {
        var existing = await _db.VideoGenerationTasks
            .FirstOrDefaultAsync(t => t.VideoProductionId == videoProductionId && t.VideoSceneId == videoSceneId && t.TaskType == taskType && !t.Status.IsTerminal(), ct);

        if (existing is not null) return existing;

        var task = new VideoGenerationTask
        {
            VideoProductionId = videoProductionId,
            VideoSceneId = videoSceneId,
            ProviderName = providerName,
            ModelId = modelId ?? string.Empty,
            TaskType = taskType,
            RequestJson = JsonSerializer.Serialize(request),
            Status = VideoGenerationStatus.Processing,
            IsDemo = isDemo,
            CreatedAt = _clock.UtcNow,
            UpdatedAt = _clock.UtcNow
        };
        _db.VideoGenerationTasks.Add(task);
        await _db.SaveChangesAsync(ct);
        return task;
    }

    private async Task<int> _settings_GetMinQualityScoreAsync(CancellationToken ct)
    {
        return 70;
    }

    private static VideoProviderKind ParseKind(string name) => name switch
    {
        "Hera" => VideoProviderKind.Hera,
        "Kling" => VideoProviderKind.Kling,
        "Veo" => VideoProviderKind.Veo,
        "Remotion" => VideoProviderKind.Remotion,
        "Ffmpeg" => VideoProviderKind.Ffmpeg,
        _ => VideoProviderKind.Demo
    };
}

public static class VideoGenerationStatusExtensions
{
    public static bool IsTerminal(this VideoGenerationStatus status) =>
        status is VideoGenerationStatus.Completed or VideoGenerationStatus.Failed or VideoGenerationStatus.Cancelled;
}

public sealed record SceneGenerationResult(
    bool Success,
    string ProviderName,
    string? ModelId,
    string? FileRelativePath,
    decimal CostUsd,
    int QualityScore,
    bool QualityPassed,
    int Attempts,
    string? Error = null,
    GenerationErrorType? ErrorType = null);
