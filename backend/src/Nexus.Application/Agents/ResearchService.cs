using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Nexus.Application.Abstractions;
using Nexus.Application.Common;
using Nexus.Application.Services;
using Nexus.Domain;
using Nexus.Domain.Entities;

namespace Nexus.Application.Agents;

/// <summary>
/// Research Agent: pesquisa temas com fontes reais, registra URLs e datas de consulta,
/// diferencia fatos, hipóteses, lendas e especulações, pontua confiabilidade e evita repetição.
/// </summary>
public sealed class ResearchService
{
    private readonly INexusDbContext _db;
    private readonly ISearchRouter _searchRouter;
    private readonly ILlmRouter _llmRouter;
    private readonly ISourceContentReader _contentReader;
    private readonly IClock _clock;
    private readonly ILogger<ResearchService> _logger;

    public ResearchService(INexusDbContext db, ISearchRouter searchRouter, ILlmRouter llmRouter, ISourceContentReader contentReader, IClock clock, ILogger<ResearchService> logger)
    {
        _db = db;
        _searchRouter = searchRouter;
        _llmRouter = llmRouter;
        _contentReader = contentReader;
        _clock = clock;
        _logger = logger;
    }

    private sealed class ResearchDraft
    {
        public string Title { get; set; } = string.Empty;
        public string Summary { get; set; } = string.Empty;
        public string Category { get; set; } = string.Empty;
        public List<ResearchClaim> Claims { get; set; } = [];
        public List<string> Keywords { get; set; } = [];
        public int NarrativePotential { get; set; }
        public int EditorialScore { get; set; }
    }

    public async Task<(Research Research, AgentRunOutput Output)> RunAsync(Production production, Channel channel, bool isDemo, Agent agent, CancellationToken ct)
    {
        if (production.ResearchId is Guid existingId && production.TopicId is not null)
        {
            var existing = await _db.Researches.Include(r => r.Sources).FirstOrDefaultAsync(r => r.Id == existingId, ct);
            if (existing is not null)
            {
                return (existing, new AgentRunOutput
                {
                    OutputSummary = $"Pesquisa existente reutilizada: {existing.Topic?.Title ?? existing.Query}",
                    Provider = "reused"
                });
            }
        }

        if (isDemo) return await RunDemoAsync(production, channel, ct);

        var existingTopics = await _db.Topics.AsNoTracking()
            .Select(t => new TopicRef(t.Id, t.Title, t.Category, t.ChannelId))
            .ToListAsync(ct);
        var channelTopics = existingTopics.Where(t => t.ChannelId == channel.Id).ToList();

        var category = production.CategoryHint ?? PickCategory(channel, channelTopics.Select(t => t.Category).ToList());
        var queries = BuildQueries(category, production.TopicHint, channelTopics.Count);
        var searchProvider = _searchRouter.Resolve(agent.Provider == "auto" ? null : agent.Provider);

        SearchResult? chosen = null;
        string queryUsed = string.Empty;
        foreach (var query in queries)
        {
            var result = await searchProvider.SearchAsync(query, 6, ct);
            var valid = result.Hits
                .Where(h => !string.IsNullOrWhiteSpace(h.Url) && Uri.TryCreate(h.Url, UriKind.Absolute, out var u) && (u.Scheme == "http" || u.Scheme == "https"))
                .GroupBy(h => h.Url.Trim(), StringComparer.OrdinalIgnoreCase).Select(g => g.First())
                .ToList();
            var fresh = valid.Where(h => !IsDuplicateTitle(h.Title, existingTopics.Select(t => t.Title), out _)).ToList();
            if (fresh.Count > 0)
            {
                chosen = new SearchResult(result.Provider, fresh.Take(5).ToList());
                queryUsed = query;
                break;
            }
        }

        if (chosen is null || chosen.Hits.Count == 0)
            throw new ContentPolicyException("Nenhuma fonte nova e verificável foi encontrada para os temas pesquisados. Tente novamente mais tarde ou informe outro tema.");

        // Enriquece as fontes com o texto completo quando disponível (ex.: extratos da Wikipédia).
        var extracts = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var hit in chosen.Hits.Take(3))
        {
            var content = await _contentReader.ReadAsync(hit.Url, ct);
            if (!string.IsNullOrWhiteSpace(content)) extracts[hit.Url] = TextAnalysis.Truncate(content, 1800);
        }

