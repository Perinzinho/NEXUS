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
[Route("api/scripts")]
[Authorize]
public sealed class ScriptsController : ControllerBase
{
    private readonly INexusDbContext _db;
    private readonly IClock _clock;

    public ScriptsController(INexusDbContext db, IClock clock)
    {
        _db = db;
        _clock = clock;
    }

    public static string NormalizeHashtags(string[]? hashtags)
    {
        if (hashtags is null) return "[]";
        var clean = hashtags
            .Select(h => (h ?? string.Empty).Trim())
            .Select(h => h.TrimStart('#'))
            .Where(h => h.Length > 0)
            .Select(h => h.Length > 40 ? h[..40] : h)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(15)
            .ToList();
        return System.Text.Json.JsonSerializer.Serialize(clean);
    }

    [HttpGet]
    public async Task<IActionResult> List([FromQuery] string? status, [FromQuery] Guid? channelId, [FromQuery] bool? isDemo,
        [FromQuery] string? q, [FromQuery] int? page, [FromQuery] int? pageSize, CancellationToken ct)
    {
        var query = _db.Scripts.AsNoTracking().AsQueryable();
        if (!string.IsNullOrWhiteSpace(status) && Enum.TryParse<ScriptStatus>(status, true, out var st)) query = query.Where(s => s.Status == st);
        if (channelId is not null) query = query.Where(s => s.ChannelId == channelId);
        if (isDemo is not null) query = query.Where(s => s.IsDemo == isDemo);
        if (!string.IsNullOrWhiteSpace(q))
        {
            var needle = q.Trim();
            query = query.Where(s => EF.Functions.ILike(s.Title, $"%{needle}%") || EF.Functions.ILike(s.Narration, $"%{needle}%"));
        }
        query = query.OrderByDescending(s => s.UpdatedAt);
        var projected = query.Select(s => new
        {
            s.Id, s.Title, s.Hook, s.Description, s.HashtagsJson, TopicTitle = s.Topic != null ? s.Topic.Title : string.Empty,
            TopicCategory = s.Topic != null ? s.Topic.Category : ContentCategory.Curiosities,
            s.ChannelId, ChannelName = s.Channel != null ? s.Channel.Name : string.Empty,
            s.EstimatedDurationSeconds, Status = s.Status.ToString(), s.CurrentVersion, s.LlmProvider, s.Model, s.IsDemo, s.CreatedAt, s.UpdatedAt,
            NarrationChars = s.Narration.Length,
            ScenesCount = _db.Scenes.Count(sc => sc.ScriptId == s.Id),
            Production = _db.Productions.Where(p => p.ScriptId == s.Id).OrderByDescending(p => p.CreatedAt)
                .Select(p => new { p.Id, p.ReferenceCode, Status = p.Status.ToString(), p.IsDemo, HasVideo = _db.Videos.Any(v => v.ProductionId == p.Id) }).FirstOrDefault()
        });
        var paged = await ApiQuery.ToPagedAsync(projected, page, pageSize, ct);
        var items = paged.Items.Select(s => new
        {
            s.Id, s.Title, s.Hook, s.Description, hashtags = RequestHelpers.ParseTags(s.HashtagsJson), s.TopicTitle,
            topicCategory = s.TopicCategory.ToString(), topicCategoryLabel = s.TopicCategory.PtBr(), s.ChannelId, s.ChannelName,
            s.EstimatedDurationSeconds, s.Status, s.CurrentVersion, s.LlmProvider, s.Model, s.IsDemo, s.CreatedAt, s.UpdatedAt, s.NarrationChars, s.ScenesCount,
            production = s.Production is null ? null : new { s.Production.Id, s.Production.ReferenceCode, s.Production.Status, s.Production.IsDemo, s.Production.HasVideo }
        }).Cast<object>().ToList();
        return Ok(new PagedResult<object>(items, paged.Total, paged.Page, paged.PageSize, paged.TotalPages));
    }

