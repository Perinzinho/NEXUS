using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Nexus.Application.Abstractions;
using Nexus.Application.Services;
using Nexus.Domain;
using Nexus.Domain.Entities;

namespace Nexus.Api.Controllers;

[ApiController]
[Route("api/dashboard")]
[Authorize]
public sealed class DashboardController : ControllerBase
{
    private readonly INexusDbContext _db;
    private readonly IClock _clock;
    private readonly BudgetService _budget;
    private readonly SettingsService _settings;
    private readonly AnalyticsService _analytics;
    private readonly Microsoft.Extensions.Configuration.IConfiguration _config;

    public DashboardController(INexusDbContext db, IClock clock, BudgetService budget, SettingsService settings, AnalyticsService analytics, Microsoft.Extensions.Configuration.IConfiguration config)
    {
        _db = db;
        _clock = clock;
        _budget = budget;
        _settings = settings;
        _analytics = analytics;
        _config = config;
    }

    [HttpGet("summary")]
    public async Task<IActionResult> Summary(CancellationToken ct)
    {
        var now = _clock.UtcNow;
        var todayStart = new DateTime(now.Year, now.Month, now.Day, 0, 0, 0, DateTimeKind.Utc);
        var weekAgo = todayStart.AddDays(-6);
        var chartStart = todayStart.AddDays(-13);

        // ---------- Produções ----------
        var productions = await _db.Productions.AsNoTracking()
            .Select(p => new { p.Id, p.ReferenceCode, p.Status, p.Progress, p.IsDemo, p.ChannelId, p.TopicHint, p.CreatedAt, p.CompletedAt, p.ScheduledAt, p.ErrorMessage, p.FailedStep, p.RetryCount, p.MaxRetries })
            .ToListAsync(ct);
        var statusCounts = productions.GroupBy(p => p.Status).ToDictionary(g => g.Key.ToString(), g => g.Count());
        var active = productions.Where(p => !ProductionWorkflow.IsTerminal(p.Status)).OrderByDescending(p => p.CreatedAt).ToList();
        var activeIds = active.Take(8).Select(p => p.Id).ToList();
        var activeTopics = await TopicTitlesAsync(activeIds, ct);
        var activeChannels = await ChannelNamesAsync(ct);

        var recent = productions.OrderByDescending(p => p.CreatedAt).Take(8).Select(p => new
        {
            p.Id, p.ReferenceCode, status = p.Status.ToString(), statusLabel = p.Status.PtBr(), p.Progress, p.IsDemo,
            p.ChannelId, channelName = activeChannels.GetValueOrDefault(p.ChannelId), topicTitle = p.TopicHint ?? activeTopics.GetValueOrDefault(p.Id),
            p.CreatedAt, p.CompletedAt, p.ErrorMessage, p.FailedStep
        }).ToList();

        var activeList = active.Take(8).Select(p => new
        {
            p.Id, p.ReferenceCode, status = p.Status.ToString(), statusLabel = p.Status.PtBr(), p.Progress, p.IsDemo,
            p.ChannelId, channelName = activeChannels.GetValueOrDefault(p.ChannelId), topicTitle = p.TopicHint ?? activeTopics.GetValueOrDefault(p.Id),
            p.CreatedAt, p.ScheduledAt, p.RetryCount, p.MaxRetries
        }).ToList();

        // Série de 14 dias: criadas e publicadas (reais x demo).
        var chartProd = productions.Where(p => p.CreatedAt >= chartStart || (p.CompletedAt != null && p.CompletedAt >= chartStart)).ToList();
        var chart = Enumerable.Range(0, 14).Select(offset =>
        {
            var day = chartStart.AddDays(offset);
            var next = day.AddDays(1);
            var created = chartProd.Where(p => p.CreatedAt >= day && p.CreatedAt < next).ToList();
            var published = chartProd.Where(p => p.Status == ProductionStatus.Published && p.CompletedAt >= day && p.CompletedAt < next).ToList();
            return new
            {
                date = day.ToString("yyyy-MM-dd"),
                created = created.Count,
                createdReal = created.Count(p => !p.IsDemo),
                createdDemo = created.Count(p => p.IsDemo),
                published = published.Count,
                publishedReal = published.Count(p => !p.IsDemo),
                publishedDemo = published.Count(p => p.IsDemo)
            };
        }).ToList();

        var published7 = productions.Count(p => p.Status == ProductionStatus.Published && p.CompletedAt >= weekAgo);
        var created7 = productions.Count(p => p.CreatedAt >= weekAgo);
        var failed7 = productions.Count(p => p.Status == ProductionStatus.Failed && p.CompletedAt >= weekAgo);

        // ---------- Canais, contas, vídeos, publicações ----------
        var channelsTotal = await _db.Channels.AsNoTracking().CountAsync(ct);
        var channelsActive = await _db.Channels.AsNoTracking().CountAsync(c => c.IsActive, ct);
        var accounts = await _db.PlatformAccounts.AsNoTracking().Select(a => new { a.Status }).ToListAsync(ct);
        var videosTotal = await _db.Videos.AsNoTracking().CountAsync(ct);
        var videosPassed = await _db.Videos.AsNoTracking().CountAsync(v => v.QualityStatus == VideoQualityStatus.Passed, ct);
        var publications = await _db.Publications.AsNoTracking().Select(p => new { p.Status, p.IsDemo, p.PublishedAt, p.Platform }).ToListAsync(ct);
        var pubPublishedReal = publications.Count(p => p.Status == PublicationStatus.Published && !p.IsDemo);
        var pubPublishedDemo = publications.Count(p => p.Status == PublicationStatus.Published && p.IsDemo);
        var pubPending = publications.Count(p => p.Status is PublicationStatus.Pending or PublicationStatus.Scheduled or PublicationStatus.Uploading or PublicationStatus.Processing);
        var pubFailed = publications.Count(p => p.Status == PublicationStatus.Failed);
        var pubPlatform = publications.Where(p => p.Status == PublicationStatus.Published && !p.IsDemo).GroupBy(p => p.Platform).Select(g => new { platform = g.Key.ToString(), platformLabel = g.Key.PtBr(), count = g.Count() }).ToList();

        // ---------- Custos e orçamento ----------
        var monthStart = new DateTime(now.Year, now.Month, 1, 0, 0, 0, DateTimeKind.Utc);
        decimal realToday = 0, realMonth = 0, realTotal = 0, demoTotal = 0;
        // Agregação no banco para não carregar todos os custos.
        realToday = await _db.Costs.AsNoTracking().Where(c => !c.IsDemo && c.CreatedAt >= todayStart).SumAsync(c => (decimal?)c.AmountUsd, ct) ?? 0m;
        realMonth = await _db.Costs.AsNoTracking().Where(c => !c.IsDemo && c.CreatedAt >= monthStart).SumAsync(c => (decimal?)c.AmountUsd, ct) ?? 0m;
        realTotal = await _db.Costs.AsNoTracking().Where(c => !c.IsDemo).SumAsync(c => (decimal?)c.AmountUsd, ct) ?? 0m;
        demoTotal = await _db.Costs.AsNoTracking().Where(c => c.IsDemo).SumAsync(c => (decimal?)c.AmountUsd, ct) ?? 0m;
        var budget = await _budget.GetStatusAsync(ct);
        var revenueTotalRevenues = await _db.Revenues.AsNoTracking().Select(r => new { r.Amount, r.Currency, r.ReceivedAt }).ToListAsync(ct);
        var revenueMonth = revenueTotalRevenues.Where(r => r.ReceivedAt >= monthStart).GroupBy(r => r.Currency).Select(g => new { currency = g.Key, amount = Math.Round(g.Sum(r => r.Amount), 2) }).ToList();

        // ---------- Analytics (somente métricas reais) ----------
        var latestMetrics = await _analytics.LatestMetricsPerPublicationAsync(ct);
        long mViews = latestMetrics.Sum(m => m.Views), mLikes = latestMetrics.Sum(m => m.Likes), mComments = latestMetrics.Sum(m => m.Comments), mShares = latestMetrics.Sum(m => m.Shares);
        var engagement = mViews > 0 ? Math.Round((mLikes + mComments + mShares) * 100.0 / mViews, 2) : 0;

        // ---------- Próximas execuções e publicações agendadas ----------
        var upcomingSchedules = await _db.Schedules.AsNoTracking().Where(s => s.IsActive && s.NextRunAt != null)
            .OrderBy(s => s.NextRunAt).Take(5)
            .Select(s => new { s.Id, s.Name, s.IsDemo, s.NextRunAt, recurrence = s.Recurrence.ToString(), channelName = s.Channel != null ? s.Channel.Name : null })
            .ToListAsync(ct);
        var scheduledPubs = await _db.Publications.AsNoTracking().Where(p => p.Status == PublicationStatus.Scheduled && p.ScheduledAt != null)
            .OrderBy(p => p.ScheduledAt).Take(5)
            .Select(p => new { p.Id, p.Title, p.IsDemo, p.ScheduledAt, Platform = p.Platform, ChannelName = p.Channel != null ? p.Channel.Name : null })
            .ToListAsync(ct);

        // ---------- Logs recentes ----------
        var recentLogs = await _db.SystemLogs.AsNoTracking().OrderByDescending(l => l.Id).Take(8)
            .Select(l => new { l.Id, l.Timestamp, l.Level, l.Category, l.Message, l.ProductionId, l.CorrelationId }).ToListAsync(ct);

        var workersEnabled = !string.Equals(_config["WORKERS_ENABLED"], "false", StringComparison.OrdinalIgnoreCase);
        var demoEnabled = await _settings.GetBoolAsync(SettingKeys.DemoModeEnabled, ct);

        return Ok(new
        {
            now,
            system = new
            {
                workersEnabled,
                demoEnabled,
                paused = budget.Paused,
                pauseIsAuto = budget.PauseIsAuto,
                pauseReason = budget.PauseReason,
                blockReason = budget.BlockReason,
                canStartRealProduction = budget.CanStartRealProduction
            },
            production = new
            {
                total = productions.Count,
                active = active.Count,
                activeReal = active.Count(p => !p.IsDemo),
                activeDemo = active.Count(p => p.IsDemo),
                byStatus = statusCounts,
                created7d = created7,
                published7d = published7,
                failed7d = failed7,
                publishedTotal = productions.Count(p => p.Status == ProductionStatus.Published),
                failedTotal = productions.Count(p => p.Status == ProductionStatus.Failed),
                activeItems = activeList,
                recent = recent,
                chart14d = chart
            },
            channels = new { total = channelsTotal, active = channelsActive },
            accounts = new { total = accounts.Count, connected = accounts.Count(a => a.Status == AccountStatus.Connected) },
            videos = new { total = videosTotal, qualityPassed = videosPassed },
            publications = new
            {
                total = publications.Count,
                publishedReal = pubPublishedReal,
                publishedDemo = pubPublishedDemo,
                pending = pubPending,
                failed = pubFailed,
                byPlatformReal = pubPlatform
            },
            finance = new
            {
                costTodayRealUsd = Math.Round(realToday, 6),
                costMonthRealUsd = Math.Round(realMonth, 6),
                costTotalRealUsd = Math.Round(realTotal, 6),
                costTotalDemoUsd = Math.Round(demoTotal, 6),
                dailyLimitUsd = budget.DailyLimitUsd,
                monthlyLimitUsd = budget.MonthlyLimitUsd,
                dailyProductionLimit = budget.DailyProductionLimit,
                productionsToday = budget.ProductionsToday,
                budgetExceeded = budget.BudgetExceeded,
                revenueMonth
            },
            analytics = new
            {
                hasRealMetrics = latestMetrics.Count > 0,
                publicationsWithMetrics = latestMetrics.Count,
                views = mViews,
                likes = mLikes,
                comments = mComments,
                shares = mShares,
                engagementRate = engagement
            },
            upcoming = new
            {
                schedules = upcomingSchedules,
                publications = scheduledPubs.Select(p => new { p.Id, p.Title, p.IsDemo, p.ScheduledAt, platform = p.Platform.ToString(), platformLabel = p.Platform.PtBr(), p.ChannelName })
            },
            recentLogs
        });
    }

    private async Task<Dictionary<Guid, string?>> TopicTitlesAsync(List<Guid> productionIds, CancellationToken ct)
    {
        if (productionIds.Count == 0) return [];
        var rows = await _db.Productions.AsNoTracking().Where(p => productionIds.Contains(p.Id))
            .Select(p => new { p.Id, Title = p.Topic != null ? p.Topic.Title : null }).ToListAsync(ct);
        return rows.ToDictionary(r => r.Id, r => r.Title);
    }

    private async Task<Dictionary<Guid, string>> ChannelNamesAsync(CancellationToken ct) =>
        await _db.Channels.AsNoTracking().ToDictionaryAsync(c => c.Id, c => c.Name, ct);
}
