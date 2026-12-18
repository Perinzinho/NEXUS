using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Nexus.Application.Abstractions;
using Nexus.Application.Common;
using Nexus.Application.Services;
using Nexus.Domain;
using Nexus.Domain.Entities;

namespace Nexus.Application.Agents;

/// <summary>
/// Art Director Agent: converte o roteiro em storyboard (cenas com trecho da narração, duração estimada,
/// descrição visual, prompt de imagem, movimento de câmera, efeitos e transição), mantendo a identidade visual do canal.
/// </summary>
public sealed class StoryboardService
{
    private static readonly string[] AllowedMovements = ["zoom-in", "zoom-out", "pan-left", "pan-right", "pan-up", "pan-down"];
    private static readonly string[] AllowedEffects = ["film-grain", "vignette", "flicker", "none"];
    private static readonly string[] AllowedTransitions = ["fade", "cut", "slide"];

    private readonly INexusDbContext _db;
    private readonly ILlmRouter _llmRouter;
    private readonly IClock _clock;
    private readonly ILogger<StoryboardService> _logger;

    public StoryboardService(INexusDbContext db, ILlmRouter llmRouter, IClock clock, ILogger<StoryboardService> logger)
    {
        _db = db;
        _llmRouter = llmRouter;
        _clock = clock;
        _logger = logger;
    }

    private sealed class StoryboardDraft
    {
        public List<SceneDraft> Scenes { get; set; } = [];
    }

    private sealed class SceneDraft
    {
        public int Number { get; set; }
        public string VisualDescription { get; set; } = string.Empty;
        public string ImagePrompt { get; set; } = string.Empty;
        public string CameraMovement { get; set; } = string.Empty;
        public List<string> Effects { get; set; } = [];
        public string Transition { get; set; } = string.Empty;
    }

    public async Task<(List<Scene> Scenes, AgentRunOutput Output)> GenerateAsync(
        Production production, Channel channel, bool isDemo, Agent agent, Script script, ContentCategory category, bool forceRegenerate, CancellationToken ct)
    {
        var existing = await _db.Scenes.Where(s => s.ScriptId == script.Id).OrderBy(s => s.Number).ToListAsync(ct);
        if (existing.Count > 0 && !forceRegenerate)
            return (existing, new AgentRunOutput { OutputSummary = $"{existing.Count} cenas existentes reutilizadas.", Provider = "reused" });

        if (existing.Count > 0)
        {
            _db.Scenes.RemoveRange(existing);
            await _db.SaveChangesAsync(ct);
        }

        var planned = ScenePlanner.Plan(script.Narration);
        if (planned.Count == 0) throw new ValidationException("O roteiro não possui narração suficiente para criar cenas.");

        Dictionary<int, SceneDraft>? llmScenes = null;
        LlmResponse? llm = null;
        if (!isDemo)
        {
            var llmProvider = _llmRouter.ResolveOptional(agent.Provider);
            if (llmProvider is not null)
            {
                try
                {
                    var request = new LlmRequest
                    {
                        SystemPrompt = Prompts.StoryboardSystem,
                        UserPrompt = Prompts.StoryboardUserPrompt(channel.VisualStylePrompt, category.PtBr(), planned.Select(p => (p.Number, p.Excerpt)).ToList()),
                        Temperature = agent.Temperature,
                        Model = string.IsNullOrWhiteSpace(agent.Model) ? null : agent.Model,
                        MaxTokens = 3500,
                        Purpose = "storyboard"
                    };
                    llm = await llmProvider.CompleteAsync(request, ct);
                    var draft = JsonHelper.DeserializeFromLlm<StoryboardDraft>(llm.Text);
                    if (draft?.Scenes is { Count: > 0 })
                        llmScenes = draft.Scenes.GroupBy(s => s.Number).ToDictionary(g => g.Key, g => g.First());
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Falha ao gerar storyboard por LLM; usando direção visual padrão do canal.");
                    llm = null;
                }
            }
        }

        var now = _clock.UtcNow;
        var scenes = new List<Scene>();
        double cursor = 0;
        foreach (var item in planned)
        {
            var useLlm = llmScenes is not null && llmScenes.TryGetValue(item.Number, out var d) && !string.IsNullOrWhiteSpace(d.ImagePrompt);
            var draft = useLlm ? llmScenes![item.Number] : BuildFallbackScene(item, channel, category, llmScenes is not null);
            var movement = NormalizeChoice(draft.CameraMovement, AllowedMovements, DefaultMovement(item.Number));
            var transition = NormalizeChoice(draft.Transition, AllowedTransitions, "fade");
            var effects = (draft.Effects ?? []).Select(e => e.Trim().ToLowerInvariant()).Where(e => AllowedEffects.Contains(e)).Distinct().Take(3).ToList();
            if (effects.Count == 0) effects.Add("vignette");

            var duration = Math.Round(item.EstimatedSeconds, 2);
            var scene = new Scene
            {
                ScriptId = script.Id,
                Number = item.Number,
                NarrationExcerpt = item.Excerpt,
                DurationSeconds = duration,
                StartSeconds = Math.Round(cursor, 2),
                EndSeconds = Math.Round(cursor + duration, 2),
                VisualDescription = TextAnalysis.Truncate(string.IsNullOrWhiteSpace(draft.VisualDescription) ? $"Cena {item.Number} de {category.PtBr()}." : draft.VisualDescription.Trim(), 600),
                ImagePrompt = TextAnalysis.Truncate(draft.ImagePrompt.Trim(), 1800),
                CameraMovement = movement,
                EffectsJson = JsonHelper.Serialize(effects),
                Transition = transition,
                Status = SceneStatus.Pending,
                CreatedAt = now,
                UpdatedAt = now
            };
            scenes.Add(scene);
            cursor += duration;
        }

        _db.Scenes.AddRange(scenes);
        production.UpdatedAt = now;
        await _db.SaveChangesAsync(ct);

        var provider = isDemo ? "demo" : (llm is not null ? llm.Provider : "template");
        return (scenes, new AgentRunOutput
        {
            OutputSummary = $"{scenes.Count} cenas criadas (duração estimada {cursor:0.0}s), direção visual: {provider}.",
            Provider = provider,
            Model = llm?.Model,
            TokensIn = llm?.TokensIn ?? 0,
            TokensOut = llm?.TokensOut ?? 0,
            CostUsd = llm?.CostUsd ?? 0m,
            CostQuantity = (llm?.TokensIn ?? 0) + (llm?.TokensOut ?? 0),
            CostUnit = "tokens",
            CostCategory = CostCategory.Llm
        });
    }