    [HttpGet("{id:guid}")]
    public async Task<IActionResult> Get(Guid id, CancellationToken ct)
    {
        var script = await _db.Scripts.AsNoTracking().Include(s => s.Topic).Include(s => s.Channel).FirstOrDefaultAsync(s => s.Id == id, ct)
                     ?? throw new NotFoundException("Roteiro não encontrado.");
        var research = await _db.Researches.AsNoTracking().FirstOrDefaultAsync(r => r.Id == script.ResearchId, ct);
        var sources = research is null ? [] : await _db.Sources.AsNoTracking().Where(s => s.ResearchId == research.Id).ToListAsync(ct);
        var versions = await _db.ScriptVersions.AsNoTracking().Where(v => v.ScriptId == id).OrderByDescending(v => v.Version).ToListAsync(ct);
        var scenes = await _db.Scenes.AsNoTracking().Where(sc => sc.ScriptId == id).OrderBy(sc => sc.Number).ToListAsync(ct);
        var production = await _db.Productions.AsNoTracking().Where(p => p.ScriptId == id).OrderByDescending(p => p.CreatedAt).FirstOrDefaultAsync(ct);
        var video = production is null ? null : await _db.Videos.AsNoTracking().FirstOrDefaultAsync(v => v.ProductionId == production.Id, ct);

        return Ok(new
        {
            script = new
            {
                script.Id, script.TopicId, script.ResearchId, script.ChannelId, script.Title, script.Hook, script.Narration, script.Description,
                hashtags = RequestHelpers.ParseTags(script.HashtagsJson), keywords = RequestHelpers.ParseTags(script.KeywordsJson),
                script.EstimatedDurationSeconds, status = script.Status.ToString(), script.CurrentVersion, script.LlmProvider, script.Model,
                script.IsDemo, script.CreatedAt, script.UpdatedAt,
                topicTitle = script.Topic?.Title, topicCategory = script.Topic?.Category.ToString(), topicCategoryLabel = script.Topic?.Category.PtBr(),
                channelName = script.Channel?.Name
            },
            research = research is null ? null : new
            {
                research.Id, research.Summary, research.ReliabilityScore, status = research.Status.ToString(), research.SearchProvider, research.SynthesisProvider,
                claims = JsonText.ParseOrDefault<List<Nexus.Application.Agents.ResearchClaim>>(research.ClaimsJson, []),
                sources = sources.Select(s => new { s.Id, s.Title, s.Url, s.Publisher, reliability = s.Reliability.ToString() })
            },
            versions = versions.Select(v => new { v.Id, v.Version, v.Title, v.ChangeNote, v.Author, v.CreatedAt, narrationChars = v.Narration.Length }),
            scenes = scenes.Select(sc => new
            {
                sc.Id, sc.Number, sc.NarrationExcerpt, sc.DurationSeconds, sc.StartSeconds, sc.EndSeconds, sc.VisualDescription, sc.ImagePrompt,
                sc.CameraMovement, sc.Transition, status = sc.Status.ToString(), sc.ImageAssetId, sc.NarrationAssetId,
                imageUrl = sc.ImageAssetId != null ? $"/api/assets/{sc.ImageAssetId}/content" : null,
                narrationUrl = sc.NarrationAssetId != null ? $"/api/assets/{sc.NarrationAssetId}/content" : null
            }),
            production = production is null ? null : new
            {
                production.Id, production.ReferenceCode, status = production.Status.ToString(), statusLabel = production.Status.PtBr(), production.IsDemo,
                production.Progress, production.RetryCount, production.MaxRetries, production.ErrorMessage, production.FailedStep, production.CreatedAt, production.CompletedAt,
                videoId = video?.Id, videoCode = video?.Code, videoQuality = video?.QualityStatus.ToString()
            }
        });
    }

