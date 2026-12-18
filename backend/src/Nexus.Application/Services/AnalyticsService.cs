using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Nexus.Application.Abstractions;
using Nexus.Application.Agents;
using Nexus.Application.Common;
using Nexus.Domain;
using Nexus.Domain.Entities;

namespace Nexus.Application.Services;

public sealed record MetricsCollectionSummary(int PublicationsChecked, int MetricsSaved, int SkippedDemo, int Errors, string Message);

public sealed record RecommendationDraft(string Title, string Body, string Basis);

/// <summary>
/// Analytics Agent: coleta métricas REAIS pelas APIs oficiais das plataformas e registra histórico.
/// Publicações do modo demonstração nunca geram métricas (nada é inventado).
/// </summary>
public sealed class AnalyticsService
{
    private readonly INexusDbContext _db;
    private readonly IPublisherRouter _router;
    private readonly ICredentialProtector _protector;
    private readonly SettingsService _settings;
    private readonly AgentRunner _runner;
    private readonly ILlmRouter _llmRouter;
    private readonly IClock _clock;
    private readonly ILogger<AnalyticsService> _logger;

    public AnalyticsService(INexusDbContext db, IPublisherRouter router, ICredentialProtector protector, SettingsService settings, AgentRunner runner, ILlmRouter llmRouter, IClock clock, ILogger<AnalyticsService> logger)
    {
        _db = db;
        _router = router;
        _protector = protector;
        _settings = settings;
        _runner = runner;
        _llmRouter = llmRouter;
        _clock = clock;
        _logger = logger;
    }

    public async Task<MetricsCollectionSummary> CollectAsync(CancellationToken ct)
    {
        var now = _clock.UtcNow;
        var lookbackDays = await _settings.GetIntAsync(SettingKeys.AnalyticsLookbackDays, ct);
        if (lookbackDays <= 0) lookbackDays = 30;
        var since = now.AddDays(-lookbackDays);

        var candidates = await _db.Publications.AsNoTracking()
            .Include(p => p.PlatformAccount)
            .Where(p => p.Status == PublicationStatus.Published && p.ExternalId != null && p.PublishedAt != null && p.PublishedAt >= since)
            .ToListAsync(ct);

        var demoCount = candidates.Count(p => p.IsDemo);
        var real = candidates.Where(p => !p.IsDemo && p.PlatformAccount is not null).ToList();
        if (real.Count == 0)
            return new MetricsCollectionSummary(0, 0, demoCount, 0, demoCount > 0 ? "Apenas publicações de demonstração no período; nenhuma métrica real é fabricada." : "Nenhuma publicação real no período para coletar métricas.");

        var saved = 0;
        var errors = 0;
        var channelId = real[0].ChannelId;
        var ctx = new AgentContext { ChannelId = channelId, CorrelationId = $"analytics-{now:yyyyMMddHHmm}" };

        await _runner.RunAsync(AgentType.Analytics, ctx, $"Coleta de métricas de {real.Count} publicação(ões) real(is)",
            async (agent, token) =>
            {
                foreach (var publication in real)
                {
                    token.ThrowIfCancellationRequested();
                    var account = publication.PlatformAccount!;
                    var publisher = _router.Resolve(publication.Platform);
                    if (!publisher.IsConfigured) { errors++; continue; }
                    string accessToken;
                    try { accessToken = string.IsNullOrWhiteSpace(account.AccessTokenEncrypted) ? string.Empty : _protector.Unprotect(account.AccessTokenEncrypted); }
                    catch { errors++; continue; }
                    if (string.IsNullOrWhiteSpace(accessToken)) { errors++; continue; }

                    try
                    {
                        var metrics = await publisher.GetMetricsAsync(publication.ExternalId!, accessToken, token);
                        if (!metrics.Success) { errors++; _logger.LogWarning("Métricas indisponíveis para {Platform} {ExternalId}: {Error}", publication.Platform, publication.ExternalId, metrics.Error); continue; }

                        _db.Metrics.Add(new Metric
                        {
                            VideoId = publication.VideoId,
                            PublicationId = publication.Id,
                            Platform = publication.Platform,
                            CapturedAt = _clock.UtcNow,
                            Views = metrics.Views,
                            Likes = metrics.Likes,
                            Comments = metrics.Comments,
                            Shares = metrics.Shares,
                            Saves = metrics.Saves,
                            RetentionRate = metrics.RetentionRate,
                            FollowersGained = metrics.FollowersGained,
                            RawJson = metrics.RawJson
                        });
                        saved++;
                    }
                    catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
                    catch (Exception ex)
                    {
                        errors++;
                        _logger.LogWarning(ex, "Erro ao coletar métricas de {PublicationId}", publication.Id);
                    }
                }
                await _db.SaveChangesAsync(token);
                return (true, new AgentRunOutput
                {
                    OutputSummary = $"Métricas coletadas: {saved} salvas, {errors} erro(s), {demoCount} publicação(ões) demo ignorada(s).",
                    Provider = "platform-apis"
                });
            }, ct);

        return new MetricsCollectionSummary(real.Count, saved, demoCount, errors, $"{saved} métrica(s) salva(s); {errors} erro(s); {demoCount} publicação(ões) de demonstração ignorada(s).");
    }

