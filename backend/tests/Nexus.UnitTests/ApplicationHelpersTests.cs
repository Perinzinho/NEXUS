using Nexus.Application.Agents;
using Nexus.Application.Services;
using Nexus.Domain;
using Nexus.Domain.Entities;

namespace Nexus.UnitTests;

public class PublishingHelpersTests
{
    [Fact]
    public void IdempotencyKey_uses_platform_account_or_demo_marker()
    {
        var video = Guid.Parse("50005862-225a-4193-bf1a-342bee8c50e3");
        var account = Guid.Parse("f86f6b48-f778-4c5d-8c8a-98d3642d0081");

        Assert.Equal("pub:50005862225a4193bf1a342bee8c50e3:YouTubeShorts:demo",
            PublishingService.BuildIdempotencyKey(video, Platform.YouTubeShorts, null));
        Assert.Equal("pub:50005862225a4193bf1a342bee8c50e3:InstagramReels:demo",
            PublishingService.BuildIdempotencyKey(video, Platform.InstagramReels, null));
        Assert.Equal("pub:50005862225a4193bf1a342bee8c50e3:TikTok:demo",
            PublishingService.BuildIdempotencyKey(video, Platform.TikTok, null));
        Assert.Equal("pub:50005862225a4193bf1a342bee8c50e3:YouTubeShorts:f86f6b48f7784c5d8c8a98d3642d0081",
            PublishingService.BuildIdempotencyKey(video, Platform.YouTubeShorts, account));
        Assert.NotEqual(
            PublishingService.BuildIdempotencyKey(video, Platform.YouTubeShorts, null),
            PublishingService.BuildIdempotencyKey(video, Platform.YouTubeShorts, account));
    }

    [Theory]
    [InlineData(0, 30)]
    [InlineData(1, 60)]
    [InlineData(2, 120)]
    [InlineData(3, 240)]
    [InlineData(6, 1920)]
    [InlineData(7, 3600)]   // 30 * 2^7 = 3840 -> limitado a 3600
    [InlineData(10, 3600)]
    [InlineData(50, 3600)]
    public void NextBackoff_is_exponential_and_capped_at_one_hour(int attemptsDone, int expectedSeconds)
    {
        var now = new DateTime(2026, 12, 18, 12, 0, 0, DateTimeKind.Utc);
        var next = PublishingService.NextBackoff(now, attemptsDone);
        Assert.Equal(now.AddSeconds(expectedSeconds), next);
        Assert.Equal(DateTimeKind.Utc, next.Kind);
    }

    [Fact]
    public void NextBackoff_cap_constant_is_one_hour()
    {
        Assert.Equal(3600, PublishingService.MaxBackoffSeconds);
        var now = new DateTime(2026, 12, 18, 12, 0, 0, DateTimeKind.Utc);
        Assert.Equal(now.AddHours(1), PublishingService.NextBackoff(now, 1000));
    }

    [Fact]
    public void PublicVideoUrl_uses_template_placeholders_or_appends_file_name()
    {
        var video = new Video
        {
            Id = Guid.Parse("50005862-225a-4193-bf1a-342bee8c50e3"),
            FileName = "nexus final 01.mp4",
            RelativePath = "videos/2026/prod/video.mp4"
        };

        Assert.Null(PublishingService.BuildPublicVideoUrl(null, video));
        Assert.Null(PublishingService.BuildPublicVideoUrl("   ", video));
        Assert.Equal(
            "https://cdn.exemplo.com/nexus/nexus%20final%2001.mp4",
            PublishingService.BuildPublicVideoUrl("https://cdn.exemplo.com/nexus/{videoFile}", video));
        Assert.Equal(
            "https://cdn.exemplo.com/nexus/50005862225a4193bf1a342bee8c50e3.mp4",
            PublishingService.BuildPublicVideoUrl("https://cdn.exemplo.com/nexus/{videoId}.mp4", video));
        Assert.Equal(
            "https://cdn.exemplo.com/videos/2026/prod/video.mp4",
            PublishingService.BuildPublicVideoUrl("https://cdn.exemplo.com/{relativePath}", video));
        Assert.Equal(
            "https://cdn.exemplo.com/nexus/nexus%20final%2001.mp4",
            PublishingService.BuildPublicVideoUrl("https://cdn.exemplo.com/nexus/", video));
    }
}

public class AnalyticsRuleTests
{
    private static Metric M(Guid videoId, Platform platform, long views, long likes = 0, long comments = 0, long shares = 0) => new()
    {
        VideoId = videoId, Platform = platform, Views = views, Likes = likes, Comments = comments, Shares = shares
    };

