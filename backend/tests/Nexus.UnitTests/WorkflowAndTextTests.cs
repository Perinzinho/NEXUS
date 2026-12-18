using Nexus.Domain;
using Nexus.Domain.Entities;

namespace Nexus.UnitTests;

public class ProductionWorkflowTests
{
    private static readonly ProductionStatus[] HappyPath =
    [
        ProductionStatus.Pending, ProductionStatus.Researching, ProductionStatus.ScriptGeneration,
        ProductionStatus.Storyboarding, ProductionStatus.AudioGeneration, ProductionStatus.VisualGeneration,
        ProductionStatus.Rendering, ProductionStatus.QualityCheck, ProductionStatus.ReadyToPublish,
        ProductionStatus.Publishing, ProductionStatus.Published
    ];

    [Fact]
    public void HappyPath_consecutive_steps_are_allowed()
    {
        for (var i = 0; i < HappyPath.Length - 1; i++)
            Assert.True(ProductionWorkflow.CanTransition(HappyPath[i], HappyPath[i + 1]), $"{HappyPath[i]} -> {HappyPath[i + 1]}");
    }

    [Theory]
    [InlineData(ProductionStatus.Pending)]
    [InlineData(ProductionStatus.Failed)]
    [InlineData(ProductionStatus.Cancelled)]
    [InlineData(ProductionStatus.Published)]
    public void Same_state_is_always_allowed(ProductionStatus state) => Assert.True(ProductionWorkflow.CanTransition(state, state));

    [Theory]
    [InlineData(ProductionStatus.Pending, ProductionStatus.Published)]
    [InlineData(ProductionStatus.Pending, ProductionStatus.Rendering)]
    [InlineData(ProductionStatus.Researching, ProductionStatus.VisualGeneration)]
    [InlineData(ProductionStatus.ScriptGeneration, ProductionStatus.AudioGeneration)]
    [InlineData(ProductionStatus.Storyboarding, ProductionStatus.QualityCheck)]
    [InlineData(ProductionStatus.ReadyToPublish, ProductionStatus.Published)]
    [InlineData(ProductionStatus.QualityCheck, ProductionStatus.Publishing)]
    [InlineData(ProductionStatus.Publishing, ProductionStatus.Pending)]
    [InlineData(ProductionStatus.Publishing, ProductionStatus.ReadyToPublish)]
    [InlineData(ProductionStatus.Failed, ProductionStatus.Published)]
    [InlineData(ProductionStatus.Failed, ProductionStatus.Researching)]
    [InlineData(ProductionStatus.Published, ProductionStatus.Pending)]
    [InlineData(ProductionStatus.Published, ProductionStatus.Failed)]
    [InlineData(ProductionStatus.Cancelled, ProductionStatus.Pending)]
    [InlineData(ProductionStatus.Researching, ProductionStatus.Pending)]
    public void Invalid_transitions_are_rejected(ProductionStatus from, ProductionStatus to)
        => Assert.False(ProductionWorkflow.CanTransition(from, to));

    [Fact]
    public void Failed_and_cancelled_can_be_reached_from_any_non_terminal_state()
    {
        foreach (var state in HappyPath.Where(s => s != ProductionStatus.Published))
        {
            Assert.True(ProductionWorkflow.CanTransition(state, ProductionStatus.Failed), $"{state} -> Failed");
            Assert.True(ProductionWorkflow.CanTransition(state, ProductionStatus.Cancelled), $"{state} -> Cancelled");
        }
    }

