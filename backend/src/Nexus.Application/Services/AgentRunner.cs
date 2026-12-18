using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Nexus.Application.Abstractions;
using Nexus.Application.Common;
using Nexus.Domain;
using Nexus.Domain.Entities;

namespace Nexus.Application.Services;

public sealed record AgentContext
{
    public Guid? ProductionId { get; init; }
    public Guid? ChannelId { get; init; }
    public bool IsDemo { get; init; }
    public string? CorrelationId { get; init; }
    public int Attempt { get; init; } = 1;
}

public sealed record AgentRunOutput
{
    public string OutputSummary { get; init; } = string.Empty;
    public string Provider { get; init; } = string.Empty;
    public string? Model { get; init; }
    public long TokensIn { get; init; }
    public long TokensOut { get; init; }
    public decimal CostUsd { get; init; }
    public decimal CostQuantity { get; init; }
    public string CostUnit { get; init; } = "unit";
    public CostCategory CostCategory { get; init; } = CostCategory.Llm;
}

public static class DefaultAgents
{
    public static readonly IReadOnlyList<(AgentType Type, string Name, string Description, int TimeoutSeconds, double Temperature)> Items =
    [
        (AgentType.Research, "Research Agent", "Pesquisa temas, coleta fontes verificáveis, separa fatos, hipóteses, lendas e especulações e evita repetição de pautas.", 180, 0.4),
        (AgentType.Script, "Script Agent", "Transforma pesquisas aprovadas em roteiros originais em português brasileiro com gancho, desenvolvimento, clímax, conclusão e CTA.", 150, 0.8),
        (AgentType.ArtDirector, "Art Director Agent", "Converte o roteiro em storyboard com descrições visuais, prompts de imagem, movimentos de câmera e transições.", 150, 0.7),
        (AgentType.Voice, "Voice Agent", "Gera a narração artificial em português brasileiro com voz, velocidade e tom configuráveis.", 300, 0.0),
        (AgentType.Video, "Video Production Agent", "Monta o vídeo vertical com FFmpeg: movimento nas imagens, sincronização com a narração, legendas, trilha e exportação MP4.", 900, 0.0),
        (AgentType.QualityControl, "Quality Control Agent", "Verifica integridade, duração, resolução, sincronização, legendas, áudio, direitos, duplicidade e consistência antes de publicar.", 300, 0.0),
        (AgentType.Publisher, "Publisher Agent", "Publica ou agenda vídeos aprovados nas plataformas configuradas, com OAuth e registro de identificadores externos.", 600, 0.0),
        (AgentType.Analytics, "Analytics Agent", "Coleta métricas reais pelas APIs oficiais e registra o histórico de desempenho por vídeo e plataforma.", 300, 0.0),
        (AgentType.Analyst, "Analyst Agent", "Analisa métricas coletadas e recomenda melhorias editoriais com base em evidências.", 150, 0.4),
    ];
}

/// <summary>Executa uma ação de agente com registro de execução, timeout, custo e logs.</summary>
public sealed class AgentRunner
{
    private readonly INexusDbContext _db;
    private readonly IClock _clock;
    private readonly ILogger<AgentRunner> _logger;

    public AgentRunner(INexusDbContext db, IClock clock, ILogger<AgentRunner> logger)
    {
        _db = db;
        _clock = clock;
        _logger = logger;
    }

