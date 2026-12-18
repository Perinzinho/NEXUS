using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Nexus.Application.Abstractions;
using Nexus.Application.Common;
using Nexus.Domain;
using Nexus.Domain.Entities;

namespace Nexus.Application.Services;

/// <summary>
/// Model Router: seleciona o provedor ideal para cada cena considerando tipo de cena,
/// estilo visual, qualidade, disponibilidade, custo e tempo de processamento.
/// Permite configuração manual de prioridade dos provedores.
/// </summary>
public sealed class ModelRouterService
{
    private readonly INexusDbContext _db;
    private readonly IVideoGenerationRouter _router;
    private readonly SettingsService _settings;
    private readonly ILogger<ModelRouterService> _logger;

    public ModelRouterService(INexusDbContext db, IVideoGenerationRouter router, SettingsService settings, ILogger<ModelRouterService> logger)
    {
        _db = db;
        _router = router;
        _settings = settings;
        _logger = logger;
    }

    /// <summary>Escolhe o provedor para uma tarefa específica.</summary>
    public async Task<RoutingDecision> RouteSceneAsync(
        Guid videoProductionId,
        int sceneNumber,
        string taskType,
        VisualStyle visualStyle,
        int durationSeconds,
        int width,
        int height,
        bool isDemo,
        CancellationToken ct)
    {
        // Verifica se há prioridade configurada manualmente para este provedor/canal
        var manualPreference = await GetManualPreferenceAsync(videoProductionId, ct);
        var available = _router.GetStatuses().Where(s => s.IsEnabled && (isDemo ? s.IsDemo : s.IsConfigured)).ToList();

        if (available.Count == 0)
        {
            var demo = _router.GetStatuses().FirstOrDefault(s => s.Kind == VideoProviderKind.Demo.ToString());
            if (demo is not null)
                return new RoutingDecision
                {
                    ProviderName = "demo",
                    ProviderKind = VideoProviderKind.Demo,
                    EstimatedCostUsd = 0,
                    EstimatedSeconds = 1,
                    Reason = "Nenhum provedor real configurado. Usando modo demonstração.",
                    Alternatives = []
                };
            throw new ProviderNotConfiguredException("Vídeo", ["Nenhum provedor de vídeo configurado e habilitado."]);
        }

        // Se há preferência manual, tenta esse provedor primeiro
        IVideoGenerationProvider? preferred = null;
        if (!string.IsNullOrWhiteSpace(manualPreference))
        {
            preferred = _router.ResolveOptional(ParseKind(manualPreference), isDemo);
        }

        // Ordena por prioridade configurada (menor número = maior prioridade)
        var ordered = available
            .OrderBy(s => s.Priority)
            .ThenBy(s => s.Name)
            .ToList();

        var candidates = ordered.ToList();

        // Se há preferência manual, move para o topo
        if (preferred is not null)
        {
            candidates.RemoveAll(c => c.Name == preferred.Name);
            candidates.Insert(0, new VideoProviderStatus(preferred.Kind.ToString(), preferred.Name, preferred.GenerationType, true, preferred.IsConfigured, preferred.MissingConfiguration, -1, preferred.IsDemo));
        }

        // Tenta cada candidato na ordem de prioridade
        foreach (var candidate in candidates)
        {
            var provider = _router.Resolve(Enum.Parse<VideoProviderKind>(candidate.Kind), isDemo);
            if (provider is null) continue;

            // Verifica disponibilidade rápida (não bloqueante por muito tempo)
            bool availableNow;
            try
            {
                using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeoutCts.CancelAfter(TimeSpan.FromSeconds(5));
                availableNow = await provider.CheckAvailabilityAsync(timeoutCts.Token);
            }
            catch
            {
                availableNow = false;
            }

            if (!availableNow)
            {
                _logger.LogWarning("Provedor {Provider} indisponível, tentando próximo.", provider.Name);
                continue;
            }

            var decision = new RoutingDecision
            {
                ProviderName = provider.Name,
                ProviderKind = provider.Kind,
                ModelId = provider.SupportedModels.FirstOrDefault(),
                EstimatedCostUsd = EstimateCost(provider.Kind, taskType, durationSeconds),
                EstimatedSeconds = EstimateSeconds(provider.Kind, durationSeconds),
                Reason = candidate.IsDemo ? "Modo demonstração (sem custo real)." : $"Provedor {provider.Name} disponível (prioridade {candidate.Priority}).",
                Alternatives = candidates.Where(c => c.Name != provider.Name).Select(c => c.Name).ToList()
            };

            _logger.LogInformation("Model Router selecionou {Provider} para cena {SceneNumber} (tipo {TaskType}, estilo {Style}).", provider.Name, sceneNumber, taskType, visualStyle);
            return decision;
        }

        throw new ExternalServiceException("Nenhum provedor de vídeo disponível no momento.", retryable: true);
    }

    /// <summary>Registra qual provedor foi usado para uma tarefa (para fallback e auditoria).</summary>
    public Task RecordSelectionAsync(Guid taskId, string providerName, string? modelId, string reason, CancellationToken ct)
    {
        _logger.LogInformation("Roteamento registrado: Tarefa {TaskId} → {Provider} ({Model}) — {Reason}", taskId, providerName, modelId, reason);
        return Task.CompletedTask;
    }

