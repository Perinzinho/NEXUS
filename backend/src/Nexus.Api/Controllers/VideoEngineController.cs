using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Nexus.Application.Abstractions;
using Nexus.Application.Agents;
using Nexus.Application.Services;
using Nexus.Domain;
using Nexus.Domain.Entities;
using Nexus.Infrastructure.Persistence;

namespace Nexus.Api.Controllers;

/// <summary>Endpoints do NEXUS Video Engine: produção, geração de cenas, qualidade e publicação de vídeos.</summary>
[ApiController]
[Route("api/video")]
[Authorize]
public sealed class VideoEngineController : ControllerBase
{
    private readonly INexusDbContext _db;
    private readonly ModelRouterService _modelRouter;
    private readonly CostManager _costManager;
    private readonly IVideoGenerationRouter _router;
    private readonly IStorageService _storage;
    private readonly IClock _clock;

    public VideoEngineController(
        INexusDbContext db,
        ModelRouterService modelRouter,
        CostManager costManager,
        IVideoGenerationRouter router,
        IStorageService storage,
        IClock clock)
    {
        _db = db;
        _modelRouter = modelRouter;
        _costManager = costManager;
        _router = router;
        _storage = storage;
        _clock = clock;
    }

    /// <summary>Lista provedores de vídeo cadastrados e seus status.</summary>
    [HttpGet("providers")]
    public IActionResult GetProviders()
    {
        var statuses = _router.GetStatuses();
        return Ok(statuses.Select(s => new
        {
            s.Kind,
            s.Name,
            s.GenerationType,
            s.IsEnabled,
            s.IsConfigured,
            s.MissingConfiguration,
            s.Priority,
            s.IsDemo,
            Label = s.Kind + " — " + s.Name
        }));
    }

    /// <summary>Cria uma nova produção de vídeo a partir de um roteiro existente.</summary>
    [HttpPost("productions")]
    public async Task<IActionResult> CreateProduction([FromBody] CreateVideoProductionRequest req, CancellationToken ct)
    {
        var production = await _db.Productions.FirstOrDefaultAsync(p => p.Id == req.ProductionId, ct)
            ?? throw new Nexus.Application.Common.NotFoundException("Produção não encontrada.");

        var script = await _db.Scripts.FirstOrDefaultAsync(s => s.Id == production.ScriptId, ct)
            ?? throw new Nexus.Application.Common.NotFoundException("Roteiro não encontrado para esta produção.");

        var channel = await _db.Channels.FirstOrDefaultAsync(c => c.Id == production.ChannelId, ct)
            ?? throw new Nexus.Application.Common.NotFoundException("Canal não encontrado.");

        var referenceCode = $"VID-{DateTime.UtcNow:yyyyMMdd}-{Guid.NewGuid().ToString("N")[..6]}";

        var videoProduction = new VideoProduction
        {
            ProductionId = production.Id,
            ReferenceCode = referenceCode,
            Mode = req.Mode,
            VisualStyle = req.VisualStyle,
            TopicHint = req.TopicHint,
            TargetDurationSeconds = req.TargetDurationSeconds,
            Width = req.Width,
            Height = req.Height,
            Fps = req.Fps,
            Status = VideoGenerationStatus.Pending,
            IsDemo = production.IsDemo,
            CreatedAt = _clock.UtcNow,
            UpdatedAt = _clock.UtcNow
        };
        _db.VideoProductions.Add(videoProduction);

        // Cria storyboard inicial
        var storyboard = new VideoStoryboard
        {
            VideoProductionId = videoProduction.Id,
            Title = $"Storyboard: {script.Title}",
            Description = $"Storyboard automático para {script.Title}",
            VisualStyle = req.VisualStyle,
            TotalScenes = 0,
            TotalDurationSeconds = 0,
            IsApproved = false,
            CreatedAt = _clock.UtcNow,
            UpdatedAt = _clock.UtcNow
        };
        _db.VideoStoryboards.Add(storyboard);

        // Cria cenas com base no roteiro (divide a narração em cenas)
        var scenes = CreateScenesFromScript(script, storyboard.Id, videoProduction.Id, req.VisualStyle);
        foreach (var scene in scenes)
            _db.VideoScenes.Add(scene);

        storyboard.TotalScenes = scenes.Count;
        storyboard.TotalDurationSeconds = scenes.Sum(s => s.EstimatedDurationSeconds);

        await _db.SaveChangesAsync(ct);

        return Ok(new
        {
            videoProduction.Id,
            videoProduction.ReferenceCode,
            videoProduction.Status,
            sceneCount = scenes.Count,
            totalDurationSeconds = storyboard.TotalDurationSeconds
        });
    }