    public async Task<(T Result, AgentExecution Execution)> RunAsync<T>(
        AgentType type,
        AgentContext ctx,
        string inputSummary,
        Func<Agent, CancellationToken, Task<(T Result, AgentRunOutput Output)>> action,
        CancellationToken ct)
    {
        var agent = await _db.Agents.FirstOrDefaultAsync(a => a.Type == type, ct);
        if (agent is null)
        {
            var def = DefaultAgents.Items.First(i => i.Type == type);
            agent = new Agent
            {
                Type = type,
                Name = def.Name,
                Description = def.Description,
                TimeoutSeconds = def.TimeoutSeconds,
                Temperature = def.Temperature,
                IsEnabled = true,
                MaxRetries = 2
            };
            _db.Agents.Add(agent);
            await _db.SaveChangesAsync(ct);
        }

        if (!agent.IsEnabled && !ctx.IsDemo)
            throw new AgentDisabledException(agent.Name);

        var now = _clock.UtcNow;
        var execution = new AgentExecution
        {
            AgentId = agent.Id,
            ProductionId = ctx.ProductionId,
            Status = AgentExecutionStatus.Running,
            InputSummary = TextAnalysis.Truncate(inputSummary, 1000),
            Attempt = ctx.Attempt,
            StartedAt = now
        };
        agent.LastRunAt = now;
        _db.AgentExecutions.Add(execution);
        await _db.SaveChangesAsync(ct);

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        if (agent.TimeoutSeconds > 0) timeoutCts.CancelAfter(TimeSpan.FromSeconds(agent.TimeoutSeconds));

        try
        {
            var (result, output) = await action(agent, timeoutCts.Token);
            var finished = _clock.UtcNow;
            execution.Status = AgentExecutionStatus.Succeeded;
            execution.OutputSummary = TextAnalysis.Truncate(output.OutputSummary, 2000);
            execution.TokensIn = output.TokensIn;
            execution.TokensOut = output.TokensOut;
            execution.CostUsd = output.CostUsd;
            execution.FinishedAt = finished;
            execution.DurationMs = (long)Math.Max(0, (finished - now).TotalMilliseconds);
            agent.LastRunAt = finished;

            if (output.CostUsd > 0 || ctx.IsDemo)
            {
                _db.Costs.Add(new Cost
                {
                    Category = output.CostCategory,
                    Provider = string.IsNullOrWhiteSpace(output.Provider) ? "nexus" : output.Provider,
                    Model = output.Model,
                    Description = $"{agent.Name}: {TextAnalysis.Truncate(inputSummary, 160)}",
                    Quantity = output.CostQuantity > 0 ? output.CostQuantity : 1,
                    Unit = output.CostUnit,
                    UnitCostUsd = output.CostQuantity > 0 ? Math.Round(output.CostUsd / output.CostQuantity, 8) : output.CostUsd,
                    AmountUsd = output.CostUsd,
                    ProductionId = ctx.ProductionId,
                    AgentExecutionId = execution.Id,
                    ChannelId = ctx.ChannelId,
                    IsDemo = ctx.IsDemo,
                    CreatedAt = finished
                });
            }

            _db.SystemLogs.Add(new SystemLog
            {
                Timestamp = finished,
                Level = "Information",
                Category = "Agent",
                Message = $"{agent.Name} concluído em {execution.DurationMs} ms.",
                ProductionId = ctx.ProductionId,
                AgentExecutionId = execution.Id,
                CorrelationId = ctx.CorrelationId
            });
            await _db.SaveChangesAsync(CancellationToken.None);
            return (result, execution);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            await MarkFailedAsync(execution, AgentExecutionStatus.Cancelled, "Execução cancelada.", now, CancellationToken.None);
            throw;
        }
        catch (OperationCanceledException)
        {
            await MarkFailedAsync(execution, AgentExecutionStatus.TimedOut, $"Tempo limite de {agent.TimeoutSeconds}s excedido.", now, CancellationToken.None);
            throw new ExternalServiceException($"{agent.Name}: tempo limite de {agent.TimeoutSeconds}s excedido.", retryable: true);
        }
        catch (Exception ex)
        {
            await MarkFailedAsync(execution, AgentExecutionStatus.Failed, ex.Message, now, CancellationToken.None);
            _logger.LogWarning(ex, "Falha no agente {Agent} (produção {ProductionId})", agent.Name, ctx.ProductionId);
            throw;
        }
    }

    private async Task MarkFailedAsync(AgentExecution execution, AgentExecutionStatus status, string error, DateTime startedAt, CancellationToken ct)
    {
        var finished = _clock.UtcNow;
        execution.Status = status;
        execution.ErrorMessage = TextAnalysis.Truncate(error, 2000);
        execution.FinishedAt = finished;
        execution.DurationMs = (long)Math.Max(0, (finished - startedAt).TotalMilliseconds);
        _db.SystemLogs.Add(new SystemLog
        {
            Timestamp = finished,
            Level = "Error",
            Category = "Agent",
            Message = $"Agente falhou ({status}): {TextAnalysis.Truncate(error, 500)}",
            ProductionId = execution.ProductionId,
            AgentExecutionId = execution.Id
        });
        try { await _db.SaveChangesAsync(ct); }
        catch (Exception ex) { _logger.LogError(ex, "Não foi possível registrar a falha do agente {ExecutionId}", execution.Id); }
    }
}
