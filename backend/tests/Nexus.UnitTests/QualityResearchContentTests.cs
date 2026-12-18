using Nexus.Application.Abstractions;
using Nexus.Application.Agents;
using Nexus.Application.Media;
using Nexus.Domain;
using Nexus.Domain.Entities;

namespace Nexus.UnitTests;

public class ResearchScoringTests
{
    private static Source Source(ReliabilityLevel level, SourceKind kind = SourceKind.News) =>
        new() { Title = "Fonte", Url = "https://example.org/fonte", Reliability = level, Kind = kind };

    private static ResearchClaim Claim(ClaimKind kind) => new() { Kind = kind, Text = "afirmação" };

    private static List<ResearchClaim> Claims(params ClaimKind[] kinds) => kinds.Select(Claim).ToList();

    [Fact]
    public void Reliability_is_zero_without_sources()
        => Assert.Equal(0, ResearchScoring.ComputeReliability([], Claims(ClaimKind.Fact)));

    [Fact]
    public void Reliability_reaches_100_with_three_high_quality_official_sources_and_facts()
    {
        var sources = new[]
        {
            Source(ReliabilityLevel.High, SourceKind.Encyclopedia),
            Source(ReliabilityLevel.High, SourceKind.OfficialData),
            Source(ReliabilityLevel.High, SourceKind.Academic)
        };
        var score = ResearchScoring.ComputeReliability(sources, Claims(ClaimKind.Fact, ClaimKind.Fact, ClaimKind.Fact));
        Assert.Equal(100, score);
    }

    [Fact]
    public void Reliability_penalizes_low_quality_sources_and_speculation()
    {
        var score = ResearchScoring.ComputeReliability(
            [Source(ReliabilityLevel.Low, SourceKind.Other)],
            Claims(ClaimKind.Speculation, ClaimKind.Speculation));
        // 0.60*0.30 + 0.25*0 + 0.15*(1/3) = 0.23
        Assert.Equal(23, score);
    }

    [Fact]
    public void Reliability_expected_value_for_one_medium_source_with_facts()
    {
        var score = ResearchScoring.ComputeReliability(
            [Source(ReliabilityLevel.Medium, SourceKind.News)],
            Claims(ClaimKind.Fact, ClaimKind.Fact));
        // 0.60*0.65 + 0.25*1 + 0.15*(1/3) = 0.69
        Assert.Equal(69, score);
    }

    [Fact]
    public void Reliability_mixed_claims_value_and_monotonicity()
    {
        var sources = new[]
        {
            Source(ReliabilityLevel.High), Source(ReliabilityLevel.High), Source(ReliabilityLevel.High)
        };
        var mixed = ResearchScoring.ComputeReliability(sources, Claims(ClaimKind.Fact, ClaimKind.Fact, ClaimKind.Speculation));
        var allFacts = ResearchScoring.ComputeReliability(sources, Claims(ClaimKind.Fact, ClaimKind.Fact, ClaimKind.Fact));
        // 0.60 + 0.25*(2/3) + 0.15 = 0.916666... -> 92
        Assert.Equal(92, mixed);
        Assert.Equal(100, allFacts);
        Assert.True(mixed < allFacts);
        Assert.InRange(mixed, 0, 100);
    }

    [Fact]
    public void Reliability_grows_with_number_of_sources()
    {
        var one = ResearchScoring.ComputeReliability([Source(ReliabilityLevel.Medium)], Claims(ClaimKind.Fact));
        var three = ResearchScoring.ComputeReliability(
            [Source(ReliabilityLevel.Medium), Source(ReliabilityLevel.Medium), Source(ReliabilityLevel.Medium)],
            Claims(ClaimKind.Fact));
        Assert.True(three > one);
        Assert.InRange(one, 0, 100);
        Assert.InRange(three, 0, 100);
    }

    [Fact]
    public void Editorial_score_combines_potential_reliability_and_originality()
    {
        // 0.45*95 + 0.35*80 + 0.20*90 = 42.75 + 28 + 18 = 88.75 -> 89
        Assert.Equal(89, ResearchScoring.ComputeEditorialScore(95, 80, 0.1));
        Assert.Equal(0, ResearchScoring.ComputeEditorialScore(0, 0, 1.0));
        Assert.Equal(100, ResearchScoring.ComputeEditorialScore(200, 200, -1.0)); // clamps e originality = 1.0
        Assert.Equal(80, ResearchScoring.ComputeEditorialScore(100, 100, 1.0));
    }