        var accessedAt = _clock.UtcNow;
        ResearchDraft? draft = null;
        LlmResponse? llm = null;
        var allowedUrls = chosen.Hits.Select(h => h.Url).ToHashSet(StringComparer.OrdinalIgnoreCase);

        var llmProvider = _llmRouter.ResolveOptional(agent.Provider);
        if (llmProvider is not null)
        {
            try
            {
                var sourcesBlock = BuildSourcesBlock(chosen.Hits, extracts);
                llm = await llmProvider.CompleteAsync(new LlmRequest
                {
                    SystemPrompt = Prompts.ResearchSystem,
                    UserPrompt = Prompts.ResearchUserPrompt(channel.Name, category.PtBr(), queryUsed, sourcesBlock),
                    Temperature = agent.Temperature,
                    Model = string.IsNullOrWhiteSpace(agent.Model) ? null : agent.Model,
                    Purpose = "research"
                }, ct);
                draft = JsonHelper.DeserializeFromLlm<ResearchDraft>(llm.Text);
                draft = draft is null ? null : SanitizeDraft(draft, allowedUrls, chosen.Hits, category);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Falha na síntese por LLM; usando síntese extrativa das fontes.");
                draft = null;
            }
        }

        var usedLlm = draft is not null;
        draft ??= BuildExtractiveDraft(chosen.Hits, extracts, category);

        var finalCategory = ParseCategory(draft.Category, category);
        if (IsDuplicateTitle(draft.Title, existingTopics.Where(t => t.Id != production.TopicId).Select(t => t.Title), out var duplicateOf))
            throw new ContentPolicyException($"O tema proposto é semelhante a um conteúdo já utilizado (\"{duplicateOf}\"). A produção foi interrompida para evitar repetição.");

        var sources = chosen.Hits.Select(h => BuildSource(h, accessedAt)).ToList();
        var claims = draft.Claims;
        var reliability = ResearchScoring.ComputeReliability(sources, claims);
        var maxSimilarity = existingTopics.Count == 0 ? 0 : existingTopics.Max(t => TextAnalysis.Similarity(draft.Title, t.Title));
        var narrative = Math.Clamp(draft.NarrativePotential > 0 ? draft.NarrativePotential : ResearchScoring.ComputeNarrativePotential(claims.Count(c => c.Kind == ClaimKind.Fact), claims.Count(c => c.Kind is ClaimKind.Legend or ClaimKind.Speculation), claims.Count(c => c.Kind == ClaimKind.Hypothesis)), 0, 100);
        var editorial = Math.Clamp(draft.EditorialScore > 0 ? (int)Math.Round(0.6 * draft.EditorialScore + 0.4 * ResearchScoring.ComputeEditorialScore(narrative, reliability, maxSimilarity)) : ResearchScoring.ComputeEditorialScore(narrative, reliability, maxSimilarity), 0, 100);

        var minReliability = EffectiveMinReliability(channel);

        var topic = new Topic
        {
            ChannelId = channel.Id,
            Title = TextAnalysis.Truncate(draft.Title.Trim(), 160),
            NormalizedTitle = TextAnalysis.Normalize(draft.Title),
            Summary = draft.Summary.Trim(),
            Category = finalCategory,
            KeywordsJson = JsonHelper.Serialize(draft.Keywords.Distinct(StringComparer.OrdinalIgnoreCase).Take(10).ToList()),
            EditorialScore = editorial,
            NarrativePotential = narrative,
            Status = reliability >= minReliability ? TopicStatus.Approved : TopicStatus.Proposed,
            CreatedAt = accessedAt,
            UpdatedAt = accessedAt
        };

