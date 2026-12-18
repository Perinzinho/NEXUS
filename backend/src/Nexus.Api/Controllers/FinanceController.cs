using System.Globalization;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Nexus.Api.Contracts;
using Nexus.Api.Support;
using Nexus.Application.Abstractions;
using Nexus.Application.Common;
using Nexus.Application.Services;
using Nexus.Domain;
using Nexus.Domain.Entities;

namespace Nexus.Api.Controllers;

[ApiController]
[Route("api/finance")]
[Authorize]
public sealed class FinanceController : ControllerBase
{
    private readonly INexusDbContext _db;
    private readonly IClock _clock;
    private readonly BudgetService _budget;

    public FinanceController(INexusDbContext db, IClock clock, BudgetService budget)
    {
        _db = db;
        _clock = clock;
        _budget = budget;
    }

    public static string SourceLabel(RevenueSource source) => source switch
    {
        RevenueSource.AdSense => "AdSense",
        RevenueSource.BrandDeal => "Parceria de marca",
        RevenueSource.Affiliate => "Afiliados",
        RevenueSource.Sponsorship => "Patrocínio",
        _ => "Outros"
    };

    public static string CategoryLabel(CostCategory category) => category switch
    {
        CostCategory.Llm => "LLM (texto)",
        CostCategory.Tts => "Voz (TTS)",
        CostCategory.Image => "Imagens",
        CostCategory.Music => "Música",
        CostCategory.Infrastructure => "Infraestrutura",
        _ => "Outros"
    };

    [HttpGet("summary")]
    public async Task<IActionResult> Summary([FromQuery] int? days, CancellationToken ct)
    {
        var now = _clock.UtcNow;
        var window = Math.Clamp(days ?? 30, 1, 365);
        var todayStart = new DateTime(now.Year, now.Month, now.Day, 0, 0, 0, DateTimeKind.Utc);
        var monthStart = new DateTime(now.Year, now.Month, 1, 0, 0, 0, DateTimeKind.Utc);
        var from = now.AddDays(-window);

        var costs = await _db.Costs.AsNoTracking().Select(c => new { c.Category, c.Provider, c.AmountUsd, c.IsDemo, c.CreatedAt, c.ProductionId }).ToListAsync(ct);
        var realCosts = costs.Where(c => !c.IsDemo).ToList();
        var periodReal = realCosts.Where(c => c.CreatedAt >= from).ToList();
        var periodDemo = costs.Where(c => c.IsDemo && c.CreatedAt >= from).ToList();

        var byCategory = periodReal.GroupBy(c => c.Category).Select(g => new
        {
            category = g.Key.ToString(), categoryLabel = CategoryLabel(g.Key), count = g.Count(), amountUsd = Math.Round(g.Sum(c => c.AmountUsd), 6)
        }).OrderByDescending(x => x.amountUsd).ToList();

        var byProvider = periodReal.GroupBy(c => c.Provider).Select(g => new
        {
            provider = g.Key, count = g.Count(), amountUsd = Math.Round(g.Sum(c => c.AmountUsd), 6)
        }).OrderByDescending(x => x.amountUsd).Take(12).ToList();

        var dailyCosts = periodReal.GroupBy(c => c.CreatedAt.Date).OrderBy(g => g.Key).Select(g => new { date = g.Key.ToString("yyyy-MM-dd"), realUsd = Math.Round(g.Sum(c => c.AmountUsd), 6) }).ToList();
        var demoDaily = periodDemo.GroupBy(c => c.CreatedAt.Date).ToDictionary(g => g.Key.ToString("yyyy-MM-dd"), g => Math.Round(g.Sum(c => c.AmountUsd), 6));

        // Receitas: registradas manualmente pelo operador (não há API pública de receita confiável e unificada).
        var revenues = await _db.Revenues.AsNoTracking().ToListAsync(ct);
        var periodRevenues = revenues.Where(r => r.ReceivedAt >= from).ToList();
        var currencies = revenues.Select(r => r.Currency).Distinct().OrderBy(c => c).ToList();
        var revenueByCurrency = currencies.Select(cur => new
        {
            currency = cur,
            total = Math.Round(revenues.Where(r => r.Currency == cur).Sum(r => r.Amount), 2),
            period = Math.Round(periodRevenues.Where(r => r.Currency == cur).Sum(r => r.Amount), 2),
            count = revenues.Count(r => r.Currency == cur)
        }).ToList();
        var revenueBySource = periodRevenues.GroupBy(r => new { r.Source, r.Currency }).Select(g => new
        {
            source = g.Key.Source.ToString(), sourceLabel = SourceLabel(g.Key.Source), currency = g.Key.Currency, count = g.Count(), amount = Math.Round(g.Sum(r => r.Amount), 2)
        }).OrderByDescending(x => x.amount).ToList();

        // Receitas dos últimos 12 meses agrupadas por mês e moeda.
        var monthStart12 = new DateTime(now.Year, now.Month, 1, 0, 0, 0, DateTimeKind.Utc).AddMonths(-11);
        var revenueByMonth = revenues.Where(r => r.ReceivedAt >= monthStart12)
            .GroupBy(r => new { Month = new DateTime(r.ReceivedAt.Year, r.ReceivedAt.Month, 1, 0, 0, 0, DateTimeKind.Utc), r.Currency })
            .Select(g => new { month = g.Key.Month.ToString("yyyy-MM"), currency = g.Key.Currency, amount = Math.Round(g.Sum(r => r.Amount), 2) })
            .OrderBy(x => x.month).ToList();

        var budget = await _budget.GetStatusAsync(ct);

        return Ok(new
        {
            windowDays = window, from, to = now, now,
            costs = new
            {
                currency = "USD",
                todayRealUsd = Math.Round(realCosts.Where(c => c.CreatedAt >= todayStart).Sum(c => c.AmountUsd), 6),
                monthRealUsd = Math.Round(realCosts.Where(c => c.CreatedAt >= monthStart).Sum(c => c.AmountUsd), 6),
                periodRealUsd = Math.Round(periodReal.Sum(c => c.AmountUsd), 6),
                allTimeRealUsd = Math.Round(realCosts.Sum(c => c.AmountUsd), 6),
                periodDemoUsd = Math.Round(periodDemo.Sum(c => c.AmountUsd), 6),
                allTimeDemoUsd = Math.Round(costs.Where(c => c.IsDemo).Sum(c => c.AmountUsd), 6),
                periodRealCount = periodReal.Count,
                byCategory,
                byProvider,
                daily = dailyCosts.Select(d => new { d.date, d.realUsd, demoUsd = demoDaily.TryGetValue(d.date, out var demo) ? demo : 0m })
            },
            revenues = new
            {
                note = "Receitas são registros manuais informados pelo operador (AdSense, parcerias, afiliados, patrocínios). O NEXUS não estima nem inventa valores.",
                byCurrency = revenueByCurrency,
                periodCount = periodRevenues.Count,
                bySource = revenueBySource,
                byMonth = revenueByMonth
            },
            budget = new
            {
                budget.DailyLimitUsd, budget.MonthlyLimitUsd, budget.SpentTodayUsd, budget.SpentThisMonthUsd,
                budget.DailyProductionLimit, budget.ProductionsToday, budget.Paused, budget.PauseIsAuto, budget.PauseReason,
                budget.BudgetExceeded, budget.CanStartRealProduction, budget.BlockReason, budget.ConsecutiveFailures, budget.AutoPauseErrorThreshold
            }
        });
    }

