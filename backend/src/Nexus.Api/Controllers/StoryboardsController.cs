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
[Route("api/storyboards")]
[Authorize]
public sealed class StoryboardsController : ControllerBase
{
    private static readonly string[] AllowedMovements = ["zoom-in", "zoom-out", "pan-left", "pan-right", "pan-up", "pan-down"];
    private static readonly string[] AllowedTransitions = ["fade", "cut", "slide", "wipe", "zoom"];

    private readonly INexusDbContext _db;
    private readonly IClock _clock;

    public StoryboardsController(INexusDbContext db, IClock clock)
    {
        _db = db;
        _clock = clock;
    }

    [HttpGet]
    public async Task<IActionResult> List([FromQuery] Guid? channelId, [FromQuery] bool? isDemo, [FromQuery] string? q,
        [FromQuery] int? page, [FromQuery] int? pageSize, CancellationToken ct)
    {
        var scriptIds = _db.Scenes.AsNoTracking().Select(s => s.ScriptId).Distinct();
        var query = _db.Scripts.AsNoTracking().Where(s => scriptIds.Contains(s.Id));
        if (channelId is not null) query = query.Where(s => s.ChannelId == channelId);
        if (isDemo is not null) query = query.Where(s => s.IsDemo == isDemo);
        if (!string.IsNullOrWhiteSpace(q))
        {
            var needle = q.Trim();
            query = query.Where(s => EF.Functions.ILike(s.Title, $"%{needle}%"));
        }
        query = query.OrderByDescending(s => s.UpdatedAt);
        var projected = query.Select(s => new
        {
            ScriptId = s.Id, ScriptTitle = s.Title, s.ChannelId, ChannelName = s.Channel != null ? s.Channel.Name : string.Empty,
            TopicCategory = s.Topic != null ? s.Topic.Category : ContentCategory.Curiosities,
            SStatus = s.Status, s.IsDemo, s.UpdatedAt,
            SceneCount = _db.Scenes.Count(sc => sc.ScriptId == s.Id),
            ImagesReady = _db.Scenes.Count(sc => sc.ScriptId == s.Id && sc.Status == SceneStatus.ImageReady),
            NarrationsReady = _db.Scenes.Count(sc => sc.ScriptId == s.Id && sc.NarrationAssetId != null),
            TotalDurationSeconds = _db.Scenes.Where(sc => sc.ScriptId == s.Id).Sum(sc => (double?)sc.DurationSeconds) ?? 0,
            Production = _db.Productions.Where(p => p.ScriptId == s.Id).OrderByDescending(p => p.CreatedAt)
                .Select(p => new { p.Id, p.ReferenceCode, PStatus = p.Status, p.Progress, p.IsDemo }).FirstOrDefault()
        });
        var paged = await ApiQuery.ToPagedAsync(projected, page, pageSize, ct);
        var items = paged.Items.Select(x => new
        {
            x.ScriptId, x.ScriptTitle, x.ChannelId, x.ChannelName, topicCategory = x.TopicCategory.ToString(), topicCategoryLabel = x.TopicCategory.PtBr(),
            status = x.SStatus.ToString(), x.IsDemo, x.UpdatedAt, x.SceneCount, x.ImagesReady, x.NarrationsReady, x.TotalDurationSeconds,
            production = x.Production is null ? null : new
            {
                x.Production.Id, x.Production.ReferenceCode, status = x.Production.PStatus.ToString(), statusLabel = x.Production.PStatus.PtBr(), x.Production.Progress, x.Production.IsDemo
            }
        }).Cast<object>().ToList();
        return Ok(new PagedResult<object>(items, paged.Total, paged.Page, paged.PageSize, paged.TotalPages));
    }

