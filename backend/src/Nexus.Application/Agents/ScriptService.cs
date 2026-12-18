using System.Text;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Nexus.Application.Abstractions;
using Nexus.Application.Common;
using Nexus.Application.Services;
using Nexus.Domain;
using Nexus.Domain.Entities;

namespace Nexus.Application.Agents;

/// <summary>
/// Script Agent: transforma pesquisas aprovadas em roteiros originais em português brasileiro,
/// mantendo histórico de versões e metadados (título, descrição, hashtags, palavras-chave).
/// </summary>
public sealed class ScriptService
{
    private static readonly Regex HashtagCleanRegex = new(@"[^\p{L}\p{N}_]", RegexOptions.Compiled);
    private readonly INexusDbContext _db;
    private readonly ILlmRouter _llmRouter;
    private readonly IClock _clock;
    private readonly ILogger<ScriptService> _logger;

    public ScriptService(INexusDbContext db, ILlmRouter llmRouter, IClock clock, ILogger<ScriptService> logger)
    {
        _db = db;
        _llmRouter = llmRouter;
        _clock = clock;
        _logger = logger;
    }

    private sealed class ScriptDraft
    {
        public string Title { get; set; } = string.Empty;
        public string Hook { get; set; } = string.Empty;
        public string Narration { get; set; } = string.Empty;
        public string Description { get; set; } = string.Empty;
        public List<string> Hashtags { get; set; } = [];
        public List<string> Keywords { get; set; } = [];
    }

