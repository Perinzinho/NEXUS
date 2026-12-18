using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Nexus.Api.Contracts;
using Nexus.Api.Support;
using Nexus.Application.Abstractions;
using Nexus.Application.Common;
using Nexus.Domain;
using Nexus.Domain.Entities;

namespace Nexus.Api.Controllers;

[ApiController]
[Route("api/agents")]
[Authorize]
public sealed class AgentsController : ControllerBase
{
    private readonly INexusDbContext _db;
    private readonly IClock _clock;

    public AgentsController(INexusDbContext db, IClock clock)
    {
        _db = db;
        _clock = clock;
    }

    public static string TypeLabel(AgentType type) => type switch
    {
        AgentType.Research => "Pesquisa",
        AgentType.Script => "Roteiro",
        AgentType.ArtDirector => "Direção de arte",
        AgentType.Voice => "Voz",
        AgentType.Video => "Produção de vídeo",
        AgentType.QualityControl => "Controle de qualidade",
        AgentType.Publisher => "Publicação",
        AgentType.Analytics => "Coleta de métricas",
        AgentType.Analyst => "Análise e recomendações",
        _ => type.ToString()
    };

    [HttpGet]
    public async Task<IActionResult> List(CancellationToken ct)
    {
        var agents = await _db.Agents.AsNoTracking().OrderBy(a => a.Type).ToListAsync(ct);
        var ids = agents.Select(a => a.Id).ToList();
        var execs = await _db.AgentExecutions.AsNoTracking().Where(e => ids.Contains(e.AgentId))
            .Select(e => new { e.AgentId, e.Status, e.CostUsd, e.DurationMs, e.StartedAt, e.FinishedAt }).ToListAsync(ct);

        var items = agents.Select(a =>
        {
            var mine = execs.Where(e => e.AgentId == a.Id).ToList();
            var succeeded = mine.Count(e => e.Status == AgentExecutionStatus.Succeeded);
            var failed = mine.Count(e => e.Status is AgentExecutionStatus.Failed or AgentExecutionStatus.TimedOut);
            var durations = mine.Where(e => e.FinishedAt != null).Select(e => e.DurationMs).OrderBy(d => d).ToList();
            return new
            {
                a.Id, type = a.Type.ToString(), typeLabel = TypeLabel(a.Type), a.Name, a.Description, a.Provider, a.Model,
                a.IsEnabled, a.MaxRetries, a.TimeoutSeconds, a.Temperature, a.SystemPrompt, a.LastRunAt, a.ConfigJson, a.CreatedAt, a.UpdatedAt,
                stats = new
                {
                    executions = mine.Count,
                    succeeded,
                    failed,
                    running = mine.Count(e => e.Status == AgentExecutionStatus.Running),
                    successRate = succeeded + failed > 0 ? Math.Round(succeeded * 100.0 / (succeeded + failed), 1) : (double?)null,
                    totalCostUsd = mine.Sum(e => e.CostUsd),
                    avgDurationMs = durations.Count > 0 ? (long)durations.Average() : (long?)null
                }
            };
        }).ToList();

        // Provedores sugeridos por tipo de agente (para o formulário de configuração).
        return Ok(new
        {
            items,
            providerOptions = new Dictionary<string, string[]>
            {
                ["llm"] = ["auto", "openai", "anthropic", "ollama"],
                ["research"] = ["auto", "wikipedia", "tavily", "brave"],
                ["voice"] = ["auto", "elevenlabs", "openai"],
                ["image"] = ["auto", "openai", "stability"],
                ["fixed"] = ["auto"]
            }
        });
    }

    [HttpGet("{id:guid}")]
    public async Task<IActionResult> Get(Guid id, CancellationToken ct)
    {
        var a = await _db.Agents.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException("Agente não encontrado.");
        return Ok(new
        {
            agent = new
            {
                a.Id, type = a.Type.ToString(), typeLabel = TypeLabel(a.Type), a.Name, a.Description, a.Provider, a.Model,
                a.IsEnabled, a.MaxRetries, a.TimeoutSeconds, a.Temperature, a.SystemPrompt, a.LastRunAt, a.ConfigJson, a.CreatedAt, a.UpdatedAt
            }
        });
    }

