using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Nexus.Application.Abstractions;
using Nexus.Application.Agents;
using Nexus.Application.Common;
using Nexus.Domain;
using Nexus.Domain.Entities;

namespace Nexus.Application.Services;

public enum ProductionRunOutcome
{
    /// <summary>Produção chegou ao fim do pipeline (publicada ou pronta aguardando publicação manual).</summary>
    Finished,
    /// <summary>Produção bloqueada por pausa/orçamento; permanece na fila.</summary>
    Blocked,
    /// <summary>Produção falhou (definitiva ou aguardando nova tentativa).</summary>
    Failed,
    /// <summary>Produção cancelada a pedido do operador.</summary>
    Cancelled
}

public sealed record ProductionRunResult(ProductionRunOutcome Outcome, ProductionStatus Status, string? Message = null);

/// <summary>
/// Orquestrador do pipeline: executa cada etapa do estado atual da produção, registra execuções de agentes,
/// custos e logs, aplica timeout por etapa, respeita cancelamento e faz correções automáticas limitadas no QC.
/// Pode ser retomado após queda: etapas já concluídas são reutilizadas (idempotência por artefato).
/// </summary>
public sealed class ProductionPipeline
{
    private readonly INexusDbContext _db;
    private readonly SettingsService _settings;
    private readonly BudgetService _budget;
    private readonly AgentRunner _runner;
    private readonly ResearchService _research;
    private readonly ScriptService _script;
    private readonly StoryboardService _storyboard;
    private readonly VoiceService _voice;
    private readonly VisualService _visual;
    private readonly VideoProductionService _video;
    private readonly QualityControlService _qc;
    private readonly PublishingService _publishing;
    private readonly IClock _clock;
    private readonly ILogger<ProductionPipeline> _logger;

    public ProductionPipeline(
        INexusDbContext db, SettingsService settings, BudgetService budget, AgentRunner runner,
        ResearchService research, ScriptService script, StoryboardService storyboard, VoiceService voice,
        VisualService visual, VideoProductionService video, QualityControlService qc, PublishingService publishing,
        IClock clock, ILogger<ProductionPipeline> logger)
    {
        _db = db;
        _settings = settings;
        _budget = budget;
        _runner = runner;
        _research = research;
        _script = script;
        _storyboard = storyboard;
        _voice = voice;
        _visual = visual;
        _video = video;
        _qc = qc;
        _publishing = publishing;
        _clock = clock;
        _logger = logger;
    }

