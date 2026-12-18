using Nexus.Domain;
using Nexus.Domain.Entities;

namespace Nexus.Application.Abstractions;

public sealed record ProviderStatus(string Kind, string Name, bool IsConfigured, IReadOnlyList<string> MissingConfiguration, bool IsDemo);

// -------------------- LLM --------------------

public sealed record LlmRequest
{
    public required string SystemPrompt { get; init; }
    public required string UserPrompt { get; init; }
    public double Temperature { get; init; } = 0.7;
    public int MaxTokens { get; init; } = 2400;
    public bool JsonMode { get; init; } = true;
    /// <summary>Modelo vindo da configuração do agente (pode ser sobrescrito pelo provedor).</summary>
    public string? Model { get; init; }
    public string? Purpose { get; init; }
}

public sealed record LlmResponse
{
    public string Text { get; init; } = string.Empty;
    public string Provider { get; init; } = string.Empty;
    public string Model { get; init; } = string.Empty;
    public long TokensIn { get; init; }
    public long TokensOut { get; init; }
    public decimal CostUsd { get; init; }
    public bool IsDemo { get; init; }
}

public interface ILlmProvider
{
    string Name { get; }
    bool IsDemo { get; }
    bool IsConfigured { get; }
    IReadOnlyList<string> MissingConfiguration { get; }
    Task<LlmResponse> CompleteAsync(LlmRequest request, CancellationToken ct);
}

public interface ILlmRouter
{
    /// <summary>Resolve o provedor solicitado ("auto" escolhe o primeiro configurado). Lança ProviderNotConfiguredException se indisponível.</summary>
    ILlmProvider Resolve(string? preferred);
    /// <summary>Resolve o provedor solicitado; retorna null quando nenhum provedor de LLM real está configurado.</summary>
    ILlmProvider? ResolveOptional(string? preferred);
    IReadOnlyList<ProviderStatus> GetStatuses();
}

// -------------------- Pesquisa / busca --------------------

public sealed record SearchHit(string Title, string Url, string Snippet, string Publisher, DateTime? PublishedAt);

public sealed record SearchResult(string Provider, IReadOnlyList<SearchHit> Hits);

public interface ISearchProvider
{
    string Name { get; }
    bool IsDemo { get; }
    bool IsConfigured { get; }
    IReadOnlyList<string> MissingConfiguration { get; }
    Task<SearchResult> SearchAsync(string query, int maxResults, CancellationToken ct);
}

public interface ISearchRouter
{
    ISearchProvider Resolve(string? preferred);
    IReadOnlyList<ProviderStatus> GetStatuses();
}

/// <summary>Obtém o texto completo de uma fonte (ex.: extract da Wikipédia) para enriquecer a pesquisa.</summary>
public interface ISourceContentReader
{
    Task<string?> ReadAsync(string url, CancellationToken ct);
}

// -------------------- TTS --------------------

public sealed record TtsRequest
{
    public required string Text { get; init; }
    public string Language { get; init; } = "pt-BR";
    public string? VoiceId { get; init; }
    public double Speed { get; init; } = 1.0;
    public string? Purpose { get; init; }
}

public sealed record TtsResult
{
    public byte[] Audio { get; init; } = [];
    public string MimeType { get; init; } = "audio/mpeg";
    public string FileExtension { get; init; } = "mp3";
    public string Provider { get; init; } = string.Empty;
    public string Model { get; init; } = string.Empty;
    public decimal CostUsd { get; init; }
    public bool IsDemo { get; init; }
    public string License { get; init; } = "Voz sintetizada por IA";
    public string? VoiceIdUsed { get; init; }
}

public interface ITtsProvider
{
    string Name { get; }
    bool IsDemo { get; }
    bool IsConfigured { get; }
    IReadOnlyList<string> MissingConfiguration { get; }
    Task<TtsResult> SynthesizeAsync(TtsRequest request, CancellationToken ct);
}

public interface ITtsRouter
{
    ITtsProvider Resolve(string? preferred);
    IReadOnlyList<ProviderStatus> GetStatuses();
}

// -------------------- Imagens --------------------

public sealed record ImageRequest
{
    public required string Prompt { get; init; }
    public string AspectRatio { get; init; } = "9:16";
    public int Width { get; init; } = 1080;
    public int Height { get; init; } = 1920;
}

public sealed record ImageResult
{
    public byte[] Bytes { get; init; } = [];
    public string MimeType { get; init; } = "image/png";
    public string FileExtension { get; init; } = "png";
    public int Width { get; init; }
    public int Height { get; init; }
    public string Provider { get; init; } = string.Empty;
    public string Model { get; init; } = string.Empty;
    public decimal CostUsd { get; init; }
    public bool IsDemo { get; init; }
    public string License { get; init; } = "Imagem gerada por IA";
}

public interface IImageProvider
{
    string Name { get; }
    bool IsDemo { get; }
    bool IsConfigured { get; }
    IReadOnlyList<string> MissingConfiguration { get; }
    Task<ImageResult> GenerateAsync(ImageRequest request, CancellationToken ct);
}

public interface IImageRouter
{
    IImageProvider Resolve(string? preferred);
    IReadOnlyList<ProviderStatus> GetStatuses();
}

// -------------------- Mídia / renderização --------------------

public sealed record MediaInfo
{
    public bool Success { get; init; }
    public string? Error { get; init; }
    public double DurationSeconds { get; init; }
    public int Width { get; init; }
    public int Height { get; init; }
    public double Fps { get; init; }
    public string VideoCodec { get; init; } = string.Empty;
    public string AudioCodec { get; init; } = string.Empty;
    public string FormatName { get; init; } = string.Empty;
    public long SizeBytes { get; init; }
    public long BitRate { get; init; }
    public bool HasAudio { get; init; }
    public bool HasVideo { get; init; }
    public double? MeanVolumeDb { get; init; }
    /// <summary>Total de segundos de quadros pretos detectados (blackdetect).</summary>
    public double BlackDurationSeconds { get; init; }
}