    /// <summary>Heurísticas (testáveis) sobre métricas reais: retornam recomendações apenas quando há dados.</summary>
    public static List<RecommendationDraft> BuildRuleRecommendations(
        IReadOnlyList<Metric> latestMetrics,
        IReadOnlyDictionary<Guid, Platform> platformByVideo,
        IReadOnlyDictionary<Guid, ContentCategory> categoryByVideo,
        IReadOnlyDictionary<Guid, DateTime?> publishedAtByVideo)
    {
        var list = new List<RecommendationDraft>();
        if (latestMetrics.Count == 0) return list;

        var byPlatform = latestMetrics.GroupBy(m => m.Platform).Select(g => new { Platform = g.Key, AvgViews = g.Average(m => m.Views), Count = g.Count(), AvgEngagement = g.Average(m => EngagementRate(m)) }).OrderByDescending(x => x.AvgViews).ToList();
        if (byPlatform.Count > 1)
        {
            var best = byPlatform[0];
            var worst = byPlatform[^1];
            if (best.AvgViews > worst.AvgViews)
                list.Add(new RecommendationDraft(
                    $"Priorizar {best.Platform.PtBr()}",
                    $"Concentre mais publicações em {best.Platform.PtBr()}, que hoje tem a maior média de visualizações.",
                    $"Média de {best.AvgViews:0} visualizações em {best.Count} vídeo(s) contra {worst.AvgViews:0} em {worst.Platform.PtBr()} ({worst.Count} vídeo(s))."));
        }

        var withPlatform = latestMetrics.Where(m => platformByVideo.ContainsKey(m.VideoId)).ToList();
        var byCategory = withPlatform.GroupBy(m => categoryByVideo[m.VideoId]).Select(g => new { Category = g.Key, AvgViews = g.Average(m => m.Views), Count = g.Count() }).OrderByDescending(x => x.AvgViews).ToList();
        if (byCategory.Count > 1)
        {
            var best = byCategory[0];
            list.Add(new RecommendationDraft(
                $"Apostar na categoria {best.Category.PtBr()}",
                $"A categoria {best.Category.PtBr()} apresenta o melhor desempenho médio; considere aumentar a participação dela na programação semanal.",
                $"Média de {best.AvgViews:0} visualizações em {best.Count} vídeo(s)."));
        }

        var withEngagement = latestMetrics.Where(m => m.Views >= 100).ToList();
        if (withEngagement.Count > 0)
        {
            var top = withEngagement.OrderByDescending(EngagementRate).First();
            list.Add(new RecommendationDraft(
                "Replicar o formato do vídeo com maior engajamento",
                "Analise o gancho, a duração e a legenda do vídeo com maior taxa de engajamento e aplique o mesmo padrão aos próximos roteiros.",
                $"Taxa de engajamento de {EngagementRate(top):0.0}% (reações + comentários + compartilhamentos sobre {top.Views} visualizações) em {top.Platform.PtBr()}."));
        }

        var dated = latestMetrics.Where(m => publishedAtByVideo.TryGetValue(m.VideoId, out var d) && d.HasValue).Select(m => new { m.Views, Hour = publishedAtByVideo[m.VideoId]!.Value.Hour }).ToList();
        if (dated.Count >= 4)
        {
            var morning = dated.Where(d => d.Hour is >= 5 and < 12).Select(d => d.Views).DefaultIfEmpty().Average();
            var afternoon = dated.Where(d => d.Hour is >= 12 and < 18).Select(d => d.Views).DefaultIfEmpty().Average();
            var evening = dated.Where(d => d.Hour is >= 18 || d.Hour < 5).Select(d => d.Views).DefaultIfEmpty().Average();
            var bestHour = new[] { ("manhã (5h–11h)", morning), ("tarde (12h–17h)", afternoon), ("noite/madrugada (18h–4h)", evening) }.OrderByDescending(x => x.Item2).First();
            if (bestHour.Item2 > 0)
                list.Add(new RecommendationDraft(
                    "Ajustar o horário de publicação",
                    $"Concentre as publicações no período da {bestHour.Item1}, que teve a melhor média de visualizações.",
                    $"Média de visualizações por faixa horária (UTC): manhã {morning:0}, tarde {afternoon:0}, noite {evening:0}."));
        }

        return list;
    }

