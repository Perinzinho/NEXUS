using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Nexus.Api.Support;
using Nexus.Application.Abstractions;

namespace Nexus.Api.Controllers;

[ApiController]
[Route("api/logs")]
[Authorize]
public sealed class LogsController : ControllerBase
{
    private readonly INexusDbContext _db;

    public LogsController(INexusDbContext db) => _db = db;

    [HttpGet]
    public async Task<IActionResult> List([FromQuery] string? level, [FromQuery] string? category, [FromQuery] Guid? productionId, [FromQuery] string? correlationId,
        [FromQuery] string? q, [FromQuery] DateTime? from, [FromQuery] DateTime? to, [FromQuery] int? page, [FromQuery] int? pageSize, CancellationToken ct)
    {
        var query = _db.SystemLogs.AsNoTracking().AsQueryable();
        if (!string.IsNullOrWhiteSpace(level)) query = query.Where(l => l.Level == level);
        if (!string.IsNullOrWhiteSpace(category)) query = query.Where(l => l.Category == category);
        if (productionId is not null) query = query.Where(l => l.ProductionId == productionId);
        if (!string.IsNullOrWhiteSpace(correlationId)) query = query.Where(l => l.CorrelationId == correlationId);
        if (from is not null) { var f = DateTime.SpecifyKind(from.Value.ToUniversalTime(), DateTimeKind.Utc); query = query.Where(l => l.Timestamp >= f); }
        if (to is not null) { var t = DateTime.SpecifyKind(to.Value.ToUniversalTime(), DateTimeKind.Utc); query = query.Where(l => l.Timestamp <= t); }
        if (!string.IsNullOrWhiteSpace(q))
        {
            var needle = q.Trim();
            query = query.Where(l => EF.Functions.ILike(l.Message, $"%{needle}%") || (l.CorrelationId != null && EF.Functions.ILike(l.CorrelationId, $"%{needle}%")));
        }
        query = query.OrderByDescending(l => l.Timestamp).ThenByDescending(l => l.Id);

        var projected = query.Select(l => new
        {
            l.Id, l.Timestamp, l.Level, l.Category, l.Message, l.DetailsJson, l.ProductionId,
            ProductionRef = l.ProductionId == null ? null : _db.Productions.Where(p => p.Id == l.ProductionId).Select(p => p.ReferenceCode).FirstOrDefault(),
            l.AgentExecutionId, l.CorrelationId
        });
        var paged = await ApiQuery.ToPagedAsync(projected, page, pageSize, ct);

        // Facetas para os filtros (limitadas ao conjunto recente para não pesar em tabelas grandes).
        var recent = _db.SystemLogs.AsNoTracking();
        var categories = await recent.Select(l => l.Category).Distinct().OrderBy(c => c).ToListAsync(ct);
        var levels = await recent.Select(l => l.Level).Distinct().OrderBy(l => l).ToListAsync(ct);
        var counts = await recent.GroupBy(l => l.Level).Select(g => new { Level = g.Key, Count = g.Count() }).ToListAsync(ct);
        var errors24h = await recent.CountAsync(l => (l.Level == "Error" || l.Level == "Critical") && l.Timestamp >= DateTime.UtcNow.AddHours(-24), ct);
        var lastTimestamp = await recent.OrderByDescending(l => l.Id).Select(l => (DateTime?)l.Timestamp).FirstOrDefaultAsync(ct);

        return Ok(new
        {
            items = paged.Items.Select(l => new
            {
                l.Id, l.Timestamp, l.Level, levelLabel = LevelLabel(l.Level), l.Category, l.Message, l.DetailsJson, l.ProductionId, l.ProductionRef, l.AgentExecutionId, l.CorrelationId
            }),
            total = paged.Total, page = paged.Page, pageSize = paged.PageSize, totalPages = paged.TotalPages,
            facets = new { categories, levels, counts, errors24h, lastTimestamp }
        });
    }

    public static string LevelLabel(string level) => level switch
    {
        "Trace" => "Rastreamento",
        "Debug" => "Depuração",
        "Information" => "Informação",
        "Warning" => "Aviso",
        "Error" => "Erro",
        "Critical" => "Crítico",
        _ => level
    };
}