    [Theory]
    [InlineData(0, 10, 5, 5, 0.0)]
    [InlineData(-100, 10, 5, 5, 0.0)]
    [InlineData(1000, 10, 5, 5, 2.0)]
    [InlineData(200, 4, 2, 2, 4.0)]
    public void EngagementRate_is_reactions_over_views_and_zero_without_views(long views, long likes, long comments, long shares, double expected)
        => Assert.Equal(expected, AnalyticsService.EngagementRate(M(Guid.NewGuid(), Platform.TikTok, views, likes, comments, shares)), 6);

    [Fact]
    public void No_metrics_means_no_recommendations()
    {
        var empty = AnalyticsService.BuildRuleRecommendations(
            [], new Dictionary<Guid, Platform>(), new Dictionary<Guid, ContentCategory>(), new Dictionary<Guid, DateTime?>());
        Assert.Empty(empty);
    }

    [Fact]
    public void Insufficient_data_produces_no_recommendations()
    {
        var video = Guid.NewGuid();
        var metrics = new List<Metric> { M(video, Platform.YouTubeShorts, 50, likes: 5) };
        var recs = AnalyticsService.BuildRuleRecommendations(
            metrics,
            new Dictionary<Guid, Platform> { [video] = Platform.YouTubeShorts },
            new Dictionary<Guid, ContentCategory> { [video] = ContentCategory.Mystery },
            new Dictionary<Guid, DateTime?> { [video] = new DateTime(2026, 12, 10, 9, 0, 0, DateTimeKind.Utc) });
        Assert.Empty(recs);
    }

    [Fact]
    public void Full_dataset_generates_platform_category_engagement_and_schedule_rules()
    {
        var v1 = Guid.NewGuid();
        var v2 = Guid.NewGuid();
        var v3 = Guid.NewGuid();
        var v4 = Guid.NewGuid();

        var metrics = new List<Metric>
        {
            M(v1, Platform.YouTubeShorts, 1000, likes: 15, comments: 3, shares: 2), // 2%
            M(v2, Platform.InstagramReels, 500, likes: 20, comments: 3, shares: 2), // 5% -> maior engajamento
            M(v3, Platform.TikTok, 200, likes: 3, comments: 1, shares: 0),          // 2%
            M(v4, Platform.YouTubeShorts, 300, likes: 5, comments: 0, shares: 1)    // 2%
        };
        var platformByVideo = new Dictionary<Guid, Platform>
        {
            [v1] = Platform.YouTubeShorts, [v2] = Platform.InstagramReels, [v3] = Platform.TikTok, [v4] = Platform.YouTubeShorts
        };
        var categoryByVideo = new Dictionary<Guid, ContentCategory>
        {
            [v1] = ContentCategory.Mystery, [v2] = ContentCategory.History, [v3] = ContentCategory.Mystery, [v4] = ContentCategory.History
        };
        DateTime Utc(int hour) => new(2026, 12, 10, hour, 0, 0, DateTimeKind.Utc);
        var publishedAtByVideo = new Dictionary<Guid, DateTime?>
        {
            [v1] = Utc(9), [v2] = Utc(9), [v3] = Utc(20), [v4] = Utc(9)
        };

        var recs = AnalyticsService.BuildRuleRecommendations(metrics, platformByVideo, categoryByVideo, publishedAtByVideo);

        Assert.Equal(4, recs.Count);
        Assert.Equal("Priorizar YouTube Shorts", recs[0].Title);
        Assert.Contains("YouTube Shorts", recs[0].Body);
        Assert.Contains("TikTok", recs[0].Basis);
        Assert.Contains("650", recs[0].Basis); // média (1000+300)/2
        Assert.Contains("200", recs[0].Basis); // média TikTok

        Assert.Equal("Apostar na categoria Mistérios", recs[1].Title);
        Assert.Contains("Mistérios", recs[1].Body);
        Assert.Contains("600", recs[1].Basis); // média (1000+200)/2

        Assert.Equal("Replicar o formato do vídeo com maior engajamento", recs[2].Title);
        Assert.Contains("Instagram Reels", recs[2].Basis);
        Assert.Contains("Taxa de engajamento", recs[2].Basis);

        Assert.Equal("Ajustar o horário de publicação", recs[3].Title);
        Assert.Contains("manhã", recs[3].Body);
        Assert.Contains("manhã 600", recs[3].Basis);
        Assert.Contains("noite 200", recs[3].Basis);

        Assert.All(recs, r =>
        {
            Assert.False(string.IsNullOrWhiteSpace(r.Title));
            Assert.False(string.IsNullOrWhiteSpace(r.Body));
            Assert.False(string.IsNullOrWhiteSpace(r.Basis));
        });
    }