    public async Task<(Script Script, AgentRunOutput Output)> GenerateAsync(
        Production production, Channel channel, bool isDemo, Agent agent, bool forceRegenerate, CancellationToken ct)
    {
        if (production.ScriptId is Guid scriptId && !forceRegenerate)
        {
            var existing = await _db.Scripts.Include(s => s.Scenes).FirstOrDefaultAsync(s => s.Id == scriptId, ct);
            if (existing is not null)
            {
                return (existing, new AgentRunOutput { OutputSummary = $"Roteiro existente reutilizado: {existing.Title}", Provider = "reused" });
            }
        }

        if (production.TopicId is null || production.ResearchId is null)
            throw new ValidationException("A produção ainda não possui pauta/pesquisa para gerar o roteiro.");

        var topic = await _db.Topics.FirstOrDefaultAsync(t => t.Id == production.TopicId, ct)
                    ?? throw new NotFoundException("Pauta (topic) não encontrada para a produção.");
        var research = await _db.Researches.Include(r => r.Sources).FirstOrDefaultAsync(r => r.Id == production.ResearchId, ct)
                       ?? throw new NotFoundException("Pesquisa não encontrada para a produção.");

        var targetDuration = Math.Clamp(channel.TargetDurationSeconds, 15, 170);
        var targetWords = Math.Max(40, (int)Math.Round(targetDuration * 2.3));

        ScriptDraft draft;
        LlmResponse? llm = null;
        string author;

        if (isDemo)
        {
            draft = BuildDemoDraft(topic, research, channel, targetWords);
            author = "demo";
        }
        else
        {
            var llmProvider = _llmRouter.Resolve(agent.Provider);
            var researchBlock = BuildResearchBlock(topic, research);
            var request = new LlmRequest
            {
                SystemPrompt = Prompts.ScriptSystem,
                UserPrompt = Prompts.ScriptUserPrompt(channel.Name, targetDuration, targetWords, researchBlock),
                Temperature = agent.Temperature,
                Model = string.IsNullOrWhiteSpace(agent.Model) ? null : agent.Model,
                MaxTokens = 2600,
                Purpose = "script"
            };

            llm = await llmProvider.CompleteAsync(request, ct);
            var parsed = JsonHelper.DeserializeFromLlm<ScriptDraft>(llm.Text);
            if (parsed is null || string.IsNullOrWhiteSpace(parsed.Narration) || parsed.Narration.Trim().Length < 100)
                throw new ExternalServiceException("O Script Agent não retornou um roteiro válido (JSON/narração ausente).", retryable: true);

            // Uma tentativa corretiva caso o roteiro contenha termos sensacionalistas proibidos.
            var sensational = TextAnalysis.FindSensationalism(parsed.Narration);
            if (sensational.Count > 0)
            {
                _logger.LogWarning("Roteiro com termos sensacionalistas detectados: {Terms}. Solicitando correção.", string.Join(", ", sensational));
                var retryRequest = request with
                {
                    UserPrompt = request.UserPrompt + $"\n\nATENÇÃO: a tentativa anterior usou termos sensacionalistas proibidos ({string.Join(", ", sensational)}). Reescreva sem esses termos, mantendo o mesmo formato JSON."
                };
                var retryResponse = await llmProvider.CompleteAsync(retryRequest, ct);
                var retryParsed = JsonHelper.DeserializeFromLlm<ScriptDraft>(retryResponse.Text);
                if (retryParsed is not null && !string.IsNullOrWhiteSpace(retryParsed.Narration))
                {
                    llm = new LlmResponse
                    {
                        Text = retryResponse.Text,
                        Provider = retryResponse.Provider,
                        Model = retryResponse.Model,
                        TokensIn = llm.TokensIn + retryResponse.TokensIn,
                        TokensOut = llm.TokensOut + retryResponse.TokensOut,
                        CostUsd = llm.CostUsd + retryResponse.CostUsd,
                        IsDemo = retryResponse.IsDemo
                    };
                    parsed = retryParsed;
                }
                var remaining = TextAnalysis.FindSensationalism(parsed.Narration);
                if (remaining.Count > 0)
                    throw new ContentPolicyException($"O roteiro gerado continua usando termos sensacionalistas proibidos: {string.Join(", ", remaining)}.");
            }
            draft = parsed;
            author = llm.Provider;
        }

        // Sanitização e normalização.
        var narration = Regex.Replace(draft.Narration ?? string.Empty, @"\s+", " ").Trim();
        if (narration.Length < 80) throw new ContentPolicyException("O roteiro gerado é curto demais para virar um vídeo.");
        var title = TextAnalysis.Truncate(Regex.Replace(draft.Title ?? string.Empty, @"\s+", " ").Trim(), 100);
        if (string.IsNullOrWhiteSpace(title)) title = TextAnalysis.Truncate(topic.Title, 100);
        var hook = Regex.Replace(draft.Hook ?? string.Empty, @"\s+", " ").Trim();
        if (string.IsNullOrWhiteSpace(hook))
        {
            var sentences = TextAnalysis.ExtractSentences(narration);
            hook = sentences.Count > 0 ? sentences[0] : narration[..Math.Min(120, narration.Length)];
        }
        var hashtags = NormalizeHashtags(draft.Hashtags);
        if (hashtags.Count == 0) hashtags = NormalizeHashtags(JsonHelper.DeserializeStringList(topic.KeywordsJson));
        var keywords = (draft.Keywords ?? []).Where(k => !string.IsNullOrWhiteSpace(k)).Select(k => k.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).Take(10).ToList();
        if (keywords.Count == 0) keywords = JsonHelper.DeserializeStringList(topic.KeywordsJson).ToList();
        var description = TextAnalysis.Truncate(Regex.Replace(draft.Description ?? string.Empty, @"\s+", " ").Trim(), 1800);
        if (string.IsNullOrWhiteSpace(description)) description = TextAnalysis.Truncate(topic.Summary, 300);
        if (hashtags.Count > 0 && !description.Contains('#'))
            description = TextAnalysis.Truncate(description + "\n\n" + string.Join(" ", hashtags), 1800);

        var now = _clock.UtcNow;
        var estimatedDuration = Script.EstimateDurationSeconds(narration);

        Script? script = null;
        if (production.ScriptId is Guid existingId)
        {
            script = await _db.Scripts.Include(s => s.Scenes).FirstOrDefaultAsync(s => s.Id == existingId, ct);
            if (script is not null && forceRegenerate && script.Scenes.Count > 0)
            {
                _db.Scenes.RemoveRange(script.Scenes);
                script.Scenes.Clear();
            }
        }

        if (script is null)
        {
            script = new Script
            {
                TopicId = topic.Id,
                ResearchId = research.Id,
                ChannelId = channel.Id,
                CurrentVersion = 1,
                CreatedAt = now
            };
            _db.Scripts.Add(script);
        }
        else if (forceRegenerate)
        {
            script.CurrentVersion++;
        }

        script.Title = title;
        script.Hook = hook;
        script.Narration = narration;
        script.Description = description;
        script.HashtagsJson = JsonHelper.Serialize(hashtags);
        script.KeywordsJson = JsonHelper.Serialize(keywords);
        script.EstimatedDurationSeconds = estimatedDuration;
        script.Status = ScriptStatus.Approved;
        script.LlmProvider = isDemo ? "demo" : (llm?.Provider ?? string.Empty);
        script.Model = llm?.Model ?? string.Empty;
        script.IsDemo = isDemo;
        script.UpdatedAt = now;
        if (script.Id == Guid.Empty) script.Id = Guid.NewGuid();

        _db.ScriptVersions.Add(new ScriptVersion
        {
            ScriptId = script.Id,
            Version = script.CurrentVersion,
            Title = title,
            Hook = hook,
            Narration = narration,
            Description = description,
            ChangeNote = forceRegenerate ? "Roteiro regenerado pelo Script Agent" : "Versão inicial gerada pelo Script Agent",
            Author = author,
            CreatedAt = now
        });

        topic.Status = TopicStatus.Used;
        topic.UsedAt ??= now;
        topic.UpdatedAt = now;
        research.Status = ResearchStatus.Approved;
        production.ScriptId = script.Id;
        production.UpdatedAt = now;
        await _db.SaveChangesAsync(ct);

        var output = new AgentRunOutput
        {
            OutputSummary = $"Roteiro \"{title}\" v{script.CurrentVersion} — {narration.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length} palavras, ~{estimatedDuration}s, {hashtags.Count} hashtags.",
            Provider = isDemo ? "demo" : (llm?.Provider ?? string.Empty),
            Model = llm?.Model,
            TokensIn = llm?.TokensIn ?? 0,
            TokensOut = llm?.TokensOut ?? 0,
            CostUsd = llm?.CostUsd ?? 0m,
            CostQuantity = (llm?.TokensIn ?? 0) + (llm?.TokensOut ?? 0),
            CostUnit = "tokens",
            CostCategory = CostCategory.Llm
        };
        return (script, output);
    }

