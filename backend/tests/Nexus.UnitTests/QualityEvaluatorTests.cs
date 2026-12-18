using Nexus.Application.Abstractions;
using Nexus.Application.Agents;
using Nexus.Domain;

namespace Nexus.UnitTests;

public class QualityEvaluatorTests
{
    private const string DemoLicense = "SIMULADO (modo demonstração)";

    private static MediaInfo GoodMedia(
        int width = 1080, int height = 1920, string videoCodec = "h264", string audioCodec = "aac",
        double durationSeconds = 42.0, double meanVolumeDb = -18.0, double blackDurationSeconds = 0.0,
        bool hasVideo = true, bool hasAudio = true, bool success = true)
        => new()
        {
            Success = success, HasVideo = hasVideo, HasAudio = hasAudio, Width = width, Height = height,
            VideoCodec = videoCodec, AudioCodec = audioCodec, FormatName = "mov,mp4,m4a,3gp,3g2,mj2",
            DurationSeconds = durationSeconds, MeanVolumeDb = meanVolumeDb, BlackDurationSeconds = blackDurationSeconds
        };

    private static QualityFacts Facts(
        MediaInfo? media = null,
        bool videoFileExists = true,
        long fileSizeBytes = 1_500_000,
        double expectedDurationSeconds = 42.0,
        int expectedSceneCount = 6,
        int scenesWithImage = 6,
        int scenesWithNarration = 6,
        int scenesWithPrompt = 6,
        bool subtitleFileExists = true,
        long subtitleFileSize = 1200,
        int subtitleCueCount = 24,
        IReadOnlyList<AssetRightsInfo>? assets = null,
        bool sourcesPresent = true,
        bool researchApproved = true,
        int researchReliability = 78,
        int minReliabilityScore = 60,
        double maxSimilarityToOtherVideos = 0.2,
        bool isDemo = true)
        => new()
        {
            VideoFileExists = videoFileExists,
            FileSizeBytes = fileSizeBytes,
            Media = media ?? GoodMedia(),
            ExpectedDurationSeconds = expectedDurationSeconds,
            ChannelTargetDurationSeconds = 45,
            ExpectedSceneCount = expectedSceneCount,
            ScenesWithImage = scenesWithImage,
            ScenesWithNarration = scenesWithNarration,
            ScenesWithPrompt = scenesWithPrompt,
            SubtitleFileExists = subtitleFileExists,
            SubtitleFileSize = subtitleFileSize,
            SubtitleCueCount = subtitleCueCount,
            Assets = assets ??
            [
                new AssetRightsInfo("SceneImage", "cena-01.png", DemoLicense, true, "demo"),
                new AssetRightsInfo("Narration", "narracao-01.wav", DemoLicense, true, "demo")
            ],
            SourcesPresent = sourcesPresent,
            ResearchApproved = researchApproved,
            ResearchReliability = researchReliability,
            MinReliabilityScore = minReliabilityScore,
            MaxSimilarityToOtherVideos = maxSimilarityToOtherVideos,
            IsDemo = isDemo
        };

    [Fact]
    public void Fully_valid_video_passes_all_checks_with_score_100()
    {
        var report = QualityEvaluator.Evaluate(Facts(), new DateTime(2026, 12, 18, 12, 0, 0, DateTimeKind.Utc));
        Assert.True(report.Passed);
        Assert.Equal(100, report.Score);
        Assert.Equal(16, report.Checks.Count);
        Assert.Empty(report.Failed);
        Assert.Contains("Aprovado em todas as 16 verificações", report.Summary);
        Assert.All(report.Checks, c => Assert.True(c.Passed));
        Assert.All(report.Checks, c => Assert.Null(c.RemediationStep));
        Assert.All(report.Checks, c => Assert.Equal("info", c.Severity));
        Assert.All(report.Checks, c => Assert.False(string.IsNullOrWhiteSpace(c.Detail)));
    }

    [Fact]
    public void Missing_video_file_fails_with_rendering_remediation()
    {
        var report = QualityEvaluator.Evaluate(Facts(videoFileExists: false, fileSizeBytes: 0), DateTime.UtcNow);
        var check = Assert.Single(report.Failed, c => c.Id == "file-exists");
        Assert.Equal("Rendering", check.RemediationStep);
        Assert.Equal("error", check.Severity);
        Assert.True(check.Detail.Contains("não encontrado", StringComparison.Ordinal));
        Assert.False(report.Passed);
    }

    [Fact]
    public void Tiny_video_file_fails_integrity_check()
    {
        var report = QualityEvaluator.Evaluate(Facts(fileSizeBytes: 10_000), DateTime.UtcNow);
        Assert.False(report.Passed);
        Assert.Contains(report.Failed, c => c.Id == "file-exists");
    }

    [Fact]
    public void Wrong_resolution_and_aspect_ratio_fail_with_rendering_remediation()
    {
        var report = QualityEvaluator.Evaluate(Facts(media: GoodMedia(width: 1080, height: 1080)), DateTime.UtcNow);
        Assert.False(report.Passed);
        Assert.Contains(report.Failed, c => c.Id == "resolution" && c.RemediationStep == "Rendering");
        Assert.Contains(report.Failed, c => c.Id == "aspect-ratio" && c.RemediationStep == "Rendering");
        Assert.DoesNotContain(report.Failed, c => c.Id == "container-video");
    }