    [HttpPut("{id:guid}")]
    public async Task<IActionResult> Update(Guid id, [FromBody] UpdateAgentRequest request, CancellationToken ct)
    {
        var agent = await _db.Agents.FirstOrDefaultAsync(a => a.Id == id, ct) ?? throw new NotFoundException("Agente não encontrado.");
        if (request.Provider is not null)
        {
            var provider = request.Provider.Trim().ToLowerInvariant();
            if (provider.Length is 0 or > 64) throw new ValidationException("Provedor inválido.");
            agent.Provider = provider;
        }
        if (request.Model is not null) agent.Model = request.Model.Optional(160) ?? string.Empty;
        if (request.IsEnabled is not null) agent.IsEnabled = request.IsEnabled.Value;
        if (request.MaxRetries is not null) agent.MaxRetries = request.MaxRetries.Value.Between(0, 10, "tentativas");
        if (request.TimeoutSeconds is not null) agent.TimeoutSeconds = request.TimeoutSeconds.Value.Between(5, 3600, "tempo limite");
        if (request.Temperature is not null)
        {
            var t = request.Temperature.Value;
            if (double.IsNaN(t) || t < 0 || t > 2) throw new ValidationException("A temperatura deve estar entre 0 e 2.");
            agent.Temperature = Math.Round(t, 2);
        }
        if (request.SystemPrompt is not null) agent.SystemPrompt = request.SystemPrompt.Optional(8000);
        agent.UpdatedAt = _clock.UtcNow;

        var changed = new List<string>();
        if (request.Provider is not null) changed.Add($"provedor={agent.Provider}");
        if (request.Model is not null) changed.Add($"modelo={(agent.Model.Length == 0 ? "(padrão do provedor)" : agent.Model)}");
        if (request.IsEnabled is not null) changed.Add(agent.IsEnabled ? "ativado" : "desativado");
        if (request.MaxRetries is not null) changed.Add($"tentativas={agent.MaxRetries}");
        if (request.TimeoutSeconds is not null) changed.Add($"timeout={agent.TimeoutSeconds}s");
        if (request.Temperature is not null) changed.Add($"temperatura={agent.Temperature.ToString(System.Globalization.CultureInfo.InvariantCulture)}");
        if (request.SystemPrompt is not null) changed.Add("prompt de sistema atualizado");

        _db.SystemLogs.Add(new SystemLog
        {
            Timestamp = agent.UpdatedAt, Level = "Information", Category = "Agents",
            Message = $"Agente \"{agent.Name}\" atualizado: {(changed.Count > 0 ? string.Join(", ", changed) : "sem alterações")}."
        });
        await _db.SaveChangesAsync(ct);
        return Ok(new
        {
            agent = new
            {
                agent.Id, type = agent.Type.ToString(), typeLabel = TypeLabel(agent.Type), agent.Name, agent.Description, agent.Provider, agent.Model,
                agent.IsEnabled, agent.MaxRetries, agent.TimeoutSeconds, agent.Temperature, agent.SystemPrompt, agent.LastRunAt, agent.UpdatedAt
            }
        });
    }

    [HttpGet("executions")]
    public async Task<IActionResult> Executions([FromQuery] Guid? agentId, [FromQuery] Guid? productionId, [FromQuery] string? status, [FromQuery] string? q,
        [FromQuery] int? page, [FromQuery] int? pageSize, CancellationToken ct)
    {
        var query = _db.AgentExecutions.AsNoTracking().AsQueryable();
        if (agentId is not null) query = query.Where(e => e.AgentId == agentId);
        if (productionId is not null) query = query.Where(e => e.ProductionId == productionId);
        if (!string.IsNullOrWhiteSpace(status) && Enum.TryParse<AgentExecutionStatus>(status, true, out var st)) query = query.Where(e => e.Status == st);
        if (!string.IsNullOrWhiteSpace(q))
        {
            var needle = q.Trim();
            query = query.Where(e => EF.Functions.ILike(e.InputSummary, $"%{needle}%") || EF.Functions.ILike(e.OutputSummary, $"%{needle}%"));
        }
        query = query.OrderByDescending(e => e.StartedAt);
        var projected = query.Select(e => new
        {
            e.Id, e.AgentId,
            AgentName = _db.Agents.Where(a => a.Id == e.AgentId).Select(a => a.Name).FirstOrDefault() ?? "Agente",
            AgentType = _db.Agents.Where(a => a.Id == e.AgentId).Select(a => (AgentType?)a.Type).FirstOrDefault(),
            e.ProductionId,
            ProductionRef = e.ProductionId == null ? null : _db.Productions.Where(p => p.Id == e.ProductionId).Select(p => p.ReferenceCode).FirstOrDefault(),
            e.Status, e.InputSummary, e.OutputSummary, e.ErrorMessage, e.TokensIn, e.TokensOut, e.CostUsd, e.Attempt, e.StartedAt, e.FinishedAt, e.DurationMs
        });
        var paged = await ApiQuery.ToPagedAsync(projected, page, pageSize, ct);
        var items = paged.Items.Select(e => new
        {
            e.Id, e.AgentId, e.AgentName, agentType = e.AgentType?.ToString(), agentTypeLabel = e.AgentType is null ? null : TypeLabel(e.AgentType.Value),
            e.ProductionId, e.ProductionRef, status = e.Status.ToString(), statusLabel = ExecutionStatusLabel(e.Status),
            e.InputSummary, e.OutputSummary, e.ErrorMessage, e.TokensIn, e.TokensOut, e.CostUsd, e.Attempt, e.StartedAt, e.FinishedAt, e.DurationMs
        }).Cast<object>().ToList();
        return Ok(new PagedResult<object>(items, paged.Total, paged.Page, paged.PageSize, paged.TotalPages));
    }

    private static string ExecutionStatusLabel(AgentExecutionStatus status) => status switch
    {
        AgentExecutionStatus.Running => "Em execução",
        AgentExecutionStatus.Succeeded => "Concluída",
        AgentExecutionStatus.Failed => "Falhou",
        AgentExecutionStatus.Cancelled => "Cancelada",
        AgentExecutionStatus.TimedOut => "Tempo esgotado",
        _ => status.ToString()
    };
}