    [HttpGet("costs")]
    public async Task<IActionResult> Costs([FromQuery] string? category, [FromQuery] bool? isDemo, [FromQuery] Guid? productionId, [FromQuery] Guid? channelId,
        [FromQuery] string? q, [FromQuery] DateTime? from, [FromQuery] DateTime? to, [FromQuery] int? page, [FromQuery] int? pageSize, CancellationToken ct)
    {
        var query = _db.Costs.AsNoTracking().AsQueryable();
        if (!string.IsNullOrWhiteSpace(category) && Enum.TryParse<CostCategory>(category, true, out var cat)) query = query.Where(c => c.Category == cat);
        if (isDemo is not null) query = query.Where(c => c.IsDemo == isDemo);
        if (productionId is not null) query = query.Where(c => c.ProductionId == productionId);
        if (channelId is not null) query = query.Where(c => c.ChannelId == channelId);
        if (from is not null) { var f = DateTime.SpecifyKind(from.Value.ToUniversalTime(), DateTimeKind.Utc); query = query.Where(c => c.CreatedAt >= f); }
        if (to is not null) { var t = DateTime.SpecifyKind(to.Value.ToUniversalTime(), DateTimeKind.Utc); query = query.Where(c => c.CreatedAt <= t); }
        if (!string.IsNullOrWhiteSpace(q))
        {
            var needle = q.Trim();
            query = query.Where(c => EF.Functions.ILike(c.Description, $"%{needle}%") || EF.Functions.ILike(c.Provider, $"%{needle}%") || (c.Model != null && EF.Functions.ILike(c.Model, $"%{needle}%")));
        }
        var totalReal = await query.Where(c => !c.IsDemo).SumAsync(c => (decimal?)c.AmountUsd, ct) ?? 0m;
        var totalDemo = await query.Where(c => c.IsDemo).SumAsync(c => (decimal?)c.AmountUsd, ct) ?? 0m;
        query = query.OrderByDescending(c => c.CreatedAt);
        var projected = query.Select(c => new
        {
            c.Id, Category = c.Category, c.Provider, c.Model, c.Description, c.Quantity, c.Unit, c.UnitCostUsd, c.AmountUsd, c.IsDemo, c.CreatedAt,
            c.ProductionId, ProductionRef = c.Production != null ? c.Production.ReferenceCode : null,
            c.ChannelId, ChannelName = _db.Channels.Where(ch => ch.Id == c.ChannelId).Select(ch => ch.Name).FirstOrDefault(),
            c.AgentExecutionId
        });
        var paged = await ApiQuery.ToPagedAsync(projected, page, pageSize, ct);
        var items = paged.Items.Select(c => new
        {
            c.Id, category = c.Category.ToString(), categoryLabel = CategoryLabel(c.Category), c.Provider, c.Model, c.Description, c.Quantity, c.Unit,
            c.UnitCostUsd, c.AmountUsd, c.IsDemo, c.CreatedAt, c.ProductionId, c.ProductionRef, c.ChannelId, c.ChannelName, c.AgentExecutionId
        }).Cast<object>().ToList();
        return Ok(new
        {
            items, total = paged.Total, page = paged.Page, pageSize = paged.PageSize, totalPages = paged.TotalPages,
            sumRealUsd = Math.Round(totalReal, 6), sumDemoUsd = Math.Round(totalDemo, 6)
        });
    }

