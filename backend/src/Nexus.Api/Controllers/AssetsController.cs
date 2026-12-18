using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Nexus.Api.Support;
using Nexus.Application.Abstractions;
using Nexus.Application.Common;

namespace Nexus.Api.Controllers;

[ApiController]
[Route("api/assets")]
[Authorize]
public sealed class AssetsController : ControllerBase
{
    private readonly INexusDbContext _db;
    private readonly IStorageService _storage;

    public AssetsController(INexusDbContext db, IStorageService storage)
    {
        _db = db;
        _storage = storage;
    }

    /// <summary>Conteúdo binário do ativo (imagem de cena, narração, trilha, legenda). Público para permitir tags img/audio/video do dashboard.</summary>
    [HttpGet("{id:guid}/content")]
    [AllowAnonymous]
    public async Task<IActionResult> Content(Guid id, CancellationToken ct)
    {
        var asset = await _db.Assets.AsNoTracking().FirstOrDefaultAsync(a => a.Id == id, ct) ?? throw new NotFoundException("Ativo não encontrado.");
        if (string.IsNullOrWhiteSpace(asset.RelativePath)) throw new NotFoundException("Ativo sem arquivo registrado.");
        var absolute = _storage.GetAbsolutePath(asset.RelativePath);
        if (!System.IO.File.Exists(absolute)) throw new NotFoundException("Arquivo do ativo não encontrado no armazenamento local.");
        var contentType = string.IsNullOrWhiteSpace(asset.MimeType) ? "application/octet-stream" : asset.MimeType;
        return PhysicalFile(absolute, contentType, enableRangeProcessing: true);
    }

    /// <summary>Lista metadados dos ativos de uma produção (imagens, narrações, trilha, legendas e vídeo).</summary>
    [HttpGet]
    public async Task<IActionResult> List([FromQuery] Guid? productionId, [FromQuery] Guid? channelId, [FromQuery] string? kind, [FromQuery] int? page, [FromQuery] int? pageSize, CancellationToken ct)
    {
        var query = _db.Assets.AsNoTracking().AsQueryable();
        if (productionId is not null) query = query.Where(a => a.ProductionId == productionId);
        if (channelId is not null) query = query.Where(a => a.ChannelId == channelId);
        if (!string.IsNullOrWhiteSpace(kind) && Enum.TryParse<Nexus.Domain.AssetKind>(kind, true, out var k)) query = query.Where(a => a.Kind == k);
        query = query.OrderByDescending(a => a.CreatedAt);
        var paged = await ApiQuery.ToPagedAsync(query.Select(a => new
        {
            a.Id, a.ProductionId, a.ChannelId, kind = a.Kind.ToString(), a.FileName, a.MimeType, a.SizeBytes, a.Width, a.Height, a.DurationSeconds,
            a.Provider, a.IsDemo, a.License, a.CopyrightNote, a.Sha256, a.CreatedAt, url = $"/api/assets/{a.Id}/content"
        }), page, pageSize, ct);
        return Ok(paged);
    }
}
