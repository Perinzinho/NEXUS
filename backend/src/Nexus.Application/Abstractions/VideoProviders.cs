using Nexus.Domain;
using Nexus.Domain.Entities;

namespace Nexus.Application.Abstractions;

/// <summary>Resultado de geração de uma cena ou ativo por um provedor.</summary>
public sealed record VideoGenerationResult
{
    public bool Success { get; init; }
    public string Provider { get; init; } = string.Empty;
    public string Model { get; init; } = string.Empty;
    /// <summary>Caminho relativo do arquivo gerado (no storage local).</summary>
    public string? FileRelativePath { get; init; }
    /// <summary>URL pública do resultado (quando o provedor disponibiliza).</summary>
    public string? ResultUrl { get; init; }
    public byte[]? FileBytes { get; init; }
    public string? MimeType { get; init; }
    public int? Width { get; init; }
    public int? Height { get; init; }
    public double? DurationSeconds { get; init; }
    public decimal CostUsd { get; init; }
    public string? ExternalTaskId { get; init; } // ID assíncrono do provedor
    public bool IsAsync { get; init; } // true se o resultado ainda não está pronto
    public bool IsDemo { get; init; }
    public string? License { get; init; }
    public string? CopyrightNote { get; init; }
    public string? Error { get; init; }
    public GenerationErrorType ErrorType { get; init; } = GenerationErrorType.Temporary;
    public bool Retryable { get; init; } = true;
    public int? HttpStatus { get; init; }
    public string ResponseSummary { get; init; } = string.Empty;

    public static VideoGenerationResult Ok(string provider, string model, string? fileRelativePath, decimal costUsd, bool isDemo, string? license = null, string? copyrightNote = null) =>
        new() { Success = true, Provider = provider, Model = model, FileRelativePath = fileRelativePath, CostUsd = costUsd, IsDemo = isDemo, License = license, CopyrightNote = copyrightNote };

    public static VideoGenerationResult Fail(string error, GenerationErrorType errorType, bool retryable, string provider = "", string? responseSummary = null, int? httpStatus = null) =>
        new() { Success = false, Error = error, ErrorType = errorType, Retryable = retryable, Provider = provider, ResponseSummary = responseSummary ?? string.Empty, HttpStatus = httpStatus };
}

/// <summary>Solicitação de geração de cena/ativo para um provedor de vídeo.</summary>
public sealed record VideoGenerationRequest
{
    public required string TaskType { get; init; } // "scene_video", "scene_image", "audio", "subtitle", "composite"
    public required string Prompt { get; init; }
    public string? NegativePrompt { get; init; }
    public string? Model { get; init; }
    public int Width { get; init; } = 1080;
    public int Height { get; init; } = 1920;
    public int DurationSeconds { get; init; } = 5;
    public string AspectRatio { get; init; } = "9:16";
    public int Fps { get; init; } = 30;
    public string? ReferenceImageRelativePath { get; init; }
    public string? ReferenceAudioRelativePath { get; init; }
    public string? NarrationText { get; init; }
    public string Language { get; init; } = "pt-BR";
    public string? VoiceId { get; init; }
    public double VoiceSpeed { get; init; } = 1.0;
    public string? Style { get; init; }
    public string? CameraMovement { get; init; }
    public string? Transition { get; init; }
    public string EffectsJson { get; init; } = "[]";
    public Dictionary<string, object>? ProviderSpecificJson { get; init; } // parâmetros específicos do provedor
    public bool IsDemo { get; init; }
    public int Priority { get; init; } = 100;
    public int TimeoutSeconds { get; init; } = 300;
}

/// <summary>Resultado de avaliação de qualidade de uma cena/vídeo.</summary>
public sealed record VideoQualityCheckResult
{
    public int Score { get; init; } // 0-100
    public bool Passed { get; init; }
    public int MinScore { get; init; }
    public string Summary { get; init; } = string.Empty;
    public List<QualityCheckItem> Checks { get; init; } = [];
    public string? RemediationStep { get; init; }
    public string DetailsJson { get; init; } = "{}";