    [Fact]
    public void Metrics_with_unknown_video_are_ignored_for_category_and_schedule_rules()
    {
        var known = Guid.NewGuid();
        var unknown = Guid.NewGuid();
        var metrics = new List<Metric>
        {
            M(known, Platform.YouTubeShorts, 100, likes: 10),
            M(unknown, Platform.YouTubeShorts, 5000, likes: 500)
        };
        var recs = AnalyticsService.BuildRuleRecommendations(
            metrics,
            new Dictionary<Guid, Platform> { [known] = Platform.YouTubeShorts },
            new Dictionary<Guid, ContentCategory> { [known] = ContentCategory.Mystery },
            new Dictionary<Guid, DateTime?> { [known] = new DateTime(2026, 12, 10, 9, 0, 0, DateTimeKind.Utc) });

        // Só uma plataforma, uma categoria e um vídeo datado; engajamento existe para ambos.
        // O desconhecido não tem plataforma no dicionário, então não entra em "dated" (que depende de withEngagement? não: dated usa publishedAtByVideo).
        // Como o desconhecido não tem data, dated.count = 1 < 4; categoria conta apenas 1; plataforma count = 1.
        var rec = Assert.Single(recs);
        Assert.Equal("Replicar o formato do vídeo com maior engajamento", rec.Title);
    }

    [Fact]
    public void View_threshold_of_100_is_required_for_engagement_rule()
    {
        var v1 = Guid.NewGuid();
        var v2 = Guid.NewGuid();
        var recs = AnalyticsService.BuildRuleRecommendations(
            [M(v1, Platform.YouTubeShorts, 100, likes: 10), M(v2, Platform.TikTok, 99, likes: 99)],
            new Dictionary<Guid, Platform> { [v1] = Platform.YouTubeShorts, [v2] = Platform.TikTok },
            new Dictionary<Guid, ContentCategory> { [v1] = ContentCategory.History, [v2] = ContentCategory.History },
            new Dictionary<Guid, DateTime?>());

        // Plataforma: YouTube (100) > TikTok (99) -> regra de plataforma.
        // Categoria: só History -> sem regra de categoria.
        // Engajamento: apenas v1 (>=100) -> regra.
        Assert.Equal(2, recs.Count);
        Assert.Equal("Priorizar YouTube Shorts", recs[0].Title);
        Assert.Equal("Replicar o formato do vídeo com maior engajamento", recs[1].Title);
        Assert.Contains("YouTube Shorts", recs[1].Basis);
    }
}

public class ScriptAndResearchHelperTests
{
    [Fact]
    public void NormalizeHashtags_cleans_dedupes_and_limits_to_eight()
    {
        var result = ScriptService.NormalizeHashtags(
        [
            "#Mistério", "mistério", "##Lenda Urbana!", "a", "   ", "###", "  #história@2026  ",
            "#um1", "#dois2", "#tres3", "#quatro4", "#cinco5", "#seis6", "#sete7", "#oito8", "#nove9"
        ]);

        Assert.Equal(8, result.Count);
        Assert.Equal(["#Mistério", "#LendaUrbana", "#história2026", "#um1", "#dois2", "#tres3", "#quatro4", "#cinco5"], result);
        Assert.DoesNotContain("#Mistério", result.Skip(1)); // duplicata case-insensitive removida
        Assert.All(result, h => Assert.StartsWith("#", h));
    }

    [Fact]
    public void NormalizeHashtags_handles_null_empty_and_short_tokens()
    {
        Assert.Empty(ScriptService.NormalizeHashtags(null));
        Assert.Empty(ScriptService.NormalizeHashtags([]));
        Assert.Empty(ScriptService.NormalizeHashtags(["#", "#a", "##b", "   ", "#!", "x"]));
        Assert.Equal(["#ok"], ScriptService.NormalizeHashtags(["ok", "OK", "#Ok"]));
    }