        var research = new Research
        {
            TopicId = topic.Id,
            ChannelId = channel.Id,
            Summary = draft.Summary.Trim(),
            ClaimsJson = JsonHelper.Serialize(claims),
            ReliabilityScore = reliability,
            Status = reliability >= minReliability ? ResearchStatus.Approved : ResearchStatus.Draft,
            SearchProvider = chosen.Provider,
            SynthesisProvider = usedLlm ? llm!.Provider : "extractive",
            Query = queryUsed,
            AccessedAt = accessedAt,
            CreatedAt = accessedAt
        };
        foreach (var source in sources) source.ResearchId = research.Id;

        _db.Topics.Add(topic);
        _db.Researches.Add(research);
        _db.Sources.AddRange(sources);
        production.TopicId = topic.Id;
        production.ResearchId = research.Id;
        production.UpdatedAt = accessedAt;
        await _db.SaveChangesAsync(ct);

        var output = new AgentRunOutput
        {
            OutputSummary = $"Pauta \"{topic.Title}\" — confiabilidade {reliability}, editorial {editorial}, {sources.Count} fonte(s), síntese: {research.SynthesisProvider}.",
            Provider = usedLlm ? $"{chosen.Provider}+{llm!.Provider}" : chosen.Provider,
            Model = llm?.Model,
            TokensIn = llm?.TokensIn ?? 0,
            TokensOut = llm?.TokensOut ?? 0,
            CostUsd = llm?.CostUsd ?? 0m,
            CostQuantity = (llm?.TokensIn ?? 0) + (llm?.TokensOut ?? 0),
            CostUnit = "tokens",
            CostCategory = CostCategory.Llm
        };

        if (research.Status != ResearchStatus.Approved)
            throw new ContentPolicyException($"A pauta \"{topic.Title}\" tem confiabilidade {reliability}, abaixo do mínimo {minReliability} do canal. Ela ficou registrada como proposta para revisão manual antes de virar roteiro.");