    [Fact]
    public void QualityCheck_can_remediate_only_allowed_steps()
    {
        Assert.True(ProductionWorkflow.CanTransition(ProductionStatus.QualityCheck, ProductionStatus.AudioGeneration));
        Assert.True(ProductionWorkflow.CanTransition(ProductionStatus.QualityCheck, ProductionStatus.VisualGeneration));
        Assert.True(ProductionWorkflow.CanTransition(ProductionStatus.QualityCheck, ProductionStatus.Rendering));
        Assert.True(ProductionWorkflow.CanTransition(ProductionStatus.QualityCheck, ProductionStatus.ReadyToPublish));
        Assert.False(ProductionWorkflow.CanTransition(ProductionStatus.QualityCheck, ProductionStatus.Researching));
        Assert.False(ProductionWorkflow.CanTransition(ProductionStatus.QualityCheck, ProductionStatus.ScriptGeneration));
        Assert.False(ProductionWorkflow.CanTransition(ProductionStatus.QualityCheck, ProductionStatus.Storyboarding));
        Assert.False(ProductionWorkflow.CanTransition(ProductionStatus.QualityCheck, ProductionStatus.Publishing));
    }

    [Fact]
    public void Terminal_and_interruptible_classification()
    {
        Assert.True(ProductionWorkflow.IsTerminal(ProductionStatus.Published));
        Assert.True(ProductionWorkflow.IsTerminal(ProductionStatus.Failed));
        Assert.True(ProductionWorkflow.IsTerminal(ProductionStatus.Cancelled));
        Assert.False(ProductionWorkflow.IsTerminal(ProductionStatus.ReadyToPublish));
        Assert.False(ProductionWorkflow.IsTerminal(ProductionStatus.Publishing));
        Assert.False(ProductionWorkflow.IsTerminal(ProductionStatus.Pending));

        foreach (var state in new[]
                 {
                     ProductionStatus.Researching, ProductionStatus.ScriptGeneration, ProductionStatus.Storyboarding,
                     ProductionStatus.AudioGeneration, ProductionStatus.VisualGeneration, ProductionStatus.Rendering,
                     ProductionStatus.QualityCheck, ProductionStatus.Publishing
                 })
            Assert.True(ProductionWorkflow.IsInterruptible(state), $"esperado interrompível: {state}");

        foreach (var state in new[] { ProductionStatus.Pending, ProductionStatus.ReadyToPublish, ProductionStatus.Published, ProductionStatus.Failed, ProductionStatus.Cancelled })
            Assert.False(ProductionWorkflow.IsInterruptible(state), $"não deveria ser interrompível: {state}");
    }

    [Fact]
    public void ProgressFor_maps_pipeline_steps()
    {
        Assert.Equal(0, ProductionWorkflow.ProgressFor(ProductionStatus.Pending));
        Assert.Equal(8, ProductionWorkflow.ProgressFor(ProductionStatus.Researching));
        Assert.Equal(100, ProductionWorkflow.ProgressFor(ProductionStatus.Published));
        Assert.Equal(0, ProductionWorkflow.ProgressFor(ProductionStatus.Failed));
        Assert.Equal(0, ProductionWorkflow.ProgressFor(ProductionStatus.Cancelled));
        for (var i = 0; i < HappyPath.Length - 1; i++)
            Assert.True(ProductionWorkflow.ProgressFor(HappyPath[i]) <= ProductionWorkflow.ProgressFor(HappyPath[i + 1]));
    }

    [Fact]
    public void Transition_updates_status_previous_progress_heartbeat_and_start()
    {
        var now = new DateTime(2026, 12, 18, 10, 0, 0, DateTimeKind.Utc);
        var p = new Production { Status = ProductionStatus.Pending };

        p.Transition(ProductionStatus.Researching, now);
        Assert.Equal(ProductionStatus.Researching, p.Status);
        Assert.Equal(ProductionStatus.Pending, p.PreviousStatus);
        Assert.Equal(8, p.Progress);
        Assert.Equal(now, p.LastHeartbeatAt);
        Assert.Equal(now, p.UpdatedAt);
        Assert.Equal(now, p.StartedAt);
        Assert.False(p.CancelRequested);

        p.Transition(ProductionStatus.ScriptGeneration, now.AddMinutes(1));
        Assert.Equal(ProductionStatus.ScriptGeneration, p.Status);
        Assert.Equal(ProductionStatus.Researching, p.PreviousStatus);
        Assert.Equal(20, p.Progress);
        Assert.Equal(now, p.StartedAt); // preservado

        p.Transition(p.Status, now.AddMinutes(2)); // same state keeps previous unchanged
        Assert.Equal(ProductionStatus.Researching, p.PreviousStatus);
        Assert.Equal(now.AddMinutes(2), p.LastHeartbeatAt);
    }