    [Fact]
    public void BuildQueries_includes_hint_variants_and_rotates_category_templates()
    {
        var history = new[]
        {
            "eventos históricos pouco conhecidos", "episódios marcantes da história do Brasil", "fatos históricos documentados"
        };

        Assert.Equal(history, ResearchService.BuildQueries(ContentCategory.History, null, 0));
        Assert.Equal([history[1], history[2], history[0]], ResearchService.BuildQueries(ContentCategory.History, "   ", 1));
        Assert.Equal([history[2], history[0], history[1]], ResearchService.BuildQueries(ContentCategory.History, null, 2));

        var withHint = ResearchService.BuildQueries(ContentCategory.History, "  farol antigo  ", 0);
        Assert.Equal(["farol antigo", "farol antigo história documentada", .. history], withHint);
    }

    [Fact]
    public void BuildQueries_removes_duplicates_between_hint_and_template()
    {
        var queries = ResearchService.BuildQueries(ContentCategory.History, "fatos históricos documentados", 2);
        // templates rotacionados: [fatos históricos documentados, eventos históricos pouco conhecidos, episódios marcantes...]
        Assert.Equal(4, queries.Count);
        Assert.Equal("fatos históricos documentados", queries[0]);
        Assert.Equal("fatos históricos documentados história documentada", queries[1]);
        Assert.Equal("eventos históricos pouco conhecidos", queries[2]);
        Assert.Equal("episódios marcantes da história do Brasil", queries[3]);
    }

    [Theory]
    [InlineData(ContentCategory.Mystery, 3)]
    [InlineData(ContentCategory.History, 3)]
    [InlineData(ContentCategory.AbandonedPlace, 3)]
    [InlineData(ContentCategory.Legend, 3)]
    [InlineData(ContentCategory.Unexplained, 3)]
    [InlineData(ContentCategory.Curiosities, 3)]
    public void BuildQueries_every_category_has_three_distinct_templates(ContentCategory category, int expected)
    {
        var queries = ResearchService.BuildQueries(category, null, 0);
        Assert.Equal(expected, queries.Count);
        Assert.Equal(expected, queries.Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.All(queries, q => Assert.False(string.IsNullOrWhiteSpace(q)));
        Assert.Equal(queries[0], ResearchService.BuildQueries(category, null, 0)[0]);
        Assert.Equal(queries[1], ResearchService.BuildQueries(category, null, 1)[0]);
    }

    [Fact]
    public void IsDuplicateTitle_detects_similar_titles_and_returns_the_matching_one()
    {
        var existing = new[] { "Receita de bolo simples", "Mistério no farol abandonado", "História da biblioteca sem janelas" };
        Assert.True(ResearchService.IsDuplicateTitle("O mistério do velho farol abandonado", existing, out var duplicateOf));
        Assert.Equal("Mistério no farol abandonado", duplicateOf);

        Assert.False(ResearchService.IsDuplicateTitle("Segredos das marés de Santa Aurora", existing, out var none));
        Assert.Null(none);
        Assert.False(ResearchService.IsDuplicateTitle("   ", existing, out var blank));
        Assert.Null(blank);
        Assert.False(ResearchService.IsDuplicateTitle("qualquer", [], out var empty));
        Assert.Null(empty);
    }

    [Fact]
    public void IsDuplicateTitle_respects_custom_threshold()
    {
        var existing = new[] { "Mistério no farol abandonado" };
        const string candidate = "O mistério do velho farol abandonado"; // similaridade 0.75
        Assert.True(ResearchService.IsDuplicateTitle(candidate, existing, out _, threshold: 0.75));
        Assert.False(ResearchService.IsDuplicateTitle(candidate, existing, out var duplicateOf, threshold: 0.8));
        Assert.Null(duplicateOf);
    }

    [Fact]
    public void ParseFocus_reads_valid_categories_case_insensitively_without_duplicates()
    {
        Assert.Equal([ContentCategory.Mystery, ContentCategory.History, ContentCategory.Legend],
            ResearchService.ParseFocus("Mystery, History,Invalida,mystery,Legend"));
        Assert.Empty(ResearchService.ParseFocus(null));
        Assert.Empty(ResearchService.ParseFocus(""));
        Assert.Empty(ResearchService.ParseFocus("Nada, TambémNada"));
        Assert.Equal([ContentCategory.Curiosities, ContentCategory.Unexplained], ResearchService.ParseFocus("Curiosities,Unexplained"));
    }

    [Fact]
    public void PickCategory_prefers_focus_and_least_used_category()
    {
        var twoFocus = new Channel { CategoryFocus = "Mystery,History" };
        Assert.Equal(ContentCategory.History, ResearchService.PickCategory(twoFocus, [ContentCategory.Mystery, ContentCategory.Mystery]));
        Assert.Equal(ContentCategory.Mystery, ResearchService.PickCategory(twoFocus, [ContentCategory.History, ContentCategory.History, ContentCategory.History]));
        Assert.Equal(ContentCategory.Mystery, ResearchService.PickCategory(twoFocus, [])); // empate -> ordem do foco

        var singleFocus = new Channel { CategoryFocus = "History" };
        Assert.Equal(ContentCategory.History, ResearchService.PickCategory(singleFocus,
            [ContentCategory.History, ContentCategory.History, ContentCategory.History]));

        var invalidFocus = new Channel { CategoryFocus = "Inexistente" };
        Assert.Equal(ContentCategory.Curiosities, ResearchService.PickCategory(invalidFocus,
            [ContentCategory.Mystery, ContentCategory.History, ContentCategory.AbandonedPlace, ContentCategory.Legend, ContentCategory.Unexplained]));
        Assert.Equal(ContentCategory.Mystery, ResearchService.PickCategory(invalidFocus, []));
    }

    [Theory]
    [InlineData(0, 55)]
    [InlineData(-20, 55)]
    [InlineData(1, 1)]
    [InlineData(55, 55)]
    [InlineData(72, 72)]
    [InlineData(100, 100)]
    public void EffectiveMinReliability_uses_channel_value_or_default_55(int configured, int expected)
        => Assert.Equal(expected, ResearchService.EffectiveMinReliability(new Channel { MinReliabilityScore = configured }));
}

public class DemoSynthesizerTests
{
    [Fact]
    public void Topics_are_all_explicitly_marked_as_demo_and_simulated()
    {
        Assert.Equal(4, DemoSynthesizer.Topics.Count);
        Assert.Equal(4, DemoSynthesizer.Topics.Select(t => t.Category).Distinct().Count());
        foreach (var topic in DemoSynthesizer.Topics)
        {
            Assert.StartsWith("[DEMO]", topic.Title);
            Assert.Contains("(simulado)", topic.Title);
            Assert.False(string.IsNullOrWhiteSpace(topic.Summary));
            Assert.NotEmpty(topic.Facts);
            Assert.NotEmpty(topic.Legends);
            Assert.NotEmpty(topic.Keywords);
            Assert.Contains(topic.Keywords, k => k.Contains("demonstração", StringComparison.OrdinalIgnoreCase));
        }
    }