    private static string DefaultMovement(int number) => AllowedMovements[(number - 1) % AllowedMovements.Length];

    private static string NormalizeChoice(string? value, string[] allowed, string fallback)
    {
        if (string.IsNullOrWhiteSpace(value)) return fallback;
        var normalized = value.Trim().ToLowerInvariant().Replace('_', '-');
        return allowed.Contains(normalized) ? normalized : fallback;
    }

    private static readonly Dictionary<ContentCategory, (string Pt, string En)> CategoryImagery = new()
    {
        [ContentCategory.Mystery] = ("mistério envolto em névoa, pistas ambíguas e sombras", "a mysterious scene wrapped in fog, ambiguous clues and deep shadows"),
        [ContentCategory.History] = ("cenário histórico autêntico, texturas envelhecidas e luz dourada", "an authentic historical setting with aged textures and golden light"),
        [ContentCategory.AbandonedPlace] = ("lugar abandonado tomado pela natureza, silêncio e decadência", "an abandoned place reclaimed by nature, silence and decay"),
        [ContentCategory.Legend] = ("atmosfera de lenda e folclore, luz de luar e bruma", "a folklore legend atmosphere, moonlight and mist"),
        [ContentCategory.Unexplained] = ("fenômeno intrigante no céu ou na paisagem, escala grandiosa", "an intriguing unexplained phenomenon in the sky or landscape, grand scale"),
        [ContentCategory.Curiosities] = ("cena curiosa e detalhada que desperta interesse", "a curious detailed scene that sparks interest")
    };

    private static SceneDraft BuildFallbackScene(ScenePlanner.PlannedScene item, Channel channel, ContentCategory category, bool hadLlm)
    {
        var imagery = CategoryImagery[category];
        var tokens = TextAnalysis.Tokenize(item.Excerpt).Take(6).ToList();
        var keywordsEn = string.Join(", ", tokens);
        return new SceneDraft
        {
            Number = item.Number,
            VisualDescription = $"{char.ToUpperInvariant(imagery.Pt[0])}{imagery.Pt[1..]}, retratando: {TextAnalysis.Truncate(item.Excerpt, 180)}",
            ImagePrompt = $"Cinematic vertical 9:16 composition, {imagery.En}, dramatic lighting, professional photography composition, suspenseful atmosphere, high detail, color palette of deep teal, slate grey and muted green. Visual mood inspired by the narration about: {keywordsEn}. No text, no letters, no captions, no watermarks, no people looking at camera. Style: {channel.VisualStylePrompt}.",
            CameraMovement = DefaultMovement(item.Number),
            Effects = ["vignette"],
            Transition = hadLlm ? "fade" : (item.Number % 2 == 0 ? "fade" : "cut")
        };
    }
}