    public async Task<ProductionRunResult> RunAsync(Guid productionId, CancellationToken ct)
    {
        // Limite de voltas para evitar laços infinitos em caso de bug.
        for (var guard = 0; guard < 40; guard++)
        {
            ct.ThrowIfCancellationRequested();
            _db.ClearChangeTracker();

            var production = await _db.Productions.FirstOrDefaultAsync(p => p.Id == productionId, ct);
            if (production is null) return new ProductionRunResult(ProductionRunOutcome.Finished, ProductionStatus.Cancelled, "Produção não encontrada.");
            if (ProductionWorkflow.IsTerminal(production.Status))
                return new ProductionRunResult(production.Status == ProductionStatus.Cancelled ? ProductionRunOutcome.Cancelled : ProductionRunOutcome.Finished, production.Status);

            if (production.CancelRequested && production.Status != ProductionStatus.Cancelled)
            {
                production.Cancel(_clock.UtcNow);
                await SaveAndLogAsync(production, "Information", "Pipeline", "Produção cancelada a pedido do operador.", ct);
                await _publishing.CancelPendingAsync(production.Id, ct);
                return new ProductionRunResult(ProductionRunOutcome.Cancelled, ProductionStatus.Cancelled);
            }

            var channel = await _db.Channels.FirstOrDefaultAsync(c => c.Id == production.ChannelId, ct)
                          ?? throw new NotFoundException("Canal da produção não encontrado.");

            if (production.Status == ProductionStatus.Pending)
            {
                if (production.CancelRequested)
                {
                    production.Cancel(_clock.UtcNow);
                    await SaveAndLogAsync(production, "Information", "Pipeline", "Produção cancelada antes de iniciar.", ct);
                    return new ProductionRunResult(ProductionRunOutcome.Cancelled, ProductionStatus.Cancelled);
                }

                if (!production.IsDemo)
                {
                    await _budget.EvaluateAutoPausesAsync(ct);
                    var budget = await _budget.GetStatusAsync(ct);
                    if (!budget.CanStartRealProduction)
                        return new ProductionRunResult(ProductionRunOutcome.Blocked, production.Status, budget.BlockReason);
                }
                else if (!await _settings.GetBoolAsync(SettingKeys.DemoModeEnabled, ct))
                {
                    return new ProductionRunResult(ProductionRunOutcome.Blocked, production.Status, "O modo demonstração está desativado nas configurações.");
                }

                await MoveToAsync(production, ProductionStatus.Researching, "Pipeline", "Iniciando pipeline de produção.", ct);
                continue;
            }

            try
            {
                switch (production.Status)
                {
                    case ProductionStatus.Researching:
                    {
                        var ctx = BuildContext(production, channel);
                        var (research, _) = await _runner.RunAsync(AgentType.Research, ctx, $"Pesquisa: {production.TopicHint ?? channel.Name} ({channel.CategoryFocus})",
                            (agent, token) => _research.RunAsync(production, channel, production.IsDemo, agent, token), ct);
                        var next = research.Status == ResearchStatus.Approved ? ProductionStatus.ScriptGeneration : ProductionStatus.ScriptGeneration;
                        await MoveToAsync(production, next, "Research", $"Pesquisa concluída (confiabilidade {research.ReliabilityScore}/100, provedor {research.SearchProvider}).", ct);
                        break;
                    }
                    case ProductionStatus.ScriptGeneration:
                    {
                        var ctx = BuildContext(production, channel);
                        var topic = await _db.Topics.AsNoTracking().FirstOrDefaultAsync(t => t.Id == production.TopicId, ct);
                        var (_, _) = await _runner.RunAsync(AgentType.Script, ctx, $"Roteiro para: {topic?.Title ?? "tema da pesquisa"}",
                            (agent, token) => _script.GenerateAsync(production, channel, production.IsDemo, agent, forceRegenerate: false, token), ct);
                        await MoveToAsync(production, ProductionStatus.Storyboarding, "Script", "Roteiro gerado.", ct);
                        break;
                    }
                    case ProductionStatus.Storyboarding:
                    {
                        var ctx = BuildContext(production, channel);
                        var script = await LoadScriptAsync(production, ct);
                        var topic = await _db.Topics.AsNoTracking().FirstOrDefaultAsync(t => t.Id == script.TopicId, ct);
                        var category = topic?.Category ?? ContentCategory.Curiosities;
                        var (scenes, _) = await _runner.RunAsync(AgentType.ArtDirector, ctx, $"Storyboard de: {script.Title}",
                            (agent, token) => _storyboard.GenerateAsync(production, channel, production.IsDemo, agent, script, category, forceRegenerate: false, token), ct);
                        await MoveToAsync(production, ProductionStatus.AudioGeneration, "Storyboard", $"Storyboard com {scenes.Count} cenas.", ct);
                        break;
                    }
                    case ProductionStatus.AudioGeneration:
                    {
                        var ctx = BuildContext(production, channel);
                        var script = await LoadScriptAsync(production, ct);
                        var force = production.PreviousStatus == ProductionStatus.QualityCheck && production.RemediationCount > 0;
                        var (scenes, _) = await _runner.RunAsync(AgentType.Voice, ctx, $"Narração de: {script.Title}",
                            (agent, token) => _voice.GenerateAsync(production, channel, production.IsDemo, agent, script, force, token), ct);
                        var next = production.PreviousStatus == ProductionStatus.QualityCheck ? ProductionStatus.VisualGeneration : ProductionStatus.VisualGeneration;
                        await MoveToAsync(production, next, "Voice", $"Narração gerada para {scenes.Count} cenas.", ct);
                        break;
                    }
                    case ProductionStatus.VisualGeneration:
                    {
                        var ctx = BuildContext(production, channel);
                        var script = await LoadScriptAsync(production, ct);
                        var topic = await _db.Topics.AsNoTracking().FirstOrDefaultAsync(t => t.Id == script.TopicId, ct);
                        var category = topic?.Category ?? ContentCategory.Curiosities;
                        var force = production.PreviousStatus == ProductionStatus.QualityCheck;
                        var (scenes, _) = await _runner.RunAsync(AgentType.ArtDirector, ctx, $"Imagens de: {script.Title}",
                            (agent, token) => _visual.GenerateAsync(production, channel, production.IsDemo, script, category, force, token), ct);
                        await MoveToAsync(production, ProductionStatus.Rendering, "Visual", $"Imagens prontas para {scenes.Count} cenas.", ct);
                        break;
                    }
                    case ProductionStatus.Rendering:
                    {
                        var ctx = BuildContext(production, channel);
                        var script = await LoadScriptAsync(production, ct);
                        var topic = await _db.Topics.AsNoTracking().FirstOrDefaultAsync(t => t.Id == script.TopicId, ct);
                        var category = topic?.Category ?? ContentCategory.Curiosities;
                        var (video, _) = await _runner.RunAsync(AgentType.Video, ctx, $"Renderização de: {script.Title}",
                            (agent, token) => _video.RenderAsync(production, channel, script, category, production.IsDemo, token), ct);
                        await MoveToAsync(production, ProductionStatus.QualityCheck, "Video", $"Vídeo renderizado: {video.Code} ({video.DurationSeconds:0.0}s).", ct);
                        break;
                    }
                    case ProductionStatus.QualityCheck:
                    {
                        var ctx = BuildContext(production, channel);
                        var script = await LoadScriptAsync(production, ct);
                        var video = await _db.Videos.FirstOrDefaultAsync(v => v.ProductionId == production.Id, ct)
                                    ?? throw new ExternalServiceException("Vídeo da produção não encontrado para o controle de qualidade.", retryable: true);
                        var scenes = await _db.Scenes.AsNoTracking().Where(s => s.ScriptId == script.Id).OrderBy(s => s.Number).ToListAsync(ct);
                        var (report, _) = await _runner.RunAsync(AgentType.QualityControl, ctx, $"QC de: {script.Title}",
                            (agent, token) => _qc.RunAsync(production, channel, video, script, scenes, token), ct);

                        if (report.Passed)
                        {
                            await MoveToAsync(production, ProductionStatus.ReadyToPublish, "QualityCheck", $"Aprovado no controle de qualidade (score {report.Score}).", ct);
                            break;
                        }

                        var maxRemediations = await _settings.GetIntAsync(SettingKeys.MaxQcRemediations, ct);
                        var target = PickRemediationTarget(report);
                        if (target is not null && production.RemediationCount < maxRemediations)
                        {
                            production.RemediationCount++;
                            await ResetScenesForRemediationAsync(script, target.Value, ct);
                            await MoveToAsync(production, target.Value, "QualityCheck",
                                $"Reprovado no QC ({report.Summary}). Correção automática {production.RemediationCount}/{maxRemediations}: refazendo a partir de {target.Value}.", ct, "Warning");
                            break;
                        }

                        throw new ContentPolicyException($"Controle de qualidade reprovou o vídeo: {report.Summary}");
                    }
                    case ProductionStatus.ReadyToPublish:
                    {
                        var video = await _db.Videos.FirstOrDefaultAsync(v => v.ProductionId == production.Id, ct);
                        if (video is null || video.QualityStatus != VideoQualityStatus.Passed)
                            throw new ContentPolicyException("Publicação bloqueada: o vídeo não foi aprovado no controle de qualidade.");

                        var plan = await _publishing.PreparePublicationsAsync(production, channel, video, ct);
                        if (plan.PublicationIds.Count == 0)
                        {
                            await SaveLogAsync("Warning", "Pipeline", $"Produção {production.ReferenceCode} pronta, mas nenhuma conta de plataforma está conectada/configurada. Publique manualmente após conectar uma conta.", production.Id, ct);
                            return new ProductionRunResult(ProductionRunOutcome.Finished, ProductionStatus.ReadyToPublish, plan.Message);
                        }

                        await MoveToAsync(production, ProductionStatus.Publishing, "Publisher", $"Publicação iniciada: {plan.Message}", ct);
                        break;
                    }
                    case ProductionStatus.Publishing:
                    {
                        var video = await _db.Videos.FirstOrDefaultAsync(v => v.ProductionId == production.Id, ct)
                                    ?? throw new ExternalServiceException("Vídeo da produção não encontrado para publicação.", retryable: true);
                        var result = await _publishing.PublishAllForProductionAsync(production, video, channel, ct);
                        if (result.AllPublished)
                        {
                            production.Transition(ProductionStatus.Published, _clock.UtcNow);
                            await SaveAndLogAsync(production, "Information", "Publisher", $"Produção publicada: {result.Message}", ct);
                            return new ProductionRunResult(ProductionRunOutcome.Finished, ProductionStatus.Published, result.Message);
                        }
                        if (result.AnyPublished)
                        {
                            // Algumas plataformas publicaram; as demais seguem com retentativa na fila de publicação.
                            production.Transition(ProductionStatus.ReadyToPublish, _clock.UtcNow);
                            await SaveAndLogAsync(production, "Warning", "Publisher", $"Publicação parcial: {result.Message}", ct);
                            return new ProductionRunResult(ProductionRunOutcome.Finished, ProductionStatus.ReadyToPublish, result.Message);
                        }
                        throw new ExternalServiceException($"A publicação falhou em todas as plataformas: {result.Message}", retryable: true);
                    }
                    default:
                        throw new InvalidOperationException($"Estado inesperado do pipeline: {production.Status}");
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                await FailProductionAsync(productionId, ex, ct);
                return new ProductionRunResult(ProductionRunOutcome.Failed, ProductionStatus.Failed, ex.Message);
            }
        }

        throw new InvalidOperationException("O pipeline excedeu o número máximo de iterações.");
    }

    /// <summary>Escolhe a etapa de correção mais inicial entre as verificações reprovadas com correção automática.</summary>
    public static ProductionStatus? PickRemediationTarget(QualityReport report)
    {
        var steps = report.Failed
            .Select(c => c.RemediationStep)
            .Where(s => !string.IsNullOrWhiteSpace(s))
            .Select(s => Enum.TryParse<ProductionStatus>(s, out var st) ? st : (ProductionStatus?)null)
            .Where(s => s is not null)
            .Select(s => s!.Value)
            .ToList();
        if (steps.Count == 0) return null;
        // Ordem de reprocessamento: quanto mais cedo na linha do pipeline, mais coisas são refeitas.
        ProductionStatus[] order = [ProductionStatus.AudioGeneration, ProductionStatus.VisualGeneration, ProductionStatus.Rendering];
        foreach (var candidate in order)
            if (steps.Contains(candidate)) return candidate;
        return null;
    }

    private async Task ResetScenesForRemediationAsync(Script script, ProductionStatus target, CancellationToken ct)
    {
        if (target != ProductionStatus.VisualGeneration) return;
        var scenes = await _db.Scenes.Where(s => s.ScriptId == script.Id).ToListAsync(ct);
        foreach (var scene in scenes)
        {
            scene.Status = SceneStatus.Pending;
            scene.UpdatedAt = _clock.UtcNow;
        }
    }

    private AgentContext BuildContext(Production production, Channel channel) => new()
    {
        ProductionId = production.Id,
        ChannelId = channel.Id,
        IsDemo = production.IsDemo,
        CorrelationId = production.ReferenceCode,
        Attempt = production.RetryCount + 1
    };

    private async Task<Script> LoadScriptAsync(Production production, CancellationToken ct)
        => await _db.Scripts.FirstOrDefaultAsync(s => s.Id == production.ScriptId, ct)
           ?? throw new ValidationException("A produção ainda não possui roteiro.");

    private async Task MoveToAsync(Production production, ProductionStatus next, string category, string message, CancellationToken ct, string level = "Information")
    {
        production.Transition(next, _clock.UtcNow);
        _db.SystemLogs.Add(new SystemLog
        {
            Timestamp = _clock.UtcNow,
            Level = level,
            Category = category,
            Message = $"[{production.ReferenceCode}] {message}",
            ProductionId = production.Id,
            CorrelationId = production.ReferenceCode
        });
        await _db.SaveChangesAsync(ct);
    }

    private async Task SaveAndLogAsync(Production production, string level, string category, string message, CancellationToken ct)
    {
        _db.SystemLogs.Add(new SystemLog
        {
            Timestamp = _clock.UtcNow,
            Level = level,
            Category = category,
            Message = $"[{production.ReferenceCode}] {message}",
            ProductionId = production.Id,
            CorrelationId = production.ReferenceCode
        });
        await _db.SaveChangesAsync(ct);
    }

    public async Task SaveLogAsync(string level, string category, string message, Guid? productionId, CancellationToken ct)
    {
        _db.SystemLogs.Add(new SystemLog
        {
            Timestamp = _clock.UtcNow,
            Level = level,
            Category = category,
            Message = message,
            ProductionId = productionId
        });
        await _db.SaveChangesAsync(ct);
    }

    private async Task FailProductionAsync(Guid productionId, Exception ex, CancellationToken ct)
    {
        try
        {
            _db.ClearChangeTracker();
            var production = await _db.Productions.FirstOrDefaultAsync(p => p.Id == productionId, CancellationToken.None);
            if (production is null || ProductionWorkflow.IsTerminal(production.Status)) return;

            var now = _clock.UtcNow;
            var retryable = ex is not ContentPolicyException && ex is not AgentDisabledException && ex is not ProviderNotConfiguredException && ex is not BudgetExceededException;
            if (ex is NexusException nexus && !nexus.Retryable) retryable = false;

            var step = production.Status.ToString();
            production.Fail(step, ex.Message, now);
            if (!retryable) production.MaxRetries = production.RetryCount;

            // Falhas de provedor não configurado / política de conteúdo não contam para pausa automática por erros.
            var countsForAutoPause = ex is not ProviderNotConfiguredException && ex is not ContentPolicyException && ex is not AgentDisabledException;

            _db.SystemLogs.Add(new SystemLog
            {
                Timestamp = now,
                Level = "Error",
                Category = "Pipeline",
                Message = $"[{production.ReferenceCode}] Falha na etapa {step}: {TextAnalysis.Truncate(ex.Message, 900)}",
                DetailsJson = JsonHelper.Serialize(new { error = ex.GetType().Name, retryable, production.RetryCount, production.MaxRetries }),
                ProductionId = production.Id,
                CorrelationId = production.ReferenceCode
            });
            await _db.SaveChangesAsync(CancellationToken.None);

            // Apenas produções reais contam para a pausa automática por falhas consecutivas.
            if (countsForAutoPause && !production.IsDemo)
                await _budget.RegisterConsecutiveFailureAsync(CancellationToken.None);

            _logger.LogWarning(ex, "Produção {ReferenceCode} falhou na etapa {Step} (retentável: {Retryable})", production.ReferenceCode, step, retryable);
        }
        catch (Exception logEx)
        {
            _logger.LogError(logEx, "Falha ao registrar o erro da produção {ProductionId}", productionId);
        }
    }
}