        return (research, output);
    }

    private async Task<(Research Research, AgentRunOutput Output)> RunDemoAsync(Production production, Channel channel, CancellationToken ct)
    {
        var now = _clock.UtcNow;
        var existingDemoTopics = await _db.Topics.AsNoTracking().Where(t => t.IsDemo).Select(t => t.Title).ToListAsync(ct);
        var template = DemoSynthesizer.PickTopic(existingDemoTopics.Count);
        var title = template.Title;
        var suffix = 2;
        while (existingDemoTopics.Any(t => string.Equals(t, title, StringComparison.OrdinalIgnoreCase)))
        {
            title = $"{template.Title} #{suffix}";
            suffix++;
        }

        var slug = TextAnalysis.Normalize(template.Title).Replace(' ', '-');
        var source1 = new Source { Title = $"[DEMO] Fonte enciclopédica simulada — {template.Category.PtBr()}", Url = $"https://demo.nexus.local/fontes/{slug}/verbete", Publisher = "Acervo Demonstrativo NEXUS (simulado)", Kind = SourceKind.Encyclopedia, Reliability = ReliabilityLevel.High, AccessedAt = now, Notes = "Fonte fictícia do modo demonstração." };
        var source2 = new Source { Title = "[DEMO] Relato simulado de arquivo local", Url = $"https://demo.nexus.local/fontes/{slug}/relato", Publisher = "Arquivo Demonstrativo NEXUS (simulado)", Kind = SourceKind.Other, Reliability = ReliabilityLevel.Medium, AccessedAt = now, Notes = "Fonte fictícia do modo demonstração." };

        var claims = template.Facts.Select(f => new ResearchClaim { Kind = ClaimKind.Fact, Text = $"[Simulado] {f}", SourceUrl = source1.Url })
            .Concat(template.Legends.Select(l => new ResearchClaim { Kind = ClaimKind.Legend, Text = $"[Simulado] {l}", SourceUrl = source2.Url }))
            .ToList();

        var sources = new List<Source> { source1, source2 };
        var reliability = ResearchScoring.ComputeReliability(sources, claims);
        var narrative = DemoSynthesizer.DemoNarrativePotential();
        var editorial = ResearchScoring.ComputeEditorialScore(narrative, reliability, 0);

        var topic = new Topic
        {
            ChannelId = channel.Id,
            Title = title,
            NormalizedTitle = TextAnalysis.Normalize(title),
            Summary = template.Summary,
            Category = template.Category,
            KeywordsJson = JsonHelper.Serialize(template.Keywords.ToList()),
            EditorialScore = editorial,
            NarrativePotential = narrative,
            Status = TopicStatus.Approved,
            IsDemo = true,
            CreatedAt = now,
            UpdatedAt = now
        };
        var research = new Research
        {
            TopicId = topic.Id,
            ChannelId = channel.Id,
            Summary = template.Summary,
            ClaimsJson = JsonHelper.Serialize(claims),
            ReliabilityScore = reliability,
            Status = ResearchStatus.Approved,
            SearchProvider = "demo",
            SynthesisProvider = "demo-simulado",
            Query = $"demo: {template.Category.PtBr()}",
            IsDemo = true,
            AccessedAt = now,
            CreatedAt = now
        };
        foreach (var s in sources) s.ResearchId = research.Id;

        _db.Topics.Add(topic);
        _db.Researches.Add(research);
        _db.Sources.AddRange(sources);
        production.TopicId = topic.Id;
        production.ResearchId = research.Id;
        production.UpdatedAt = now;
        await _db.SaveChangesAsync(ct);

        return (research, new AgentRunOutput
        {
            OutputSummary = $"MODO DEMONSTRAÇÃO — pauta simulada \"{topic.Title}\". Nenhuma pesquisa real foi feita.",
            Provider = "demo",
            CostUsd = 0m
        });
    }

    // -------------------- Helpers estáticos (testáveis) --------------------

    public static int EffectiveMinReliability(Channel channel)
    {
        if (channel.MinReliabilityScore > 0) return channel.MinReliabilityScore;
        return 55;
    }

    public static ContentCategory PickCategory(Channel channel, IReadOnlyCollection<ContentCategory> existingCategories)
    {
        var focus = ParseFocus(channel.CategoryFocus);
        if (focus.Count == 0) focus = [.. Enum.GetValues<ContentCategory>()];
        return focus
            .OrderBy(c => existingCategories.Count(x => x == c))
            .ThenBy(c => c)
            .First();
    }

    public static List<ContentCategory> ParseFocus(string? focus)
    {
        var list = new List<ContentCategory>();
        if (string.IsNullOrWhiteSpace(focus)) return list;
        foreach (var part in focus.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            if (Enum.TryParse<ContentCategory>(part, true, out var c) && !list.Contains(c)) list.Add(c);
        return list;
    }

    private static readonly Dictionary<ContentCategory, string[]> QueryTemplates = new()
    {
        [ContentCategory.Mystery] = ["mistérios reais documentados", "casos misteriosos sem explicação", "enigmas da história documentados"],
        [ContentCategory.History] = ["eventos históricos pouco conhecidos", "episódios marcantes da história do Brasil", "fatos históricos documentados"],
        [ContentCategory.AbandonedPlace] = ["lugares abandonados história", "cidades abandonadas no mundo", "locais abandonados com história"],
        [ContentCategory.Legend] = ["lendas brasileiras origem e história", "lendas folclóricas brasileiras", "lendas urbanas documentadas"],
        [ContentCategory.Unexplained] = ["fenômenos inexplicados documentados", "fenômenos naturais raros e curiosos", "mistérios da ciência sem explicação"],
        [ContentCategory.Curiosities] = ["curiosidades históricas documentadas", "fatos curiosos da história", "curiosidades científicas comprovadas"]
    };

    public static List<string> BuildQueries(ContentCategory category, string? topicHint, int existingTopicCount)
    {
        var queries = new List<string>();
        if (!string.IsNullOrWhiteSpace(topicHint))
        {
            queries.Add(topicHint.Trim());
            queries.Add($"{topicHint.Trim()} história documentada");
        }
        var templates = QueryTemplates[category];
        for (var i = 0; i < templates.Length; i++)
            queries.Add(templates[(existingTopicCount + i) % templates.Length]);
        return queries.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    public static bool IsDuplicateTitle(string candidateTitle, IEnumerable<string> existingTitles, out string? duplicateOf, double threshold = 0.6)
    {
        duplicateOf = null;
        var candidate = TextAnalysis.Normalize(candidateTitle);
        if (string.IsNullOrWhiteSpace(candidate)) return false;
        var best = 0.0;
        foreach (var existing in existingTitles)
        {
            var sim = TextAnalysis.Similarity(candidateTitle, existing);
            if (sim > best) { best = sim; if (sim >= threshold) duplicateOf = existing; }
        }
        return best >= threshold;
    }

    private static ContentCategory ParseCategory(string? value, ContentCategory fallback)
        => Enum.TryParse<ContentCategory>(value, true, out var parsed) ? parsed : fallback;

    private static string CleanWikiTitle(string title)
        => title.Replace(" – Wikipédia, a enciclopédia livre", "", StringComparison.OrdinalIgnoreCase)
                 .Replace(" - Wikipedia", "", StringComparison.OrdinalIgnoreCase).Trim();

    private static string BuildSourcesBlock(IReadOnlyList<SearchHit> hits, Dictionary<string, string> extracts)
    {
        var blocks = new List<string>();
        for (var i = 0; i < hits.Count; i++)
        {
            var h = hits[i];
            var sb = new System.Text.StringBuilder();
            sb.AppendLine($"[{i + 1}] Título: {CleanWikiTitle(h.Title)}");
            sb.AppendLine($"URL: {h.Url}");
            sb.AppendLine($"Publicador: {h.Publisher}");
            if (!string.IsNullOrWhiteSpace(h.Snippet)) sb.AppendLine($"Trecho: {TextAnalysis.Truncate(h.Snippet.Trim(), 500)}");
            if (extracts.TryGetValue(h.Url, out var extract)) sb.AppendLine($"Texto da fonte: {TextAnalysis.Truncate(extract, 1400)}");
            blocks.Add(sb.ToString());
        }
        return string.Join("\n", blocks);
    }

    private static ResearchDraft SanitizeDraft(ResearchDraft draft, HashSet<string> allowedUrls, IReadOnlyList<SearchHit> hits, ContentCategory category)
    {
        var firstUrl = hits[0].Url;
        draft.Title = string.IsNullOrWhiteSpace(draft.Title) ? CleanWikiTitle(hits[0].Title) : draft.Title.Trim();
        draft.Summary = string.IsNullOrWhiteSpace(draft.Summary) ? TextAnalysis.Truncate(hits[0].Snippet, 400) : draft.Summary.Trim();
        draft.Category = ParseCategory(draft.Category, category).ToString();

        var claims = new List<ResearchClaim>();
        foreach (var claim in draft.Claims ?? [])
        {
            if (string.IsNullOrWhiteSpace(claim.Text)) continue;
            var url = claim.SourceUrl?.Trim();
            if (string.IsNullOrWhiteSpace(url) || !allowedUrls.Contains(url))
                url = FindMatchingUrl(claim.Text, hits) ?? firstUrl;
            claims.Add(new ResearchClaim { Kind = claim.Kind, Text = claim.Text.Trim(), SourceUrl = url });
        }
        draft.Claims = claims;
        draft.Keywords = (draft.Keywords ?? []).Where(k => !string.IsNullOrWhiteSpace(k)).Select(k => k.Trim()).Take(10).ToList();
        if (draft.Keywords.Count == 0) draft.Keywords = TextAnalysis.Tokenize(draft.Title).Take(6).ToList();
        draft.NarrativePotential = Math.Clamp(draft.NarrativePotential, 0, 100);
        draft.EditorialScore = Math.Clamp(draft.EditorialScore, 0, 100);
        return draft;
    }

    private static string? FindMatchingUrl(string text, IReadOnlyList<SearchHit> hits)
    {
        SearchHit? best = null;
        var bestScore = 0.0;
        foreach (var hit in hits)
        {
            var score = TextAnalysis.Similarity(text, hit.Snippet + " " + hit.Title);
            if (score > bestScore) { bestScore = score; best = hit; }
        }
        return best?.Url;
    }

    private static ResearchDraft BuildExtractiveDraft(IReadOnlyList<SearchHit> hits, Dictionary<string, string> extracts, ContentCategory category)
    {
        var claims = new List<ResearchClaim>();
        var summaryParts = new List<string>();
        foreach (var hit in hits.Take(3))
        {
            var title = CleanWikiTitle(hit.Title);
            var body = extracts.TryGetValue(hit.Url, out var e) ? e : hit.Snippet;
            var sentences = TextAnalysis.ExtractSentences(body)
                .Where(s => s.Length >= 40 && !s.StartsWith("See also", StringComparison.OrdinalIgnoreCase))
                .Take(3).ToList();
            if (sentences.Count == 0 && !string.IsNullOrWhiteSpace(hit.Snippet))
                sentences.Add(hit.Snippet.Trim());
            foreach (var sentence in sentences)
                claims.Add(new ResearchClaim { Kind = ClaimKind.Fact, Text = TextAnalysis.Truncate(sentence.Trim(), 420), SourceUrl = hit.Url });
            if (summaryParts.Count < 3 && sentences.Count > 0)
                summaryParts.Add(TextAnalysis.Truncate(sentences[0].Trim(), 260));
        }

        // Sem LLM a síntese é extrativa: hipóteses e lendas não são inferidas automaticamente.
        var firstTitle = CleanWikiTitle(hits[0].Title);
        var summary = summaryParts.Count > 0 ? string.Join(" ", summaryParts) : $"Pauta baseada em {firstTitle}.";
        var factCount = claims.Count(c => c.Kind == ClaimKind.Fact);
        return new ResearchDraft
        {
            Title = firstTitle,
            Summary = TextAnalysis.Truncate(summary, 700),
            Category = category.ToString(),
            Claims = claims,
            Keywords = TextAnalysis.Tokenize(firstTitle + " " + string.Join(" ", hits.Take(2).Select(h => h.Title))).Take(8).ToList(),
            NarrativePotential = ResearchScoring.ComputeNarrativePotential(factCount, 0, 0),
            EditorialScore = 0
        };
    }

    private static Source BuildSource(SearchHit hit, DateTime accessedAt)
    {
        var url = hit.Url.Trim();
        var host = Uri.TryCreate(url, UriKind.Absolute, out var uri) ? uri.Host.ToLowerInvariant() : string.Empty;
        SourceKind kind;
        ReliabilityLevel reliability;
        if (host.Contains("wikipedia.org"))
        {
            kind = SourceKind.Encyclopedia;
            reliability = ReliabilityLevel.High;
        }
        else if (host.EndsWith(".gov") || host.EndsWith(".gov.br") || host.EndsWith(".gov.uk") || host.Contains(".gov."))
        {
            kind = SourceKind.OfficialData;
            reliability = ReliabilityLevel.High;
        }
        else if (host.EndsWith(".edu") || host.Contains(".edu.") || host.Contains("arxiv.org") || host.Contains("scielo") || host.Contains("doi.org"))
        {
            kind = SourceKind.Academic;
            reliability = ReliabilityLevel.High;
        }
        else if (host.Contains("g1.globo") || host.Contains("bbc.") || host.Contains("folha") || host.Contains("estadao") || host.Contains("agenciabrasil") || host.Contains("elpais"))
        {
            kind = SourceKind.News;
            reliability = ReliabilityLevel.Medium;
        }
        else
        {
            kind = SourceKind.Other;
            reliability = ReliabilityLevel.Medium;
        }

        return new Source
        {
            Title = TextAnalysis.Truncate(CleanWikiTitle(hit.Title), 300),
            Url = url,
            Publisher = string.IsNullOrWhiteSpace(hit.Publisher) ? host : TextAnalysis.Truncate(hit.Publisher, 150),
            Kind = kind,
            Reliability = reliability,
            PublishedAt = hit.PublishedAt,
            AccessedAt = accessedAt
        };
    }

    private sealed record TopicRef(Guid Id, string Title, ContentCategory Category, Guid? ChannelId);
}