    [Fact]
    public void Editorial_score_is_clamped_to_0_100()
    {
        Assert.InRange(ResearchScoring.ComputeEditorialScore(-50, -50, 2.0), 0, 100);
        Assert.Equal(0, ResearchScoring.ComputeEditorialScore(-50, -50, 2.0));
    }

    [Theory]
    [InlineData(0, 0, 0, 45)]
    [InlineData(2, 1, 1, 71)]
    [InlineData(20, 20, 20, 100)]
    public void Narrative_potential_formula(int facts, int legends, int hypotheses, int expected)
        => Assert.Equal(expected, ResearchScoring.ComputeNarrativePotential(facts, legends, hypotheses));
}

public class ScenePlannerTests
{
    [Fact]
    public void EstimateWords_and_seconds()
    {
        Assert.Equal(3, ScenePlanner.EstimateWords("um dois três"));
        Assert.Equal(0, ScenePlanner.EstimateWords("   "));
        Assert.Equal(3 / ScenePlanner.WordsPerSecond + 0.35, ScenePlanner.EstimateSeconds("palavra palavra palavra"), 4);
        Assert.Equal(0.35, ScenePlanner.EstimateSeconds(""), 4);
    }

    [Fact]
    public void Plan_returns_empty_for_blank_narration()
    {
        Assert.Empty(ScenePlanner.Plan(""));
        Assert.Empty(ScenePlanner.Plan("   "));
    }

    [Fact]
    public void Plan_creates_one_scene_for_single_short_sentence()
    {
        var scenes = ScenePlanner.Plan("Frase única sem ponto final");
        var scene = Assert.Single(scenes);
        Assert.Equal(1, scene.Number);
        Assert.Equal("Frase única sem ponto final", scene.Excerpt);
        Assert.True(scene.EstimatedSeconds > 0);
    }

    [Fact]
    public void Plan_preserves_all_sentences_in_order()
    {
        var narration = "Primeira frase curta. Segunda frase curta! Terceira frase curta? Quarta frase curta.";
        var scenes = ScenePlanner.Plan(narration);
        Assert.NotEmpty(scenes);
        foreach (var scene in scenes)
        {
            Assert.True(scene.EstimatedSeconds > 0);
            Assert.False(string.IsNullOrWhiteSpace(scene.Excerpt));
        }
        var rebuilt = string.Join(" ", scenes.Select(s => s.Excerpt));
        Assert.Equal("Primeira frase curta. Segunda frase curta! Terceira frase curta? Quarta frase curta.", rebuilt);
    }

    [Fact]
    public void Plan_splits_long_narration_into_multiple_scenes()
    {
        var sentences = Enumerable.Range(1, 30).Select(i => $"A frase número {i} descreve um detalhe importante do mistério investigado.");
        var narration = string.Join(" ", sentences);
        var scenes = ScenePlanner.Plan(narration, targetSceneSeconds: 6.0);
        Assert.True(scenes.Count > 1);
        Assert.True(scenes.Count <= 14);
        for (var i = 0; i < scenes.Count; i++)
        {
            Assert.Equal(i + 1, scenes[i].Number);
            Assert.True(scenes[i].EstimatedSeconds > 0);
        }
    }

    [Fact]
    public void Plan_keeps_scene_count_within_max_scenes_for_long_text()
    {
        var sentences = Enumerable.Range(1, 80).Select(i => $"Frase {i} com algumas palavras para testar o planejamento de cenas.");
        var scenes = ScenePlanner.Plan(string.Join(" ", sentences), targetSceneSeconds: 6.0, maxScenes: 14);
        Assert.InRange(scenes.Count, 1, 14);
        Assert.Equal(Enumerable.Range(1, scenes.Count), scenes.Select(s => s.Number));
    }

    [Fact]
    public void Plan_clamps_invalid_target_scene_seconds()
    {
        var scenes = ScenePlanner.Plan("Uma. Duas. Três. Quatro.", targetSceneSeconds: 0);
        Assert.NotEmpty(scenes);
        Assert.All(scenes, s => Assert.True(s.EstimatedSeconds > 0));
    }
}