    public sealed record QualityCheckItem(string Name, bool Passed, string? Detail = null);
}

/// <summary>Decisão de roteamento do Model Router.</summary>
public sealed record RoutingDecision
{
    public string ProviderName { get; init; } = string.Empty;
    public string? ModelId { get; init; }
    public VideoProviderKind ProviderKind { get; init; }
    public decimal EstimatedCostUsd { get; init; }
    public int EstimatedSeconds { get; init; }
    public string Reason { get; init; } = string.Empty;
    public List<string> Alternatives { get; init; } = [];
}

/// <summary>Status de um provedor de vídeo.</summary>
public sealed record VideoProviderStatus(string Kind, string Name, string GenerationType, bool IsEnabled, bool IsConfigured, IReadOnlyList<string> MissingConfiguration, int Priority, bool IsDemo);

/// <summary>Abstração de um provedor de geração audiovisual.</summary>
public interface IVideoGenerationProvider
{
    string Name { get; }
    VideoProviderKind Kind { get; }
    string GenerationType { get; } // "video", "image", "audio", "programmatic", "composite"
    bool IsDemo { get; }
    bool IsConfigured { get; }
    IReadOnlyList<string> MissingConfiguration { get; }
    IReadOnlyList<string> SupportedModels { get; }
    /// <summary>Verifica se o provedor está disponível (credenciais válidas, serviço responde).</summary>
    Task<bool> CheckAvailabilityAsync(CancellationToken ct);
    /// <summary>Gera um ativo/cena. Pode ser assíncrono (IsAsync=true) quando o provedor processa em background.</summary>
    Task<VideoGenerationResult> GenerateAsync(VideoGenerationRequest request, CancellationToken ct);
    /// <summary>Consulta o status de uma geração assíncrona iniciada anteriormente.</summary>
    Task<VideoGenerationResult> PollStatusAsync(string externalTaskId, CancellationToken ct);
    /// <summary>Cancela uma operação em andamento, quando suportado.</summary>
    Task<bool> CancelAsync(string externalTaskId, CancellationToken ct);
}

/// <summary>Roteador de provedores de vídeo: resolve qual provedor usar para cada tipo de tarefa.</summary>
public interface IVideoGenerationRouter
{
    IVideoGenerationProvider Resolve(VideoProviderKind kind, bool demo = false);
    IVideoGenerationProvider? ResolveOptional(VideoProviderKind kind, bool demo = false);
    IReadOnlyList<VideoProviderStatus> GetStatuses();
    /// <summary>Resolve o melhor provedor para uma tarefa específica considerando custo, disponibilidade e qualidade.</summary>
    Task<RoutingDecision> RouteAsync(string taskType, VisualStyle visualStyle, int durationSeconds, int width, int height, bool isDemo, CancellationToken ct);
}

/// <summary>Avaliador de qualidade de vídeo/cena.</summary>
public interface IVideoQualityEvaluator
{
    Task<VideoQualityCheckResult> EvaluateAsync(string absoluteFilePath, string narrationText, string visualDescription, VisualStyle style, int minScore, CancellationToken ct);
}

/// <summary>Compositor de vídeo final usando FFmpeg.</summary>
public interface IVideoComposer
{
    Task<string> ComposeAsync(string outputAbsolutePath, string workDirectory, IReadOnlyList<VideoSceneComposition> scenes, string? musicAbsolutePath, double musicVolume, int width, int height, int fps, bool isDemo, CancellationToken ct);
}

/// <summary>Descrição de uma cena para composição final.</summary>
public sealed record VideoSceneComposition(int Number, string FileAbsolutePath, double DurationSeconds, string NarrationText, string? SubtitleAbsolutePath, string CameraMovement, string Transition, string EffectsJson);