    public static double EngagementRate(Metric m)
        => m.Views <= 0 ? 0 : (m.Likes + m.Comments + m.Shares) * 100.0 / m.Views;

    /// <summary>Gera recomendações (heurísticas + Analyst Agent via LLM quando configurado).</summary>
    public async Task<List<Recommendation>> GenerateRecommendationsAsync(bool includeLlm, CancellationToken ct)
    {
        var latestPerPublication = await LatestMetricsPerPublicationAsync(ct);
        var videos = await _db.Videos.AsNoTracking().Select(v => new { v.Id, v.Category, v.ChannelId }).ToListAsync(ct);
        var pubs = await _db.Publications.AsNoTracking().Where(p => p.Status == PublicationStatus.Published).Select(p => new { p.Id, p.VideoId, p.Platform, p.PublishedAt }).ToListAsync(ct);

        var platformByVideo = pubs.GroupBy(p => p.VideoId).ToDictionary(g => g.Key, g => g.OrderByDescending(p => p.PublishedAt).First().Platform);
        var categoryByVideo = videos.ToDictionary(v => v.Id, v => v.Category);
        var publishedAtByVideo = pubs.GroupBy(p => p.VideoId).ToDictionary(g => g.Key, g => g.OrderByDescending(p => p.PublishedAt).First().PublishedAt);

        var drafts = BuildRuleRecommendations(latestPerPublication, platformByVideo, categoryByVideo, publishedAtByVideo);
        var source = "Rule";

        if (includeLlm && latestPerPublication.Count > 0)
        {
            try
            {
                var llm = _llmRouter.ResolveOptional(null);
                if (llm is not null)
                {
                    var videoById = videos.ToDictionary(v => v.Id);
                    var lines = latestPerPublication.Select(m =>
                    {
                        var platform = pubs.FirstOrDefault(p => p.Id == m.PublicationId)?.Platform ?? m.Platform;
                        var cat = videoById.TryGetValue(m.VideoId, out var v) ? v.Category.PtBr() : "?";
                        return $"- plataforma: {platform.PtBr()}; categoria: {cat}; views: {m.Views}; likes: {m.Likes}; comentários: {m.Comments}; compartilhamentos: {m.Shares}; data: {m.CapturedAt:yyyy-MM-dd}";
                    });
                    var response = await llm.CompleteAsync(new LlmRequest
                    {
                        SystemPrompt = Prompts.AnalystSystem,
                        UserPrompt = Prompts.AnalystUserPrompt(string.Join("\n", lines)),
                        Temperature = 0.3,
                        MaxTokens = 1200,
                        Purpose = "analyst"
                    }, ct);
                    var parsed = JsonHelper.DeserializeFromLlm<AnalystDraft>(response.Text);
                    if (parsed?.Recommendations is { Count: > 0 })
                    {
                        drafts = parsed.Recommendations
                            .Where(r => !string.IsNullOrWhiteSpace(r.Title) && !string.IsNullOrWhiteSpace(r.Body))
                            .Take(6)
                            .Select(r => new RecommendationDraft(TextAnalysis.Truncate(r.Title.Trim(), 160), TextAnalysis.Truncate(r.Body.Trim(), 1200), TextAnalysis.Truncate(r.Basis ?? "Métricas reais coletadas.", 500)))
                            .ToList();
                        source = "Analyst";
                        if (response.CostUsd > 0)
                        {
                            _db.Costs.Add(new Cost
                            {
                                Category = CostCategory.Llm,
                                Provider = response.Provider,
                                Model = response.Model,
                                Description = "Analyst Agent: geração de recomendações",
                                Quantity = response.TokensIn + response.TokensOut,
                                Unit = "tokens",
                                UnitCostUsd = response.TokensIn + response.TokensOut > 0 ? Math.Round(response.CostUsd / (response.TokensIn + response.TokensOut), 8) : 0,
                                AmountUsd = response.CostUsd,
                                IsDemo = false,
                                CreatedAt = _clock.UtcNow
                            });
                        }
                    }
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Falha no Analyst Agent via LLM; mantendo recomendações por heurística.");
            }
        }

        var now = _clock.UtcNow;
        var existingRule = await _db.Recommendations.Where(r => r.Source == "Rule" && !r.IsDismissed).ToListAsync(ct);
        foreach (var old in existingRule) _db.Recommendations.Remove(old);
        var created = new List<Recommendation>();
        foreach (var draft in drafts)
        {
            var rec = new Recommendation { Title = draft.Title, Body = draft.Body, Basis = draft.Basis, Source = source, CreatedAt = now };
            _db.Recommendations.Add(rec);
            created.Add(rec);
        }
        if (includeLlm && source == "Rule")
        {
            // Nenhum LLM configurado: registra log informativo apenas quando havia dados.
            if (latestPerPublication.Count > 0)
                _db.SystemLogs.Add(new SystemLog { Timestamp = now, Level = "Information", Category = "Analytics", Message = "Analyst Agent: LLM não configurado; recomendações geradas por heurísticas sobre métricas reais." });
        }
        await _db.SaveChangesAsync(ct);
        return created;
    }

    private sealed class AnalystDraft
    {
        public List<AnalystItem> Recommendations { get; set; } = [];
    }

    private sealed class AnalystItem
    {
        public string Title { get; set; } = string.Empty;
        public string Body { get; set; } = string.Empty;
        public string? Basis { get; set; }
    }

    /// <summary>Última métrica coletada por publicação (para não somar capturas históricas repetidamente).</summary>
    public async Task<List<Metric>> LatestMetricsPerPublicationAsync(CancellationToken ct)
    {
        var all = await _db.Metrics.AsNoTracking().OrderBy(m => m.CapturedAt).ToListAsync(ct);
        return all.GroupBy(m => m.PublicationId ?? Guid.Empty).Select(g => g.OrderByDescending(m => m.CapturedAt).First()).ToList();
    }
}