    [HttpGet("revenues")]
    public async Task<IActionResult> Revenues([FromQuery] string? source, [FromQuery] Guid? channelId, [FromQuery] string? currency,
        [FromQuery] DateTime? from, [FromQuery] DateTime? to, [FromQuery] int? page, [FromQuery] int? pageSize, CancellationToken ct)
    {
        var query = _db.Revenues.AsNoTracking().AsQueryable();
        if (!string.IsNullOrWhiteSpace(source) && Enum.TryParse<RevenueSource>(source, true, out var src)) query = query.Where(r => r.Source == src);
        if (channelId is not null) query = query.Where(r => r.ChannelId == channelId);
        if (!string.IsNullOrWhiteSpace(currency)) query = query.Where(r => r.Currency == currency.Trim().ToUpperInvariant());
        if (from is not null) { var f = DateTime.SpecifyKind(from.Value.ToUniversalTime(), DateTimeKind.Utc); query = query.Where(r => r.ReceivedAt >= f); }
        if (to is not null) { var t = DateTime.SpecifyKind(to.Value.ToUniversalTime(), DateTimeKind.Utc); query = query.Where(r => r.ReceivedAt <= t); }
        query = query.OrderByDescending(r => r.ReceivedAt);
        var projected = query.Select(r => new
        {
            r.Id, r.ChannelId, ChannelName = r.Channel != null ? r.Channel.Name : null, r.VideoId,
            VideoTitle = r.Video != null ? r.Video.Title : null, VideoCode = r.Video != null ? r.Video.Code : null,
            r.PublicationId, r.Platform, r.Source, r.Amount, r.Currency, r.Description, r.ReceivedAt, r.CreatedAt
        });
        var paged = await ApiQuery.ToPagedAsync(projected, page, pageSize, ct);
        var items = paged.Items.Select(r => new
        {
            r.Id, r.ChannelId, r.ChannelName, r.VideoId, r.VideoTitle, r.VideoCode, r.PublicationId,
            platform = r.Platform?.ToString(), platformLabel = r.Platform?.PtBr(), source = r.Source.ToString(), sourceLabel = SourceLabel(r.Source),
            r.Amount, r.Currency, r.Description, r.ReceivedAt, r.CreatedAt
        }).Cast<object>().ToList();
        return Ok(new PagedResult<object>(items, paged.Total, paged.Page, paged.PageSize, paged.TotalPages));
    }