    [HttpGet("{scriptId:guid}")]
    public async Task<IActionResult> Get(Guid scriptId, CancellationToken ct)
    {
        var script = await _db.Scripts.AsNoTracking().Include(s => s.Topic).Include(s => s.Channel).FirstOrDefaultAsync(s => s.Id == scriptId, ct)
                     ?? throw new NotFoundException("Roteiro não encontrado.");
        var scenes = await _db.Scenes.AsNoTracking().Where(s => s.ScriptId == scriptId).OrderBy(s => s.Number).ToListAsync(ct);
        var assetIds = scenes.SelectMany(s => new[] { s.ImageAssetId, s.NarrationAssetId }).Where(id => id != null).Select(id => id!.Value).Distinct().ToList();
        var assets = await _db.Assets.AsNoTracking().Where(a => assetIds.Contains(a.Id)).ToDictionaryAsync(a => a.Id, ct);
        var production = await _db.Productions.AsNoTracking().Where(p => p.ScriptId == scriptId).OrderByDescending(p => p.CreatedAt).FirstOrDefaultAsync(ct);
        var video = production is null ? null : await _db.Videos.AsNoTracking().FirstOrDefaultAsync(v => v.ProductionId == production.Id, ct);

        object? AssetView(Guid? assetId)
        {
            if (assetId is null || !assets.TryGetValue(assetId.Value, out var a)) return null;
            return new
            {
                a.Id, a.Kind, a.FileName, a.MimeType, a.Width, a.Height, a.DurationSeconds, a.Provider, a.IsDemo, a.License, a.CopyrightNote,
                url = $"/api/assets/{a.Id}/content"
            };
        }

        return Ok(new
        {
            script = new
            {
                script.Id, script.Title, script.Hook, script.Description, script.EstimatedDurationSeconds, script.Narration,
                status = script.Status.ToString(), script.IsDemo, script.UpdatedAt,
                topicTitle = script.Topic?.Title, topicCategory = script.Topic?.Category.ToString(), topicCategoryLabel = script.Topic?.Category.PtBr(),
                channelId = script.ChannelId, channelName = script.Channel?.Name
            },
            production = production is null ? null : new
            {
                production.Id, production.ReferenceCode, status = production.Status.ToString(), statusLabel = production.Status.PtBr(), production.Progress,
                production.IsDemo, production.RetryCount, production.RemediationCount, production.ErrorMessage, production.FailedStep, videoId = video?.Id
            },
            scenes = scenes.Select(s => new
            {
                s.Id, s.Number, s.NarrationExcerpt, s.DurationSeconds, s.StartSeconds, s.EndSeconds, s.VisualDescription, s.ImagePrompt,
                s.CameraMovement, s.Transition, s.EffectsJson, status = s.Status.ToString(), s.ImageAssetId, s.NarrationAssetId,
                image = AssetView(s.ImageAssetId), narration = AssetView(s.NarrationAssetId), s.UpdatedAt
            }),
            allowedMovements = AllowedMovements,
            allowedTransitions = AllowedTransitions,
            video = video is null ? null : new { video.Id, video.Code, qualityStatus = video.QualityStatus.ToString(), video.DurationSeconds, createdAt = video.CreatedAt }
        });
    }

    [HttpPatch("{scriptId:guid}/scenes/{sceneId:guid}")]
    public async Task<IActionResult> UpdateScene(Guid scriptId, Guid sceneId, [FromBody] UpdateSceneRequest request, CancellationToken ct)
    {
        var scene = await _db.Scenes.FirstOrDefaultAsync(s => s.Id == sceneId && s.ScriptId == scriptId, ct) ?? throw new NotFoundException("Cena não encontrada neste storyboard.");
        if (request.NarrationExcerpt is not null)
        {
            var excerpt = request.NarrationExcerpt.Require("trecho da narração", 3000);
            scene.NarrationExcerpt = excerpt;
        }
        if (request.VisualDescription is not null) scene.VisualDescription = request.VisualDescription.Require("descrição visual", 2000);
        if (request.ImagePrompt is not null) scene.ImagePrompt = request.ImagePrompt.Require("prompt de imagem", 2000);
        if (request.CameraMovement is not null)
        {
            var movement = request.CameraMovement.Trim().ToLowerInvariant();
            if (!AllowedMovements.Contains(movement)) throw new ValidationException($"Movimento de câmera inválido. Use: {string.Join(", ", AllowedMovements)}.");
            scene.CameraMovement = movement;
        }
        if (request.Transition is not null)
        {
            var transition = request.Transition.Trim().ToLowerInvariant();
            if (!AllowedTransitions.Contains(transition)) throw new ValidationException($"Transição inválida. Use: {string.Join(", ", AllowedTransitions)}.");
            scene.Transition = transition;
        }
        if (request.DurationSeconds is not null)
        {
            var duration = request.DurationSeconds.Value;
            if (double.IsNaN(duration) || double.IsInfinity(duration) || duration < 1.0 || duration > 40.0)
                throw new ValidationException("A duração da cena deve estar entre 1 e 40 segundos.");
            scene.DurationSeconds = Math.Round(duration, 3);
        }
        scene.UpdatedAt = _clock.UtcNow;

        // Recalcula a linha do tempo (início/fim) para manter o storyboard consistente.
        var all = await _db.Scenes.Where(s => s.ScriptId == scriptId).OrderBy(s => s.Number).ToListAsync(ct);
        var cursor = 0.0;
        foreach (var item in all)
        {
            item.StartSeconds = Math.Round(cursor, 3);
            cursor += item.DurationSeconds;
            item.EndSeconds = Math.Round(cursor, 3);
        }
        _db.SystemLogs.Add(new SystemLog { Timestamp = _clock.UtcNow, Level = "Information", Category = "Storyboard", Message = $"Cena {scene.Number} do storyboard {scriptId:N} editada manualmente." });
        await _db.SaveChangesAsync(ct);
        return Ok(new
        {
            scene = new
            {
                scene.Id, scene.Number, scene.NarrationExcerpt, scene.DurationSeconds, scene.StartSeconds, scene.EndSeconds,
                scene.VisualDescription, scene.ImagePrompt, scene.CameraMovement, scene.Transition, status = scene.Status.ToString(), scene.UpdatedAt
            },
            totalDurationSeconds = Math.Round(cursor, 3)
        });
    }
}