public class SubtitleBuilderTests
{
    [Fact]
    public void ChunkText_splits_long_text_within_limit_and_preserves_words()
    {
        const string text = "uma duas três quatro cinco seis sete oito nove dez onze doze";
        var chunks = SubtitleBuilder.ChunkText(text, 12);
        Assert.True(chunks.Count > 1);
        foreach (var chunk in chunks) Assert.True(chunk.Length <= 12, $"'{chunk}' excedeu 12");
        Assert.Equal(text, string.Join(" ", chunks));
    }

    [Fact]
    public void ChunkText_keeps_single_word_longer_than_limit()
    {
        var chunks = SubtitleBuilder.ChunkText("curta palavraenormequenaotexto", 8);
        Assert.Equal(["curta", "palavrenormequenaotexto".Replace("palavrenormequenaotexto", "palavraenormequenaotexto")], chunks);
    }

    [Fact]
    public void ChunkText_cleans_reserved_ass_characters_and_whitespace()
    {
        var chunks = SubtitleBuilder.ChunkText("olá {mundo} \\teste", 100);
        var chunk = Assert.Single(chunks);
        Assert.Equal("olá mundo teste", chunk);
        Assert.Empty(SubtitleBuilder.ChunkText("   \n\t ", 30));
    }

    [Fact]
    public void ChunkText_handles_empty_and_single_word()
    {
        Assert.Empty(SubtitleBuilder.ChunkText("", 30));
        Assert.Equal(["palavra"], SubtitleBuilder.ChunkText("palavra", 30));
    }

    private static Scene SceneWith(int number, double start, double end, string narration, double duration = 0) => new()
    {
        Number = number, StartSeconds = start, EndSeconds = end, NarrationExcerpt = narration, DurationSeconds = duration
    };

    [Fact]
    public void BuildCues_sorts_scenes_numbers_cues_and_keeps_timing_inside_scenes()
    {
        var scenes = new[]
        {
            SceneWith(2, 4.0, 7.0, "Segunda cena."),
            SceneWith(1, 0.0, 4.0, "Primeira cena com narração."),
            SceneWith(3, 7.0, 9.0, "   ") // sem narração, ignorada
        };

        var cues = SubtitleBuilder.BuildCues(scenes);
        Assert.NotEmpty(cues);
        Assert.Equal(Enumerable.Range(1, cues.Count), cues.Select(c => c.Number));

        for (var i = 0; i < cues.Count; i++)
        {
            Assert.True(cues[i].EndSeconds > cues[i].StartSeconds, $"cue {i} com duração inválida");
            if (i > 0) Assert.True(cues[i].StartSeconds >= cues[i - 1].StartSeconds - 1e-9);
        }

        var firstSceneCues = cues.Where(c => c.StartSeconds < 4.0).ToList();
        var secondSceneCues = cues.Where(c => c.StartSeconds >= 4.0).ToList();
        Assert.NotEmpty(firstSceneCues);
        Assert.NotEmpty(secondSceneCues);
        Assert.Equal(4.0, firstSceneCues.Max(c => c.EndSeconds), 3);
        Assert.Equal(7.0, secondSceneCues.Max(c => c.EndSeconds), 3);
        Assert.All(firstSceneCues, c => Assert.Equal("Primeira cena com narração.", c.Text));
        Assert.All(secondSceneCues, c => Assert.Equal("Segunda cena.", c.Text));
    }

    [Fact]
    public void BuildCues_chunks_long_narration_and_proportional_durations()
    {
        var narration = "Esta é uma narração longa o suficiente para ser dividida em vários blocos de legenda legíveis na tela vertical.";
        var cues = SubtitleBuilder.BuildCues([SceneWith(1, 0, 9, narration)], maxCharsPerCue: 24);
        Assert.True(cues.Count >= 3);
        Assert.All(cues, c => Assert.True(c.Text.Length <= 24));
        Assert.Equal(9.0, cues[^1].EndSeconds, 3);
        Assert.Equal(0.0, cues[0].StartSeconds, 3);
        for (var i = 1; i < cues.Count; i++) Assert.True(cues[i].StartSeconds >= cues[i - 1].StartSeconds - 1e-6);
        Assert.Equal(narration, string.Join(" ", cues.Select(c => c.Text)));
    }