public interface IMediaProbe
{
    Task<MediaInfo> ProbeAsync(string absolutePath, CancellationToken ct);
}

public sealed record RenderScene
{
    public int Number { get; init; }
    public required string ImageAbsolutePath { get; init; }
    public required string AudioAbsolutePath { get; init; }
    public double DurationSeconds { get; init; }
    public required string NarrationText { get; init; }
    public string CameraMovement { get; init; } = "zoom-in";
    public string Transition { get; init; } = "fade";
}

public enum MusicMode
{
    None,
    Generated,
    Library
}

public sealed record RenderRequest
{
    public required string OutputAbsolutePath { get; init; }
    public required string WorkDirectory { get; init; }
    public required IReadOnlyList<RenderScene> Scenes { get; init; }
    public string? MusicAbsolutePath { get; init; }
    public MusicMode MusicMode { get; init; } = MusicMode.Generated;
    public double MusicVolume { get; init; } = 0.12;
    public bool IsDemo { get; init; }
    public int Width { get; init; } = 1080;
    public int Height { get; init; } = 1920;
    public int Fps { get; init; } = 30;
    public string Preset { get; init; } = "medium";
    public int Crf { get; init; } = 20;
}

public sealed record RenderResult
{
    public string OutputPath { get; init; } = string.Empty;
    public string SubtitleSrtPath { get; init; } = string.Empty;
    public string SubtitleAssPath { get; init; } = string.Empty;
    public double DurationSeconds { get; init; }
    public string MusicLicense { get; init; } = string.Empty;
    public string MusicProvider { get; init; } = string.Empty;
    public bool MusicIsDemo { get; init; }
    public IReadOnlyList<string> Steps { get; init; } = [];
}

public interface IVideoRenderer
{
    Task<RenderResult> RenderAsync(RenderRequest request, IProgress<int>? progress, CancellationToken ct);
}

// -------------------- Publicação / métricas --------------------

public sealed record OAuthTokens
{
    public string AccessToken { get; init; } = string.Empty;
    public string? RefreshToken { get; init; }
    public DateTime? ExpiresAt { get; init; }
    public string? Scopes { get; init; }
    public string? ExternalAccountId { get; init; }
    public string? DisplayName { get; init; }
}

public sealed record PublishRequest
{
    public Guid PublicationId { get; init; }
    public Platform Platform { get; init; }
    public required string VideoAbsolutePath { get; init; }
    public required string Title { get; init; }
    public required string Description { get; init; }
    public string? PublicVideoUrl { get; init; }
    public string AccessToken { get; init; } = string.Empty;
    public string? ExternalAccountId { get; init; }
    public bool IsDemo { get; init; }
}

public sealed record PublishResult
{
    public bool Success { get; init; }
    public PublicationStatus Outcome { get; init; } = PublicationStatus.Published;
    public string? ExternalId { get; init; }
    public string? ExternalUrl { get; init; }
    public string? Error { get; init; }
    public int? HttpStatus { get; init; }
    public string ResponseSummary { get; init; } = string.Empty;
    public bool Retryable { get; init; } = true;

    public static PublishResult Ok(string externalId, string? url, string summary = "", int? httpStatus = null) =>
        new() { Success = true, Outcome = PublicationStatus.Published, ExternalId = externalId, ExternalUrl = url, ResponseSummary = summary, HttpStatus = httpStatus };

    public static PublishResult Fail(string error, bool retryable = true, int? httpStatus = null, string summary = "") =>
        new() { Success = false, Outcome = PublicationStatus.Failed, Error = error, Retryable = retryable, HttpStatus = httpStatus, ResponseSummary = summary };
}

public sealed record MetricsResult
{
    public bool Success { get; init; }
    public string? Error { get; init; }
    public long Views { get; init; }
    public long Likes { get; init; }
    public long Comments { get; init; }
    public long Shares { get; init; }
    public long? Saves { get; init; }
    public double? RetentionRate { get; init; }
    public long? FollowersGained { get; init; }
    public string RawJson { get; init; } = "{}";
}

public interface IPublisher
{
    string Name { get; }
    Platform Platform { get; }
    bool IsConfigured { get; }
    IReadOnlyList<string> MissingConfiguration { get; }
    /// <summary>URLs de redirecionamento que precisam estar cadastradas no app da plataforma.</summary>
    string RedirectUri { get; }
    string BuildAuthorizationUrl(string state, string redirectUri, string? codeVerifier);
    Task<OAuthTokens> ExchangeCodeAsync(string code, string redirectUri, string? codeVerifier, CancellationToken ct);
    Task<OAuthTokens?> RefreshAsync(string refreshToken, CancellationToken ct);
    Task<PublishResult> PublishAsync(PublishRequest request, CancellationToken ct);
    Task<MetricsResult> GetMetricsAsync(string externalId, string accessToken, CancellationToken ct);
}

public interface IPublisherRouter
{
    /// <summary>Resolve o adaptador da plataforma. Com demo = true retorna o adaptador simulado (nunca chama APIs reais).</summary>
    IPublisher Resolve(Platform platform, bool demo = false);
    IReadOnlyList<PublisherStatus> GetStatuses();
}

public sealed record PublisherStatus(string Platform, bool IsConfigured, IReadOnlyList<string> MissingConfiguration, string RedirectUri);
