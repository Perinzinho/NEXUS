using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Nexus.Api.Contracts;
using Nexus.Api.Support;
using Nexus.Application.Abstractions;
using Nexus.Application.Agents;
using Nexus.Application.Common;
using Nexus.Domain;
using Nexus.Domain.Entities;

namespace Nexus.Api.Controllers;

[ApiController]
[Route("api/researches")]
[Authorize]
public sealed class ResearchesController : ControllerBase
{
    private readonly INexusDbContext _db;
    private readonly IClock _clock;

    public ResearchesController(INexusDbContext db, IClock clock)
    {
        _db = db;
        _clock = clock;
    }

    public static object ToResearchView(Research r, IReadOnlyList<Source>? sources = null)
    {
        var claims = JsonText.ParseOrDefault<List<ResearchClaim>>(r.ClaimsJson, []) ?? [];
        return new
        {
            r.Id, r.TopicId, r.ChannelId, r.Summary,
            claims = claims.Select(c => new { kind = c.Kind.ToString(), kindLabel = KindLabel(c.Kind), c.Text, c.SourceUrl }),
            r.ReliabilityScore, status = r.Status.ToString(), r.SearchProvider, r.SynthesisProvider, r.Query, r.IsDemo, r.AccessedAt, r.CreatedAt,
            sources = (sources ?? []).Select(s => new
            {
                s.Id, s.Title, s.Url, s.Publisher, kind = s.Kind.ToString(), reliability = s.Reliability.ToString(),
                reliabilityLabel = s.Reliability switch { ReliabilityLevel.High => "Alta", ReliabilityLevel.Medium => "Média", _ => "Baixa" },
                s.PublishedAt, s.AccessedAt, s.Notes
            })
        };
    }

    public static string KindLabel(ClaimKind kind) => kind switch
    {
        ClaimKind.Fact => "Fato",
        ClaimKind.Hypothesis => "Hipótese",
        ClaimKind.Legend => "Lenda",
        ClaimKind.Speculation => "Especulação",
        _ => kind.ToString()
    };

    [HttpGet]
    public async Task<IActionResult> List([FromQuery] string? status, [FromQuery] Guid? channelId, [FromQuery] bool? isDemo,
        [FromQuery] string? q, [FromQuery] int? page, [FromQuery] int? pageSize, CancellationToken ct)
    {
        var query = _db.Researches.AsNoTracking().AsQueryable();
        if (!string.IsNullOrWhiteSpace(status) && Enum.TryParse<ResearchStatus>(status, true, out var st)) query = query.Where(r => r.Status == st);
        if (channelId is not null) query = query.Where(r => r.ChannelId == channelId);
        if (isDemo is not null) query = query.Where(r => r.IsDemo == isDemo);
        if (!string.IsNullOrWhiteSpace(q))
        {
            var needle = q.Trim();
            query = query.Where(r => EF.Functions.ILike(r.Summary, $"%{needle}%") || (r.Topic != null && EF.Functions.ILike(r.Topic.Title, $"%{needle}%")));
        }
        query = query.OrderByDescending(r => r.CreatedAt);
        var projected = query.Select(r => new
        {
            r.Id, r.TopicId, TopicTitle = r.Topic != null ? r.Topic.Title : "(sem pauta)", TopicCategory = r.Topic != null ? r.Topic.Category : ContentCategory.Curiosities,
            r.Summary, r.ReliabilityScore, Status = r.Status.ToString(), r.SearchProvider, r.SynthesisProvider, r.IsDemo, r.CreatedAt, r.AccessedAt,
            SourcesCount = r.Sources.Count
        });
        var paged = await ApiQuery.ToPagedAsync(projected, page, pageSize, ct);
        var ids = paged.Items.Select(i => i.Id).ToList();
        var claimLists = await _db.Researches.AsNoTracking().Where(r => ids.Contains(r.Id)).Select(r => new { r.Id, r.ClaimsJson }).ToListAsync(ct);
        var items = paged.Items.Select(r =>
        {
            var claims = JsonText.ParseOrDefault<List<ResearchClaim>>(claimLists.FirstOrDefault(c => c.Id == r.Id)?.ClaimsJson, []) ?? [];
            return new
            {
                r.Id, r.TopicId, r.TopicTitle, topicCategory = r.TopicCategory.ToString(), topicCategoryLabel = r.TopicCategory.PtBr(),
                r.Summary, r.ReliabilityScore, r.Status, r.SearchProvider, r.SynthesisProvider, r.IsDemo, r.CreatedAt, r.AccessedAt, r.SourcesCount,
                claimsCount = claims.Count,
                factsCount = claims.Count(c => c.Kind == ClaimKind.Fact),
                hypothesesCount = claims.Count(c => c.Kind == ClaimKind.Hypothesis),
                legendsCount = claims.Count(c => c.Kind == ClaimKind.Legend),
                speculationsCount = claims.Count(c => c.Kind == ClaimKind.Speculation)
            };
        }).Cast<object>().ToList();
        return Ok(new PagedResult<object>(items, paged.Total, paged.Page, paged.PageSize, paged.TotalPages));
    }