    [HttpPost("revenues")]
    public async Task<IActionResult> CreateRevenue([FromBody] RevenueRequest request, CancellationToken ct)
    {
        var revenue = new Revenue();
        await ApplyRevenueAsync(revenue, request, ct);
        var now = _clock.UtcNow;
        revenue.CreatedAt = now;
        revenue.ReceivedAt = request.ReceivedAt is null ? now : DateTime.SpecifyKind(request.ReceivedAt.Value.ToUniversalTime(), DateTimeKind.Utc);
        _db.Revenues.Add(revenue);
        _db.SystemLogs.Add(new SystemLog
        {
            Timestamp = now, Level = "Information", Category = "Finance",
            Message = $"Receita registrada: {SourceLabel(revenue.Source)} — {revenue.Amount.ToString("0.00", CultureInfo.InvariantCulture)} {revenue.Currency}."
        });
        await _db.SaveChangesAsync(ct);
        return CreatedAtAction(nameof(Revenues), new { }, new { revenue = RevenueView(revenue) });
    }

    [HttpPut("revenues/{id:guid}")]
    public async Task<IActionResult> UpdateRevenue(Guid id, [FromBody] RevenueRequest request, CancellationToken ct)
    {
        var revenue = await _db.Revenues.FirstOrDefaultAsync(r => r.Id == id, ct) ?? throw new NotFoundException("Receita não encontrada.");
        await ApplyRevenueAsync(revenue, request, ct);
        if (request.ReceivedAt is not null) revenue.ReceivedAt = DateTime.SpecifyKind(request.ReceivedAt.Value.ToUniversalTime(), DateTimeKind.Utc);
        await _db.SaveChangesAsync(ct);
        return Ok(new { revenue = RevenueView(revenue) });
    }

    [HttpDelete("revenues/{id:guid}")]
    public async Task<IActionResult> DeleteRevenue(Guid id, CancellationToken ct)
    {
        var revenue = await _db.Revenues.FirstOrDefaultAsync(r => r.Id == id, ct) ?? throw new NotFoundException("Receita não encontrada.");
        _db.Revenues.Remove(revenue);
        _db.SystemLogs.Add(new SystemLog { Timestamp = _clock.UtcNow, Level = "Information", Category = "Finance", Message = $"Receita removida: {SourceLabel(revenue.Source)} — {revenue.Amount.ToString("0.00", CultureInfo.InvariantCulture)} {revenue.Currency}." });
        await _db.SaveChangesAsync(ct);
        return Ok(new { message = "Receita excluída." });
    }

    private async Task ApplyRevenueAsync(Revenue revenue, RevenueRequest request, CancellationToken ct)
    {
        if (request.Amount is null) throw new ValidationException("Informe o valor da receita.");
        var amount = Math.Round(request.Amount.Value, 2, MidpointRounding.AwayFromZero);
        if (amount <= 0) throw new ValidationException("O valor da receita deve ser maior que zero.");
        if (amount > 9_999_999_999m) throw new ValidationException("Valor de receita acima do limite permitido.");
        revenue.Amount = amount;

        var currency = (request.Currency ?? "BRL").Trim().ToUpperInvariant();
        if (currency.Length != 3 || currency.Any(c => c is < 'A' or > 'Z')) throw new ValidationException("Moeda inválida. Use um código de 3 letras, como BRL ou USD.");
        revenue.Currency = currency;
        revenue.Source = request.Source ?? RevenueSource.Other;
        revenue.Description = request.Description.Optional(600) ?? string.Empty;
        revenue.Platform = request.Platform;

        if (request.ChannelId is Guid channelId)
        {
            if (!await _db.Channels.AnyAsync(c => c.Id == channelId, ct)) throw new ValidationException("Canal informado não existe.");
            revenue.ChannelId = channelId;
        }
        else revenue.ChannelId = null;

        if (request.VideoId is Guid videoId)
        {
            var video = await _db.Videos.AsNoTracking().FirstOrDefaultAsync(v => v.Id == videoId, ct) ?? throw new ValidationException("Vídeo informado não existe.");
            if (revenue.ChannelId is Guid cid && video.ChannelId != cid) throw new ValidationException("O vídeo selecionado não pertence ao canal informado.");
            revenue.VideoId = videoId;
            revenue.ChannelId ??= video.ChannelId;
        }
        else revenue.VideoId = null;

        if (request.Platform is not null && revenue.VideoId is null) throw new ValidationException("Para informar a plataforma, selecione também o vídeo relacionado.");
    }

    private static object RevenueView(Revenue r) => new
    {
        r.Id, r.ChannelId, r.VideoId, r.PublicationId, platform = r.Platform?.ToString(), platformLabel = r.Platform?.PtBr(),
        source = r.Source.ToString(), sourceLabel = SourceLabel(r.Source), r.Amount, r.Currency, r.Description, r.ReceivedAt, r.CreatedAt
    };
}