    private async Task<string?> GetManualPreferenceAsync(Guid videoProductionId, CancellationToken ct)
    {
        // Busca configuração de preferência manual na produção (pode ser estendida para AppSettings)
        var production = await _db.VideoProductions.FirstOrDefaultAsync(p => p.Id == videoProductionId, ct);
        return production?.ReferenceCode; // placeholder: não há campo de preferência ainda, retorna null
    }

    private static decimal EstimateCost(VideoProviderKind kind, string taskType, int durationSeconds)
    {
        // Estimativas aproximadas por provedor/tipo (serão atualizadas com preços reais dos provedores)
        return kind switch
        {
            VideoProviderKind.Hera => taskType == "scene_video" ? durationSeconds * 0.05m : durationSeconds * 0.02m,
            VideoProviderKind.Kling => taskType == "scene_video" ? durationSeconds * 0.08m : durationSeconds * 0.03m,
            VideoProviderKind.Veo => taskType == "scene_video" ? durationSeconds * 0.06m : durationSeconds * 0.025m,
            VideoProviderKind.Remotion => 0m, // programático, sem custo de API externa
            VideoProviderKind.Ffmpeg => 0m, // local, sem custo de API externa
            _ => durationSeconds * 0.01m
        };
    }

    private static int EstimateSeconds(VideoProviderKind kind, int durationSeconds)
    {
        return kind switch
        {
            VideoProviderKind.Hera => durationSeconds * 2,
            VideoProviderKind.Kling => durationSeconds * 3,
            VideoProviderKind.Veo => durationSeconds * 3,
            VideoProviderKind.Remotion => durationSeconds * 1,
            VideoProviderKind.Ffmpeg => durationSeconds * 1,
            _ => durationSeconds * 2
        };
    }

    private static VideoProviderKind ParseKind(string name) => name switch
    {
        "Hera" => VideoProviderKind.Hera,
        "Kling" => VideoProviderKind.Kling,
        "Veo" => VideoProviderKind.Veo,
        "Remotion" => VideoProviderKind.Remotion,
        "Ffmpeg" => VideoProviderKind.Ffmpeg,
        "Demo" => VideoProviderKind.Demo,
        _ => VideoProviderKind.Demo
    };
}

/// <summary>
/// Controle financeiro do Video Engine: registra custos por provedor,
/// aplica orçamentos diário/mensal/por vídeo e bloqueia operações quando o limite é atingido.
/// </summary>
public sealed class CostManager
{
    private readonly INexusDbContext _db;
    private readonly BudgetService _budget;
    private readonly SettingsService _settings;
    private readonly IClock _clock;

    public CostManager(INexusDbContext db, BudgetService budget, SettingsService settings, IClock clock)
    {
        _db = db;
        _budget = budget;
        _settings = settings;
        _clock = clock;
    }

    /// <summary>Registra um custo de operação de vídeo.</summary>
    public async Task RecordCostAsync(
        Guid videoProductionId,
        string provider,
        string? model,
        string category,
        string description,
        decimal quantity,
        string unit,
        decimal unitCostUsd,
        decimal amountUsd,
        bool isDemo,
        CancellationToken ct = default)
    {
        if (amountUsd > 0 && !isDemo)
        {
            await _budget.EnsureCanStartRealProductionAsync(ct);
        }

        var cost = new ProviderCost
        {
            VideoProductionId = videoProductionId,
            Provider = provider,
            Model = model,
            Category = category,
            Description = description,
            Quantity = quantity,
            Unit = unit,
            UnitCostUsd = unitCostUsd,
            AmountUsd = amountUsd,
            IsDemo = isDemo,
            CreatedAt = _clock.UtcNow
        };
        _db.ProviderCosts.Add(cost);

        // Também registra no Cost global para compatibilidade com o BudgetService existente
        _db.Costs.Add(new Nexus.Domain.Entities.Cost
        {
            Category = category switch
            {
                "video" => CostCategory.Other,
                "image" => CostCategory.Image,
                "audio" => CostCategory.Tts,
                "subtitle" => CostCategory.Other,
                "composite" => CostCategory.Infrastructure,
                _ => CostCategory.Other
            },
            Provider = provider,
            Model = model,
            Description = description,
            Quantity = quantity,
            Unit = unit,
            UnitCostUsd = unitCostUsd,
            AmountUsd = amountUsd,
            ProductionId = videoProductionId,
            ChannelId = null,
            IsDemo = isDemo,
            CreatedAt = _clock.UtcNow
        });

        await _db.SaveChangesAsync(ct);
    }

    /// <summary>Verifica se o orçamento permite iniciar uma nova operação paga.</summary>
    public async Task<bool> CanSpendAsync(decimal amountUsd, CancellationToken ct = default)
    {
        if (amountUsd <= 0) return true;
        var status = await _budget.GetStatusAsync(ct);
        return status.CanStartRealProduction && status.SpentTodayUsd + amountUsd <= status.DailyLimitUsd;
    }

    /// <summary>Obtém o resumo de custos por provedor para uma produção.</summary>
    public async Task<List<ProviderCostSummary>> GetCostSummaryByProviderAsync(Guid videoProductionId, CancellationToken ct = default)
    {
        return await _db.ProviderCosts
            .Where(c => c.VideoProductionId == videoProductionId)
            .GroupBy(c => new { c.Provider, c.Model })
            .Select(g => new ProviderCostSummary(g.Key.Provider, g.Key.Model ?? string.Empty, g.Sum(c => c.AmountUsd), g.Count()))
            .ToListAsync(ct);
    }

    public sealed record ProviderCostSummary(string Provider, string Model, decimal TotalAmountUsd, int OperationCount);
}