    [Fact]
    public void BuildCues_uses_duration_when_end_is_missing()
    {
        var cues = SubtitleBuilder.BuildCues([SceneWith(1, 2.0, 0, "Cena sem fim explícito.", duration: 3.0)]);
        var cue = Assert.Single(cues);
        Assert.Equal(2.0, cue.StartSeconds, 3);
        Assert.Equal(5.0, cue.EndSeconds, 3);
    }

    [Theory]
    [InlineData(0, "00:00:00,000")]
    [InlineData(1.5, "00:00:01,500")]
    [InlineData(65.25, "00:01:05,250")]
    [InlineData(3661.001, "01:01:01,001")]
    [InlineData(-3, "00:00:00,000")]
    public void FormatSrt_formats_timestamps(double seconds, string expected)
        => Assert.Equal(expected, SubtitleBuilder.FormatSrt(seconds));

    [Theory]
    [InlineData(0, "0:00:00.00")]
    [InlineData(1.5, "0:00:01.50")]
    [InlineData(65.25, "0:01:05.25")]
    public void FormatAss_formats_timestamps(double seconds, string expected)
        => Assert.Equal(expected, SubtitleBuilder.FormatAss(seconds));

    [Fact]
    public void BuildSrt_writes_numbered_cues_and_timeline()
    {
        var cues = new List<SubtitleCue>
        {
            new(1, 1.5, 3.0, "Olá mundo"),
            new(2, 3.0, 65.25, "Frase com muitas palavras para forçar a quebra automática em duas linhas legíveis na tela")
        };
        var srt = SubtitleBuilder.BuildSrt(cues, maxCharsPerLine: 22);

        Assert.Contains("1\n00:00:01,500 --> 00:00:03,000\nOlá mundo\n\n", srt.Replace("\r\n", "\n"));
        Assert.Contains("2\n00:00:03,000 --> 00:01:05,250\n", srt.Replace("\r\n", "\n"));
        Assert.EndsWith("\n\n", srt);

        // Quebra automática em duas linhas: o texto do cue 2 tem 2 linhas.
        var normalized = srt.Replace("\r\n", "\n");
        var cue2 = normalized[(normalized.IndexOf("2\n00:00:03", StringComparison.Ordinal))..];
        var textPart = cue2.Split('\n')[2] + "\n" + cue2.Split('\n')[3];
        Assert.Contains("\n", textPart);
    }

    [Fact]
    public void BuildAss_writes_header_style_and_dialogues()
    {
        var cues = new List<SubtitleCue>
        {
            new(1, 1.5, 3.0, "Olá mundo"),
            new(2, 3.0, 65.25, "Frase com muitas palavras para forçar a quebra automática em duas linhas na tela vertical")
        };
        var ass = SubtitleBuilder.BuildAss(cues, maxCharsPerLine: 22, fontName: "DejaVu Sans", width: 1080, height: 1920);
        var lines = ass.Replace("\r\n", "\n").Split('\n');

        Assert.Contains("[Script Info]", lines);
        Assert.Contains("ScriptType: v4.00+", lines);
        Assert.Contains("PlayResX: 1080", lines);
        Assert.Contains("PlayResY: 1920", lines);
        Assert.Contains("WrapStyle: 2", lines);
        Assert.Contains("[V4+ Styles]", lines);
        Assert.Contains("[Events]", lines);
        Assert.Contains(lines, l => l.StartsWith("Style: Caption,DejaVu Sans,59,", StringComparison.Ordinal));
        Assert.Contains(lines, l => l.StartsWith("Style: Caption,", StringComparison.Ordinal) && l.Contains(",1,5,2,2,76,76,326,1", StringComparison.Ordinal));

        var dialogues = lines.Where(l => l.StartsWith("Dialogue: ", StringComparison.Ordinal)).ToList();
        Assert.Equal(2, dialogues.Count);
        Assert.StartsWith("Dialogue: 0,0:00:01.50,0:00:03.00,Caption,,0,0,0,,Olá mundo", dialogues[0]);
        Assert.StartsWith("Dialogue: 0,0:00:03.00,0:01:05.25,Caption,,0,0,0,,", dialogues[1]);
        Assert.Contains("\\N", dialogues[1]); // quebra de linha ASS dentro do cue 2
    }
}
