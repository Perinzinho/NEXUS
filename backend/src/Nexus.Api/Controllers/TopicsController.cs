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
[Route("api/topics")]
[Authorize]
public sealed class TopicsController : ControllerBase
{
    private readonly INexusDbContext _db;
    private readonly IClock _clock;

    public TopicsController(INexusDbContext db, IClock clock)
    {
        _db = db;
        _clock = clock;
    }

    [HttpGet]
    public async Task<IActionResult> List([FromQuery] string? status, [FromQuery] string? category, [FromQuery] string? q, [FromQuery] Guid? channelId,
        [FromQuery] bool? isDemo, [FromQuery] int? page, [FromQuery] int? pageSize, CancellationToken ct)
    {
        var query = _db.Topics.AsNoTracking().AsQueryable();
        if (!string.IsNullOrWhiteSpace(status) && Enum.TryParse<TopicStatus>(status, true, out var st)) query = query.Where(t => t.Status == st);
        if (!string.IsNullOrWhiteSpace(category) && Enum.TryParse<ContentCategory>(category, true, out var cat)) query = query.Where(t => t.Category == cat);
        if (channelId is not null) query = query.Where(t => t.ChannelId == channelId);
        if (isDemo is not null) query = query.Where(t => t.IsDemo == isDemo);
        if (!string.IsNullOrWhiteSpace(q))
        {
            var needle = q.Trim();
            query = query.Where(t => EF.Functions.ILike(t.Title, $"%{needle}%") || EF.Functions.ILike(t.Summary, $"%{needle}%"));
        }

        query = query.OrderByDescending(t => t.CreatedAt);
        var projected = query.Select(t => new
        {
            t.Id, t.Title, t.Summary, TCategory = t.Category, t.KeywordsJson,
            t.EditorialScore, t.NarrativePotential, TStatus = t.Status, t.IsDemo,
            t.ChannelId, ChannelName = t.Channel != null ? t.Channel.Name : null, t.CreatedAt, t.UpdatedAt, t.UsedAt,
            Research = _db.Researches.Where(r => r.TopicId == t.Id).Select(r => new
            {
                r.Id, r.ReliabilityScore, RStatus = r.Status, r.SearchProvider, r.SynthesisProvider, r.IsDemo,
                SourcesCount = r.Sources.Count
            }).FirstOrDefault()
        });

        var paged = await ApiQuery.ToPagedAsync(projected, page, pageSize, ct);
        var items = paged.Items.Select(t => new
        {
            t.Id, t.Title, t.Summary, category = t.TCategory.ToString(), categoryLabel = t.TCategory.PtBr(), keywords = RequestHelpers.ParseTags(t.KeywordsJson),
            t.EditorialScore, t.NarrativePotential, status = t.TStatus.ToString(), statusLabel = t.TStatus.ToString(), t.IsDemo, t.ChannelId, t.ChannelName, t.CreatedAt, t.UpdatedAt, t.UsedAt,
            research = t.Research is null ? null : new
            {
                t.Research.Id, reliabilityScore = t.Research.ReliabilityScore, status = t.Research.RStatus.ToString(), searchProvider = t.Research.SearchProvider,
                synthesisProvider = t.Research.SynthesisProvider, isDemo = t.Research.IsDemo, sourcesCount = t.Research.SourcesCount
            }
        }).ToList();
        return Ok(new PagedResult<object>(items.Cast<object>().ToList(), paged.Total, paged.Page, paged.PageSize, paged.TotalPages));
    }

    [HttpGet("{id:guid}")]
    public async Task<IActionResult> Get(Guid id, CancellationToken ct)
    {
        var topic = await _db.Topics.AsNoTracking().Include(t => t.Channel).FirstOrDefaultAsync(t => t.Id == id, ct) ?? throw new NotFoundException("Pauta não encontrada.");
        var research = await _db.Researches.AsNoTracking().FirstOrDefaultAsync(r => r.TopicId == id, ct);
        var scriptIds = await _db.Scripts.AsNoTracking().Where(s => s.TopicId == id).Select(s => new { s.Id, s.Title, s.Status, s.CurrentVersion, s.CreatedAt }).ToListAsync(ct);
        var productions = await _db.Productions.AsNoTracking().Where(p => p.TopicId == id).Select(p => new { p.Id, p.ReferenceCode, p.Status, p.IsDemo, p.CreatedAt }).ToListAsync(ct);
        return Ok(new
        {
            topic = new
            {
                topic.Id, topic.Title, topic.Summary, category = topic.Category.ToString(), categoryLabel = topic.Category.PtBr(),
                keywords = RequestHelpers.ParseTags(topic.KeywordsJson), topic.EditorialScore, topic.NarrativePotential,
                status = topic.Status.ToString(), topic.IsDemo, topic.ChannelId, channelName = topic.Channel?.Name, topic.CreatedAt, topic.UpdatedAt, topic.UsedAt
            },
            research = research is null ? null : ResearchesController.ToResearchView(research),
            scripts = scriptIds.Select(s => new { s.Id, s.Title, status = s.Status.ToString(), s.CurrentVersion, s.CreatedAt }),
            productions = productions.Select(p => new { p.Id, p.ReferenceCode, status = p.Status.ToString(), p.IsDemo, p.CreatedAt })
        });
    }