    private static List<VideoScene> CreateScenesFromScript(Script script, Guid storyboardId, Guid videoProductionId, VisualStyle visualStyle)
    {
        var scenes = new List<VideoScene>();
        var narrationParts = script.Narration.Split(new[] { ". ", "? ", "! ", "\n" }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var partIndex = 0;
        var cursor = 0.0;
        var sceneNumber = 1;

        foreach (var part in narrationParts)
        {
            if (string.IsNullOrWhiteSpace(part)) continue;
            var duration = Script.EstimateDurationSeconds(part, 145);
            var scene = new VideoScene
            {
                VideoProductionId = videoProductionId,
                Number = sceneNumber++,
                NarrationExcerpt = part.Trim(),
                VisualDescription = $"Cena ilustrando: {TextAnalysis.Truncate(part, 200)}",
                ImagePrompt = $"Vertical 9:16, {visualStyle.PtBr()}, {TextAnalysis.Truncate(part, 300)}",
                VideoPrompt = null, // será preenchido pelo Model Router
                EstimatedDurationSeconds = duration,
                StartSeconds = Math.Round(cursor, 2),
                EndSeconds = Math.Round(cursor + duration, 2),
                CameraMovement = "zoom-in",
                Transition = "fade",
                EffectsJson = "[]",
                VisualStyle = visualStyle,
                Status = VideoGenerationStatus.Pending,
                MaxAttempts = 3,
                IsDemo = false,
                CreatedAt = DateTime.UtcNow,
                UpdatedAt = DateTime.UtcNow
            };
            scenes.Add(scene);
            cursor += duration;
            partIndex++;
        }

        return scenes;
    }

    /// <summary>Obtém o status detalhado de uma produção de vídeo.</summary>
    [HttpGet("productions/{id:guid}")]
    public async Task<IActionResult> GetProduction(Guid id, CancellationToken ct)
    {
        var vp = await _db.VideoProductions
            .Include(p => p.Scenes)
            .Include(p => p.Tasks)
            .Include(p => p.QualityReports)
            .Include(p => p.Costs)
            .FirstOrDefaultAsync(p => p.Id == id, ct)
            ?? throw new Nexus.Application.Common.NotFoundException("Produção de vídeo não encontrada.");

        return Ok(new
        {
            vp.Id,
            vp.ReferenceCode,
            vp.Mode,
            vp.VisualStyle,
            vp.TargetDurationSeconds,
            vp.Width,
            vp.Height,
            vp.Fps,
            vp.Status,
            vp.ErrorMessage,
            vp.FailedStep,
            vp.RemediationCount,
            vp.TotalCostUsd,
            vp.IsDemo,
            vp.StartedAt,
            vp.CompletedAt,
            vp.CreatedAt,
            scenes = vp.Scenes.OrderBy(s => s.Number).Select(s => new
            {
                s.Id,
                s.Number,
                s.NarrationExcerpt,
                s.VisualDescription,
                s.ImagePrompt,
                s.VideoPrompt,
                s.EstimatedDurationSeconds,
                s.StartSeconds,
                s.EndSeconds,
                s.CameraMovement,
                s.Transition,
                s.VisualStyle,
                s.RecommendedProvider,
                s.UsedProvider,
                s.UsedModel,
                s.Status,
                s.ResultFileRelativePath,
                s.ResultFileSizeBytes,
                s.AttemptCount,
                s.MaxAttempts,
                s.LastError,
                s.LastErrorType,
                s.CostUsd,
                s.CreatedAt,
                s.UpdatedAt
            }),
            tasks = vp.Tasks.Select(t => new
            {
                t.Id,
                t.TaskType,
                t.ProviderName,
                t.ModelId,
                t.Status,
                t.Attempt,
                t.ErrorMessage,
                t.ErrorType,
                t.IsFallback,
                t.FallbackFromProvider,
                t.CostUsd,
                t.CreatedAt,
                t.UpdatedAt
            }),
            qualityReports = vp.QualityReports.Select(q => new
            {
                q.Id,
                q.Score,
                q.Passed,
                q.MinScore,
                q.Summary,
                q.RemediationStep,
                q.CreatedAt
            }),
            totalCostUsd = vp.Costs.Sum(c => c.AmountUsd)
        });
    }

    /// <summary>Lista produções de vídeo com paginação simples.</summary>
    [HttpGet("productions")]
    public async Task<IActionResult> ListProductions(
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 20,
        [FromQuery] string? status = null,
        CancellationToken ct = default)
    {
        var query = _db.VideoProductions.AsNoTracking();
        if (!string.IsNullOrWhiteSpace(status) && Enum.TryParse<VideoGenerationStatus>(status, true, out var st))
            query = query.Where(p => p.Status == st);

        var total = await query.CountAsync(ct);
        var items = await query
            .OrderByDescending(p => p.CreatedAt)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .Select(p => new
            {
                p.Id,
                p.ReferenceCode,
                p.Mode,
                p.VisualStyle,
                p.Status,
                p.ErrorMessage,
                p.TotalCostUsd,
                p.IsDemo,
                p.CreatedAt,
                p.CompletedAt,
                sceneCount = _db.VideoScenes.Count(s => s.VideoProductionId == p.Id)
            })
            .ToListAsync(ct);

        return Ok(new { total, page, pageSize, items });
    }

    /// <summary>Obtém as configurações de orçamento e custos de produção.</summary>
    [HttpGet("budget")]
    public async Task<IActionResult> GetBudget(CancellationToken ct)
    {
        var today = DateTime.UtcNow.Date;
        var monthStart = new DateTime(DateTime.UtcNow.Year, DateTime.UtcNow.Month, 1);

        var spentToday = await _db.ProviderCosts.AsNoTracking()
            .Where(c => !c.IsDemo && c.CreatedAt >= today)
            .SumAsync(c => (decimal?)c.AmountUsd, ct) ?? 0m;
        var spentMonth = await _db.ProviderCosts.AsNoTracking()
            .Where(c => !c.IsDemo && c.CreatedAt >= monthStart)
            .SumAsync(c => (decimal?)c.AmountUsd, ct) ?? 0m;

        var dailyLimit = await _db.ProductionBudgets.AsNoTracking()
            .Where(b => b.IsDefault)
            .Select(b => b.DailyLimitUsd)
            .FirstOrDefaultAsync(ct);

        return Ok(new
        {
            spentTodayUsd = spentToday,
            spentMonthUsd = spentMonth,
            dailyLimitUsd = dailyLimit,
            canSpend = dailyLimit > 0 ? spentToday < dailyLimit : true
        });
    }

    /// <summary>Inicia a geração de uma cena específica (dispara tarefa assíncrona).</summary>
    [HttpPost("scenes/{sceneId:guid}/generate")]
    public async Task<IActionResult> GenerateScene(Guid sceneId, CancellationToken ct)
    {
        var scene = await _db.VideoScenes
            .Include(s => s.VideoProduction)
            .FirstOrDefaultAsync(s => s.Id == sceneId, ct)
            ?? throw new Nexus.Application.Common.NotFoundException("Cena de vídeo não encontrada.");

        if (scene.Status == VideoGenerationStatus.Processing)
            return Conflict(new { message = "Cena já está sendo processada." });

        scene.Status = VideoGenerationStatus.Processing;
        scene.UpdatedAt = _clock.UtcNow;
        await _db.SaveChangesAsync(ct);

        var task = new VideoGenerationTask
        {
            VideoProductionId = scene.VideoProductionId,
            VideoSceneId = sceneId,
            ProviderName = string.Empty,
            ModelId = string.Empty,
            TaskType = "scene_video",
            RequestJson = "{}",
            Status = VideoGenerationStatus.Pending,
            IsDemo = scene.IsDemo,
            CreatedAt = _clock.UtcNow,
            UpdatedAt = _clock.UtcNow
        };
        _db.VideoGenerationTasks.Add(task);
        await _db.SaveChangesAsync(ct);

        return Ok(new { taskId = task.Id, sceneId, status = "pending" });
    }

    /// <summary>Obtém o status de uma tarefa de geração.</summary>
    [HttpGet("tasks/{taskId:guid}")]
    public async Task<IActionResult> GetTask(Guid taskId, CancellationToken ct)
    {
        var task = await _db.VideoGenerationTasks
            .Include(t => t.Attempts)
            .FirstOrDefaultAsync(t => t.Id == taskId, ct)
            ?? throw new Nexus.Application.Common.NotFoundException("Tarefa de geração não encontrada.");

        return Ok(new
        {
            task.Id,
            task.TaskType,
            task.ProviderName,
            task.ModelId,
            task.Status,
            task.Attempt,
            task.MaxAttempts,
            task.ErrorMessage,
            task.ErrorType,
            task.IsFallback,
            task.FallbackFromProvider,
            task.ResultFileRelativePath,
            task.ResultUrl,
            task.CostUsd,
            task.CreatedAt,
            task.UpdatedAt,
            task.NextRetryAt,
            attempts = task.Attempts.Select(a => new
            {
                a.Id,
                a.AttemptNumber,
                a.ProviderName,
                a.ModelId,
                a.Status,
                a.ErrorType,
                a.ErrorMessage,
                a.DurationMs,
                a.CostUsd,
                a.CreatedAt
            })
        });
    }

    /// <summary>Cancela uma tarefa de geração.</summary>
    [HttpPost("tasks/{taskId:guid}/cancel")]
    public async Task<IActionResult> CancelTask(Guid taskId, CancellationToken ct)
    {
        var task = await _db.VideoGenerationTasks.FirstOrDefaultAsync(t => t.Id == taskId, ct)
            ?? throw new Nexus.Application.Common.NotFoundException("Tarefa de geração não encontrada.");

        if (task.Status.IsTerminal()) return Ok(new { message = "Tarefa já finalizada." });

        task.Status = VideoGenerationStatus.Cancelled;
        task.ErrorMessage = "Cancelada pelo operador.";
        task.UpdatedAt = _clock.UtcNow;
        await _db.SaveChangesAsync(ct);

        return Ok(new { message = "Tarefa cancelada." });
    }
}

/// <summary>Requisição para criar uma produção de vídeo.</summary>
public sealed record CreateVideoProductionRequest(
    Guid ProductionId,
    VideoGenerationMode Mode = VideoGenerationMode.Automatic,
    VisualStyle VisualStyle = VisualStyle.Cinematic,
    string? TopicHint = null,
    int TargetDurationSeconds = 60,
    int Width = 1080,
    int Height = 1920,
    int Fps = 30);

/// <summary>Extensão para verificar se um status de geração é terminal.</summary>
public static class VideoEngineStatusExtensions
{
    public static bool IsTerminal(this VideoGenerationStatus status) =>
        status is VideoGenerationStatus.Completed or VideoGenerationStatus.Failed or VideoGenerationStatus.Cancelled;
}