    [Fact]
    public void Transition_progress_never_goes_backwards()
    {
        var p = new Production { Status = ProductionStatus.Researching, Progress = 70 };
        p.Transition(ProductionStatus.ScriptGeneration);
        Assert.Equal(70, p.Progress);
    }

    [Fact]
    public void Transition_sets_started_at_when_entering_publishing_and_completed_at_on_published()
    {
        var now = new DateTime(2026, 12, 18, 12, 0, 0, DateTimeKind.Utc);
        var p = new Production { Status = ProductionStatus.ReadyToPublish };
        p.Transition(ProductionStatus.Publishing, now);
        Assert.Equal(now, p.StartedAt);
        Assert.Equal(97, p.Progress);
        Assert.Null(p.CompletedAt);

        p.Transition(ProductionStatus.Published, now.AddMinutes(2));
        Assert.Equal(100, p.Progress);
        Assert.Equal(now.AddMinutes(2), p.CompletedAt);
        Assert.Equal(ProductionStatus.Publishing, p.PreviousStatus);
    }

    [Fact]
    public void Transition_throws_on_invalid_move_and_keeps_state()
    {
        var p = new Production { Status = ProductionStatus.Pending };
        Assert.Throws<InvalidOperationException>(() => p.Transition(ProductionStatus.Published));
        Assert.Equal(ProductionStatus.Pending, p.Status);
    }

    [Fact]
    public void Fail_sets_failed_step_truncates_error_and_completes()
    {
        var now = new DateTime(2026, 12, 18, 12, 0, 0, DateTimeKind.Utc);
        var p = new Production { Status = ProductionStatus.Rendering, Progress = 74 };
        p.Fail("Rendering", new string('x', 3000), now);

        Assert.Equal(ProductionStatus.Failed, p.Status);
        Assert.Equal(ProductionStatus.Rendering, p.PreviousStatus);
        Assert.Equal("Rendering", p.FailedStep);
        Assert.Equal(2000, p.ErrorMessage!.Length);
        Assert.Equal(now, p.CompletedAt);
        Assert.Equal(now, p.UpdatedAt);
        Assert.Equal(now, p.LastHeartbeatAt);
        Assert.Equal(74, p.Progress);
    }

    [Fact]
    public void Fail_is_not_allowed_after_published()
    {
        var p = new Production { Status = ProductionStatus.Published };
        Assert.Throws<InvalidOperationException>(() => p.Fail("Rendering", "erro"));
        Assert.Equal(ProductionStatus.Published, p.Status);
    }

    [Fact]
    public void TryRetry_honors_max_retries_and_resets_error_fields()
    {
        var now = new DateTime(2026, 12, 18, 12, 0, 0, DateTimeKind.Utc);
        var p = new Production
        {
            Status = ProductionStatus.Failed, RetryCount = 0, MaxRetries = 2, ErrorMessage = "falha", FailedStep = "Rendering",
            CompletedAt = now.AddMinutes(-5), CancelRequested = true
        };

        Assert.True(p.TryRetry(now));
        Assert.Equal(ProductionStatus.Pending, p.Status);
        Assert.Equal(ProductionStatus.Failed, p.PreviousStatus);
        Assert.Equal(1, p.RetryCount);
        Assert.Null(p.ErrorMessage);
        Assert.Null(p.FailedStep);
        Assert.Null(p.CompletedAt);
        Assert.Equal(now, p.NextAttemptAt);
        Assert.False(p.CancelRequested);

        p.Fail("Rendering", "falhou de novo", now);
        Assert.True(p.TryRetry(now.AddMinutes(1)));
        Assert.Equal(2, p.RetryCount);

        p.Fail("Rendering", "falhou de novo", now);
        Assert.False(p.TryRetry(now.AddMinutes(2)));
        Assert.Equal(ProductionStatus.Failed, p.Status);
        Assert.Equal(2, p.RetryCount);
    }