    [HttpGet("{id:guid}")]
    public async Task<IActionResult> Get(Guid id, CancellationToken ct)
    {
        var research = await _db.Researches.AsNoTracking().Include(r => r.Topic).FirstOrDefaultAsync(r => r.Id == id, ct) ?? throw new NotFoundException("Pesquisa não encontrada.");
        var sources = await _db.Sources.AsNoTracking().Where(s => s.ResearchId == id).OrderByDescending(s => s.Reliability).ThenBy(s => s.Title).ToListAsync(ct);
        var productions = await _db.Productions.AsNoTracking().Where(p => p.ResearchId == id).Select(p => new { p.Id, p.ReferenceCode, status = p.Status.ToString(), p.IsDemo, p.CreatedAt }).ToListAsync(ct);
        return Ok(new
        {
            research = ToResearchView(research, sources),
            topic = research.Topic is null ? null : new
            {
                research.Topic.Id, research.Topic.Title, research.Topic.Summary, category = research.Topic.Category.ToString(),
                categoryLabel = research.Topic.Category.PtBr(), status = research.Topic.Status.ToString(), research.Topic.EditorialScore, research.Topic.NarrativePotential
            },
            productions
        });
    }

    [HttpPatch("{id:guid}")]
    public async Task<IActionResult> Update(Guid id, [FromBody] UpdateResearchRequest request, CancellationToken ct)
    {
        var research = await _db.Researches.FirstOrDefaultAsync(r => r.Id == id, ct) ?? throw new NotFoundException("Pesquisa não encontrada.");
        if (request.Status is not null)
        {
            if (request.Status == ResearchStatus.Approved && research.ReliabilityScore < 20)
                throw new ContentPolicyException("Não é possível aprovar uma pesquisa sem fontes confiáveis (confiabilidade inferior a 20).");
            research.Status = request.Status.Value;
            await SyncTopicAndScriptStatusAsync(research, request.Status.Value, ct);
        }
        if (request.Summary is not null)
        {
            var summary = request.Summary.Require("resumo", 4000);
            research.Summary = summary;
            // Mantém o resumo da pauta sincronizado quando ela ainda não possui roteiro.
            if (!await _db.Scripts.AnyAsync(s => s.ResearchId == research.Id, ct))
            {
                var topic = await _db.Topics.FirstOrDefaultAsync(t => t.Id == research.TopicId, ct);
                if (topic is not null) { topic.Summary = summary; topic.UpdatedAt = _clock.UtcNow; }
            }
        }
        _db.SystemLogs.Add(new SystemLog { Timestamp = _clock.UtcNow, Level = "Information", Category = "Research", Message = $"Pesquisa {research.Id:N} atualizada manualmente{(request.Status is not null ? $" — status {research.Status}" : string.Empty)}." });
        await _db.SaveChangesAsync(ct);
        return Ok(new { research = new { research.Id, research.Summary, research.ReliabilityScore, status = research.Status.ToString(), updatedAt = _clock.UtcNow } });
    }

    private async Task SyncTopicAndScriptStatusAsync(Research research, ResearchStatus status, CancellationToken ct)
    {
        var now = _clock.UtcNow;
        var topic = await _db.Topics.FirstOrDefaultAsync(t => t.Id == research.TopicId, ct);
        if (topic is not null && topic.Status != TopicStatus.Used)
        {
            if (status == ResearchStatus.Approved) topic.Status = TopicStatus.Approved;
            else if (status == ResearchStatus.Rejected) topic.Status = TopicStatus.Rejected;
            topic.UpdatedAt = now;
        }
        var scripts = await _db.Scripts.Where(s => s.ResearchId == research.Id).ToListAsync(ct);
        foreach (var script in scripts)
        {
            if (script.Status == ScriptStatus.Used) continue;
            if (status == ResearchStatus.Approved) script.Status = ScriptStatus.Approved;
            else if (status == ResearchStatus.Rejected) script.Status = ScriptStatus.Rejected;
            script.UpdatedAt = now;
        }
    }
}