    [Fact]
    public void Unsupported_codecs_fail_container_and_audio_stream_checks()
    {
        var report = QualityEvaluator.Evaluate(Facts(media: GoodMedia(videoCodec: "vp9", audioCodec: "mp3")), DateTime.UtcNow);
        Assert.Contains(report.Failed, c => c.Id == "container-video" && c.RemediationStep == "Rendering");
        Assert.Contains(report.Failed, c => c.Id == "audio-stream" && c.RemediationStep == "Rendering");
        Assert.DoesNotContain(report.Failed, c => c.Id == "resolution");
    }

    [Fact]
    public void Missing_audio_stream_fails_audio_stream_and_sync_checks()
    {
        var report = QualityEvaluator.Evaluate(Facts(media: GoodMedia(hasAudio: false, audioCodec: "")), DateTime.UtcNow);
        Assert.Contains(report.Failed, c => c.Id == "audio-stream");
        Assert.Contains(report.Failed, c => c.Id == "audio-sync");
        Assert.Contains(report.Failed, c => c.Id == "audio-level");
    }

    [Fact]
    public void Audio_sync_duration_audio_level_and_black_frames_are_checked()
    {
        var media = GoodMedia(durationSeconds: 46.0, meanVolumeDb: -60.0, blackDurationSeconds: 1.2);
        var report = QualityEvaluator.Evaluate(Facts(media: media), DateTime.UtcNow);
        Assert.Contains(report.Failed, c => c.Id == "audio-sync" && c.RemediationStep == "Rendering");
        Assert.Contains(report.Failed, c => c.Id == "audio-level" && c.RemediationStep == "AudioGeneration");
        Assert.Contains(report.Failed, c => c.Id == "black-frames" && c.RemediationStep == "Rendering");
        Assert.DoesNotContain(report.Failed, c => c.Id == "duration-range"); // 46s ainda está na faixa permitida (10–180s)
    }

    [Fact]
    public void Missing_scene_images_narration_and_prompts_map_to_expected_steps()
    {
        var report = QualityEvaluator.Evaluate(
            Facts(scenesWithImage: 5, scenesWithNarration: 5, scenesWithPrompt: 5), DateTime.UtcNow);
        Assert.Contains(report.Failed, c => c.Id == "scene-images" && c.RemediationStep == "VisualGeneration");
        Assert.Contains(report.Failed, c => c.Id == "scene-narration" && c.RemediationStep == "AudioGeneration");
        Assert.Contains(report.Failed, c => c.Id == "scene-prompts" && c.RemediationStep == null && c.Severity == "critical");
    }

    [Fact]
    public void Missing_subtitles_and_unlicensed_assets_fail()
    {
        var assets = new List<AssetRightsInfo>
        {
            new("SceneImage", "cena-01.png", "unknown", false, "externo"),
            new("Narration", "narracao.wav", "licensed", false, "openai")
        };
        var report = QualityEvaluator.Evaluate(
            Facts(subtitleFileExists: false, subtitleCueCount: 0, assets: assets), DateTime.UtcNow);
        Assert.Contains(report.Failed, c => c.Id == "subtitles" && c.RemediationStep == "Rendering");
        var rights = Assert.Single(report.Failed, c => c.Id == "asset-rights");
        Assert.Null(rights.RemediationStep);
        Assert.Equal("critical", rights.Severity);
        Assert.Contains("SceneImage:cena-01.png", rights.Detail);
    }

    [Fact]
    public void No_assets_registered_fails_asset_rights()
    {
        var report = QualityEvaluator.Evaluate(Facts(assets: []), DateTime.UtcNow);
        var check = Assert.Single(report.Failed, c => c.Id == "asset-rights");
        Assert.Contains("Nenhum ativo registrado", check.Detail);
        Assert.Equal("critical", check.Severity);
    }

    [Fact]
    public void Research_sources_and_duplicate_similarity_are_enforced()
    {
        var report = QualityEvaluator.Evaluate(
            Facts(sourcesPresent: false, researchApproved: false, researchReliability: 30,
                minReliabilityScore: 60, maxSimilarityToOtherVideos: 0.9), DateTime.UtcNow);
        Assert.Contains(report.Failed, c => c.Id == "sources");
        Assert.Contains(report.Failed, c => c.Id == "duplicate-content");
        Assert.Equal(2, report.Failed.Count()); // sources + duplicate-content
    }

    [Fact]
    public void Score_is_proportional_to_passed_checks_and_summary_lists_failures()
    {
        var report = QualityEvaluator.Evaluate(Facts(subtitleFileExists: false), DateTime.UtcNow);
        Assert.False(report.Passed);
        Assert.Equal(94, report.Score); // 15/16 = 93.75 -> 94
        Assert.Contains("Reprovado em 1 de 16 verificações", report.Summary);
        Assert.Contains("Legendas geradas e legíveis", report.Summary);
        Assert.Equal(15, report.Checks.Count(c => c.Passed));
    }
}