    [Fact]
    public void TryRetry_returns_false_when_not_failed()
    {
        var p = new Production { Status = ProductionStatus.Pending, RetryCount = 0, MaxRetries = 2 };
        Assert.False(p.TryRetry());
    }

    [Theory]
    [InlineData(ProductionStatus.Researching)]
    [InlineData(ProductionStatus.ScriptGeneration)]
    [InlineData(ProductionStatus.Storyboarding)]
    [InlineData(ProductionStatus.AudioGeneration)]
    [InlineData(ProductionStatus.VisualGeneration)]
    [InlineData(ProductionStatus.Rendering)]
    [InlineData(ProductionStatus.QualityCheck)]
    [InlineData(ProductionStatus.Publishing)]
    public void RecoverToQueue_requeues_interrupted_pipeline_states(ProductionStatus interrupted)
    {
        var now = new DateTime(2026, 12, 18, 12, 0, 0, DateTimeKind.Utc);
        var p = new Production { Status = interrupted, RetryCount = 1 };
        Assert.True(p.RecoverToQueue(now));
        Assert.Equal(ProductionStatus.Pending, p.Status);
        Assert.Equal(interrupted, p.PreviousStatus);
        Assert.Equal(2, p.RetryCount);
        Assert.Equal(now, p.NextAttemptAt);
        Assert.Equal(now, p.LastHeartbeatAt);
    }

    [Theory]
    [InlineData(ProductionStatus.Pending)]
    [InlineData(ProductionStatus.ReadyToPublish)]
    [InlineData(ProductionStatus.Published)]
    [InlineData(ProductionStatus.Failed)]
    [InlineData(ProductionStatus.Cancelled)]
    public void RecoverToQueue_ignores_non_interruptible_states(ProductionStatus state)
    {
        var p = new Production { Status = state, RetryCount = 0 };
        Assert.False(p.RecoverToQueue());
        Assert.Equal(state, p.Status);
        Assert.Equal(0, p.RetryCount);
    }

    [Fact]
    public void Cancel_works_until_terminal_and_sets_flags()
    {
        var now = new DateTime(2026, 12, 18, 12, 0, 0, DateTimeKind.Utc);
        var p = new Production { Status = ProductionStatus.ReadyToPublish };
        Assert.True(p.Cancel(now));
        Assert.Equal(ProductionStatus.Cancelled, p.Status);
        Assert.Equal(ProductionStatus.ReadyToPublish, p.PreviousStatus);
        Assert.True(p.CancelRequested);
        Assert.Equal(now, p.CompletedAt);
        Assert.False(p.Cancel(now)); // já terminal

        var published = new Production { Status = ProductionStatus.Published };
        Assert.False(published.Cancel(now));
        Assert.Equal(ProductionStatus.Published, published.Status);

        var failed = new Production { Status = ProductionStatus.Failed };
        Assert.False(failed.Cancel(now));
    }
}

public class TextAnalysisTests
{
    [Theory]
    [InlineData("Você NÃO vai acreditar: Mistério!", "voce nao vai acreditar misterio")]
    [InlineData("  Ação, coração e emoção...  ", "acao coracao e emocao")]
    [InlineData("História_Brasil 2026", "historia brasil 2026")]
    public void Normalize_removes_accents_punctuation_and_case(string input, string expected)
        => Assert.Equal(expected, TextAnalysis.Normalize(input));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   \t\n ")]
    public void Normalize_returns_empty_for_blank(string? input) => Assert.Equal(string.Empty, TextAnalysis.Normalize(input));