    [HttpPut("{id:guid}")]
    public async Task<IActionResult> Update(Guid id, [FromBody] UpdateScriptRequest request, CancellationToken ct)
    {
        var script = await _db.Scripts.FirstOrDefaultAsync(s => s.Id == id, ct) ?? throw new NotFoundException("Roteiro não encontrado.");
        if (request.Title is not null) script.Title = request.Title.Require("título", 220);
        if (request.Hook is not null) script.Hook = request.Hook.Optional(1200) ?? string.Empty;
        if (request.Description is not null) script.Description = request.Description.Optional(2500) ?? string.Empty;
        if (request.Hashtags is not null) script.HashtagsJson = NormalizeHashtags(request.Hashtags);
        if (request.Narration is not null)
        {
            var narration = request.Narration.Require("narração", 12000);
            if (narration.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length < 10)
                throw new ValidationException("A narração é curta demais (mínimo de 10 palavras).");
            var sensational = TextAnalysis.FindSensationalism(narration);
            if (sensational.Count > 0)
                throw new ContentPolicyException($"A narração contém termos sensacionalistas não permitidos pela política editorial: {string.Join(", ", sensational)}.");
            script.Narration = narration;
            script.EstimatedDurationSeconds = Script.EstimateDurationSeconds(narration);
        }

        var now = _clock.UtcNow;
        script.CurrentVersion++;
        script.Status = ScriptStatus.Draft;
        script.UpdatedAt = now;
        _db.ScriptVersions.Add(new ScriptVersion
        {
            ScriptId = script.Id,
            Version = script.CurrentVersion,
            Title = script.Title,
            Hook = script.Hook,
            Narration = script.Narration,
            Description = script.Description,
            ChangeNote = request.ChangeNote.Optional(300) ?? "Edição manual do roteiro",
            Author = User.DisplayName(),
            CreatedAt = now
        });
        _db.SystemLogs.Add(new SystemLog { Timestamp = now, Level = "Information", Category = "Scripts", Message = $"Roteiro \"{script.Title}\" editado manualmente (versão {script.CurrentVersion})." });
        await _db.SaveChangesAsync(ct);

        var hasVideo = await _db.Productions.Where(p => p.ScriptId == id).AnyAsync(p => _db.Videos.Any(v => v.ProductionId == p.Id), ct);
        return Ok(new
        {
            script = new
            {
                script.Id, script.Title, script.Hook, script.Narration, script.Description, hashtags = RequestHelpers.ParseTags(script.HashtagsJson),
                script.EstimatedDurationSeconds, status = script.Status.ToString(), script.CurrentVersion, script.UpdatedAt
            },
            warning = hasVideo ? "Este roteiro já originou um vídeo renderizado. As edições valem para novas versões/novas produções; para regenerar o vídeo atual, inicie uma nova produção com o tema." : null
        });
    }

    [HttpPost("{id:guid}/restore/{version:int}")]
    public async Task<IActionResult> Restore(Guid id, int version, CancellationToken ct)
    {
        var script = await _db.Scripts.FirstOrDefaultAsync(s => s.Id == id, ct) ?? throw new NotFoundException("Roteiro não encontrado.");
        var target = await _db.ScriptVersions.AsNoTracking().FirstOrDefaultAsync(v => v.ScriptId == id && v.Version == version, ct)
                     ?? throw new NotFoundException($"Versão {version} não encontrada.");
        var now = _clock.UtcNow;
        script.Title = target.Title;
        script.Hook = target.Hook;
        script.Narration = target.Narration;
        script.Description = target.Description;
        script.EstimatedDurationSeconds = Script.EstimateDurationSeconds(target.Narration);
        script.CurrentVersion++;
        script.Status = ScriptStatus.Draft;
        script.UpdatedAt = now;
        _db.ScriptVersions.Add(new ScriptVersion
        {
            ScriptId = script.Id,
            Version = script.CurrentVersion,
            Title = script.Title,
            Hook = script.Hook,
            Narration = script.Narration,
            Description = script.Description,
            ChangeNote = $"Restaurado a partir da versão {version}",
            Author = User.DisplayName(),
            CreatedAt = now
        });
        _db.SystemLogs.Add(new SystemLog { Timestamp = now, Level = "Information", Category = "Scripts", Message = $"Roteiro \"{script.Title}\": versão {version} restaurada como versão {script.CurrentVersion}." });
        await _db.SaveChangesAsync(ct);
        return Ok(new { message = $"Versão {version} restaurada como versão {script.CurrentVersion}.", currentVersion = script.CurrentVersion });
    }

    [HttpPost("{id:guid}/status")]
    public async Task<IActionResult> SetStatus(Guid id, [FromBody] ScriptStatusRequest request, CancellationToken ct)
    {
        var script = await _db.Scripts.FirstOrDefaultAsync(s => s.Id == id, ct) ?? throw new NotFoundException("Roteiro não encontrado.");
        if (request.Status == ScriptStatus.Used) throw new ValidationException("O status 'Usado' é atribuído automaticamente pelo pipeline.");
        script.Status = request.Status;
        script.UpdatedAt = _clock.UtcNow;
        await _db.SaveChangesAsync(ct);
        return Ok(new { status = script.Status.ToString() });
    }
}