    [HttpPost]
    public async Task<IActionResult> Create([FromBody] CreateTopicRequest request, CancellationToken ct)
    {
        var title = request.Title.Require("título", 200);
        var normalized = TextAnalysis.Normalize(title);
        if (normalized.Length == 0) throw new ValidationException("Título inválido.");
        if (await _db.Topics.AnyAsync(t => t.NormalizedTitle == normalized, ct))
            throw new ConflictException("Já existe uma pauta com este título (duplicidade).");
        if (request.ChannelId is Guid cid && !await _db.Channels.AnyAsync(c => c.Id == cid, ct))
            throw new ValidationException("Canal informado não existe.");

        var now = _clock.UtcNow;
        var topic = new Topic
        {
            Title = title,
            NormalizedTitle = normalized,
            Summary = request.Summary.Optional(4000) ?? string.Empty,
            Category = request.Category ?? ContentCategory.Curiosities,
            KeywordsJson = RequestHelpers.NormalizeTags(request.Keywords, 12),
            EditorialScore = 50,
            NarrativePotential = 50,
            Status = TopicStatus.Proposed,
            IsDemo = false,
            ChannelId = request.ChannelId,
            CreatedAt = now,
            UpdatedAt = now
        };
        _db.Topics.Add(topic);
        _db.SystemLogs.Add(new SystemLog { Timestamp = now, Level = "Information", Category = "Topics", Message = $"Pauta criada manualmente: {topic.Title}." });
        await _db.SaveChangesAsync(ct);
        return CreatedAtAction(nameof(Get), new { id = topic.Id }, new
        {
            topic = new
            {
                topic.Id, topic.Title, topic.Summary, category = topic.Category.ToString(), categoryLabel = topic.Category.PtBr(),
                keywords = RequestHelpers.ParseTags(topic.KeywordsJson), topic.EditorialScore, topic.NarrativePotential,
                status = topic.Status.ToString(), topic.IsDemo, topic.ChannelId, topic.CreatedAt, topic.UpdatedAt
            }
        });
    }

    [HttpPatch("{id:guid}")]
    public async Task<IActionResult> Update(Guid id, [FromBody] UpdateTopicRequest request, CancellationToken ct)
    {
        var topic = await _db.Topics.FirstOrDefaultAsync(t => t.Id == id, ct) ?? throw new NotFoundException("Pauta não encontrada.");
        if (request.Title is not null)
        {
            var title = request.Title.Require("título", 200);
            var normalized = TextAnalysis.Normalize(title);
            if (await _db.Topics.AnyAsync(t => t.NormalizedTitle == normalized && t.Id != id, ct))
                throw new ConflictException("Já existe uma pauta com este título.");
            topic.Title = title;
            topic.NormalizedTitle = normalized;
        }
        if (request.Summary is not null) topic.Summary = request.Summary.Optional(4000) ?? string.Empty;
        if (request.Category is not null) topic.Category = request.Category.Value;
        if (request.Keywords is not null) topic.KeywordsJson = RequestHelpers.NormalizeTags(request.Keywords, 12);
        if (request.Status is not null)
        {
            if (request.Status == TopicStatus.Used) throw new ValidationException("O status 'Usada' é atribuído automaticamente pelo pipeline.");
            topic.Status = request.Status.Value;
        }
        topic.UpdatedAt = _clock.UtcNow;
        await _db.SaveChangesAsync(ct);
        return Ok(new { topic = new { topic.Id, topic.Title, topic.Summary, category = topic.Category.ToString(), keywords = RequestHelpers.ParseTags(topic.KeywordsJson), status = topic.Status.ToString(), topic.UpdatedAt } });
    }

    [HttpDelete("{id:guid}")]
    public async Task<IActionResult> Delete(Guid id, CancellationToken ct)
    {
        var topic = await _db.Topics.FirstOrDefaultAsync(t => t.Id == id, ct) ?? throw new NotFoundException("Pauta não encontrada.");
        if (await _db.Researches.AnyAsync(r => r.TopicId == id, ct) || await _db.Scripts.AnyAsync(s => s.TopicId == id, ct) || await _db.Productions.AnyAsync(p => p.TopicId == id, ct))
            throw new ConflictException("Não é possível excluir uma pauta que já possui pesquisa, roteiro ou produção vinculados (histórico/auditoria).");
        _db.Topics.Remove(topic);
        await _db.SaveChangesAsync(ct);
        return Ok(new { message = "Pauta excluída." });
    }
}