    [Fact]
    public void Tokenize_drops_stopwords_short_words_and_simplifies_plurals()
    {
        var tokens = TextAnalysis.Tokenize("Os mistérios das florestas assombradas de um vale");
        Assert.Contains("misterio", tokens);
        Assert.Contains("floresta", tokens);
        Assert.Contains("assombrada", tokens);
        Assert.Contains("vale", tokens);
        Assert.DoesNotContain("os", tokens);
        Assert.DoesNotContain("das", tokens);
        Assert.DoesNotContain("de", tokens);
        Assert.DoesNotContain("um", tokens);
        Assert.DoesNotContain("misterios", tokens);
    }

    [Fact]
    public void Similarity_is_jaccard_over_significant_tokens()
    {
        Assert.Equal(1.0, TextAnalysis.Similarity("Mistério do vale abandonado", "mistério no vale abandonado"), 10);
        Assert.Equal(0.5, TextAnalysis.Similarity("Mistério do vale abandonado", "Mistério no vale esquecido"), 10);
        Assert.Equal(0.0, TextAnalysis.Similarity("Mistério do vale", "Receita de bolo"), 10);
        Assert.Equal(0.0, TextAnalysis.Similarity(null, "qualquer"));
        Assert.Equal(0.0, TextAnalysis.Similarity("", ""));
    }

    [Fact]
    public void Similarity_is_between_zero_and_one()
    {
        var a = "farol antigo ilha abandonada";
        var b = "farol ilha abandonada ruínas";
        var sim = TextAnalysis.Similarity(a, b);
        Assert.InRange(sim, 0.0, 1.0);
        Assert.True(sim > 0 && sim < 1);
    }

    [Fact]
    public void ComputeDedupeHash_is_stable_normalized_and_hex16()
    {
        var h1 = TextAnalysis.ComputeDedupeHash("Mistério do Vale!");
        var h2 = TextAnalysis.ComputeDedupeHash("  misterio do vale  ");
        var h3 = TextAnalysis.ComputeDedupeHash("Outro título qualquer");
        Assert.Matches("^[0-9a-f]{16}$", h1);
        Assert.Equal(h1, h2);
        Assert.NotEqual(h1, h3);
        Assert.Equal(16, TextAnalysis.ComputeDedupeHash(null).Length);
    }

    [Fact]
    public void Truncate_handles_null_empty_and_limits()
    {
        Assert.Equal(string.Empty, TextAnalysis.Truncate(null, 10));
        Assert.Equal(string.Empty, TextAnalysis.Truncate("", 10));
        Assert.Equal("abc", TextAnalysis.Truncate("abc", 10));
        Assert.Equal("ab", TextAnalysis.Truncate("abcdef", 2));
    }

    [Fact]
    public void ExtractSentences_splits_on_terminal_punctuation_and_keeps_rest()
    {
        var sentences = TextAnalysis.ExtractSentences("Primeira frase. Segunda frase! Terceira? Última sem ponto");
        Assert.Equal(["Primeira frase.", "Segunda frase!", "Terceira?", "Última sem ponto"], sentences);

        var ellipsis = TextAnalysis.ExtractSentences("Frase um… Frase dois.");
        Assert.Equal(["Frase um…", "Frase dois."], ellipsis);

        Assert.Single(TextAnalysis.ExtractSentences("Sem pontuação alguma"));
        Assert.Empty(TextAnalysis.ExtractSentences("   "));
        Assert.Empty(TextAnalysis.ExtractSentences(null));
    }

    [Fact]
    public void FindSensationalism_detects_terms_accent_and_case_insensitively()
    {
        var found = TextAnalysis.FindSensationalism("Você NÃO vai acreditar nisso: é CHOCANTE!");
        Assert.Equal(2, found.Count);
        Assert.Contains("voce nao vai acreditar", found);
        Assert.Contains("chocante", found);

        Assert.Empty(TextAnalysis.FindSensationalism("Uma análise serena e documentada dos fatos."));
        Assert.Empty(TextAnalysis.FindSensationalism(null));
        Assert.Single(TextAnalysis.FindSensationalism("Um caso bombástico, dizem."));
    }
}