    [Fact]
    public void PickTopic_wraps_around_and_is_deterministic()
    {
        Assert.Same(DemoSynthesizer.Topics[0], DemoSynthesizer.PickTopic(0));
        Assert.Same(DemoSynthesizer.Topics[1], DemoSynthesizer.PickTopic(1));
        Assert.Same(DemoSynthesizer.Topics[3], DemoSynthesizer.PickTopic(3));
        Assert.Same(DemoSynthesizer.Topics[0], DemoSynthesizer.PickTopic(4));
        Assert.Same(DemoSynthesizer.Topics[2], DemoSynthesizer.PickTopic(6));
    }

    [Fact]
    public void BuildDemoNarration_is_clearly_simulated_and_respects_target_length_range()
    {
        var topic = DemoSynthesizer.Topics[0];
        var narration = DemoSynthesizer.BuildDemoNarration(topic, "Canal Teste", 45);
        var words = narration.Split(' ', StringSplitOptions.RemoveEmptyEntries);

        Assert.Contains("demonstração", narration, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("fonte simulada", narration, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("lendas", narration, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("[DEMO]", narration);
        Assert.InRange(words.Length, 40, 45 * 2.3 > 40 ? (int)(45 * 2.3) + 12 : 40);
        Assert.True(words.Length >= (int)(45 * 2.3) || words.Length >= 40);

        var shortNarration = DemoSynthesizer.BuildDemoNarration(topic, "Canal Teste", 5);
        var shortWords = shortNarration.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        Assert.InRange(shortWords.Length, 40, 52);
    }

    [Fact]
    public void BuildDemoNarration_is_deterministic_and_uses_channel_name_parameter_without_breaking()
    {
        var topic = DemoSynthesizer.Topics[1];
        var a = DemoSynthesizer.BuildDemoNarration(topic, "Canal A", 30);
        var b = DemoSynthesizer.BuildDemoNarration(topic, "Canal A", 30);
        Assert.Equal(a, b);
        Assert.Equal(82, DemoSynthesizer.DemoNarrativePotential());
        Assert.Equal(82, DemoSynthesizer.DemoNarrativePotential());
    }
}