    public static List<string> NormalizeHashtags(IEnumerable<string>? raw)
    {
        var result = new List<string>();
        if (raw is null) return result;
        foreach (var item in raw)
        {
            if (string.IsNullOrWhiteSpace(item)) continue;
            var cleaned = HashtagCleanRegex.Replace(item.Trim().TrimStart('#'), "");
            if (cleaned.Length < 2) continue;
            var tag = "#" + cleaned;
            if (!result.Contains(tag, StringComparer.OrdinalIgnoreCase)) result.Add(tag);
            if (result.Count >= 8) break;
        }
        return result;
    }

    public static string BuildResearchBlock(Topic topic, Research research)
    {
        var claims = JsonHelper.Deserialize<List<ResearchClaim>>(research.ClaimsJson) ?? [];
        var sb = new StringBuilder();
        sb.AppendLine($"Título da pauta: {topic.Title}");
        sb.AppendLine($"Categoria: {topic.Category.PtBr()}");
        sb.AppendLine($"Resumo: {research.Summary}");
        sb.AppendLine("Afirmações classificadas:");
        foreach (var claim in claims)
        {
            var label = claim.Kind switch
            {
                ClaimKind.Fact => "FATO",
                ClaimKind.Hypothesis => "HIPÓTESE",
                ClaimKind.Legend => "LENDA",
                _ => "ESPECULAÇÃO"
            };
            sb.AppendLine($"- [{label}] {claim.Text} (fonte: {claim.SourceUrl})");
        }
        if (research.Sources.Count > 0)
        {
            sb.AppendLine("Fontes:");
            foreach (var s in research.Sources)
                sb.AppendLine($"- {s.Title} — {s.Url} ({s.Publisher}, consultado em {s.AccessedAt:yyyy-MM-dd})");
        }
        sb.AppendLine($"Grau de confiabilidade da pesquisa: {research.ReliabilityScore}/100.");
        return sb.ToString();
    }

    private static ScriptDraft BuildDemoDraft(Topic topic, Research research, Channel channel, int targetWords)
    {
        var claims = JsonHelper.Deserialize<List<ResearchClaim>>(research.ClaimsJson) ?? [];
        var facts = claims.Where(c => c.Kind == ClaimKind.Fact).Select(c => c.Text.Replace("[Simulado] ", "")).ToList();
        var legends = claims.Where(c => c.Kind == ClaimKind.Legend).Select(c => c.Text.Replace("[Simulado] ", "")).ToList();
        var template = DemoSynthesizer.Topics.FirstOrDefault(t => topic.Title.StartsWith(t.Title, StringComparison.OrdinalIgnoreCase));
        string narration;
        if (template is not null)
        {
            narration = DemoSynthesizer.BuildDemoNarration(template, channel.Name, (int)Math.Round(targetWords / 2.3));
        }
        else
        {
            var sb = new StringBuilder();
            sb.Append($"[DEMO] {topic.Summary} ");
            sb.Append("Este é um roteiro simulado do NEXUS, gerado no modo demonstração, sem pesquisa real e sem gasto com APIs. ");
            foreach (var fact in facts) sb.Append($"Segundo a fonte simulada, {LowerFirst(fact)} ");
            foreach (var legend in legends) sb.Append($"Já entre as lendas registradas, {LowerFirst(legend)} ");
            sb.Append("O caso termina sem uma resposta definitiva. Comente o que você acha e siga o canal para mais mistérios de demonstração.");
            narration = sb.ToString();
            var words = narration.Split(' ', StringSplitOptions.RemoveEmptyEntries).ToList();
            while (words.Count < targetWords) { words.Add("O mistério permanece aberto para quem quiser tirar suas próprias conclusões."); if (words.Count > targetWords + 20) break; }
            narration = string.Join(" ", words.Take(targetWords + 10));
        }

        var sentences = TextAnalysis.ExtractSentences(narration);
        var hook = sentences.Count > 0 ? sentences[0] : narration[..Math.Min(100, narration.Length)];
        var keywords = JsonHelper.DeserializeStringList(topic.KeywordsJson).ToList();
        if (keywords.Count == 0) keywords = ["demonstração", "nexus", "conteúdo simulado"];
        return new ScriptDraft
        {
            Title = TextAnalysis.Truncate(topic.Title, 100),
            Hook = hook,
            Narration = narration,
            Description = $"{topic.Summary}\n\nConteúdo de demonstração gerado automaticamente pelo NEXUS (simulado, sem fontes reais).",
            Hashtags = ["#demo", "#nexus", "#conteudosimulado", .. keywords.Take(4).Select(k => "#" + Regex.Replace(TextAnalysis.Normalize(k), " ", ""))],
            Keywords = keywords
        };
    }

    private static string LowerFirst(string text) => string.IsNullOrEmpty(text) ? text : char.ToLowerInvariant(text[0]) + text[1..];
}
