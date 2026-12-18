using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Nexus.Application.Abstractions;
using Nexus.Application.Common;
using Nexus.Domain;

namespace Nexus.Infrastructure.Providers;

/// <summary>
/// Base para provedores de vídeo que requerem credenciais de API.
/// Cada provedor real deve herdar desta classe e implementar GenerateAsync/PollStatusAsync/CancelAsync.
/// </summary>
public abstract class ApiVideoProviderBase : IVideoGenerationProvider
{
    protected readonly HttpClient HttpClient;
    protected readonly string? ApiKey;

    protected ApiVideoProviderBase(string name, VideoProviderKind kind, string generationType, string? apiKey, HttpClient httpClient, ILogger? logger = null, IReadOnlyList<string>? supportedModels = null)
    {
        Name = name;
        Kind = kind;
        GenerationType = generationType;
        ApiKey = apiKey;
        HttpClient = httpClient;
        _logger = logger;
        SupportedModels = supportedModels ?? [];
    }

    public string Name { get; }
    public VideoProviderKind Kind { get; }
    public string GenerationType { get; }
    public bool IsDemo { get; } = false;

    public virtual bool IsConfigured => !string.IsNullOrWhiteSpace(ApiKey);
    public virtual IReadOnlyList<string> MissingConfiguration =>
        IsConfigured ? [] : [$"{Name.ToUpperInvariant()}_API_KEY"];

    public virtual IReadOnlyList<string> SupportedModels { get; }

    public abstract Task<bool> CheckAvailabilityAsync(CancellationToken ct);
    public abstract Task<VideoGenerationResult> GenerateAsync(VideoGenerationRequest request, CancellationToken ct);
    public abstract Task<VideoGenerationResult> PollStatusAsync(string externalTaskId, CancellationToken ct);
    public abstract Task<bool> CancelAsync(string externalTaskId, CancellationToken ct);

    protected readonly ILogger? _logger;

    protected static T? DeserializeJson<T>(string json) =>
        JsonSerializer.Deserialize<T>(json, new JsonSerializerOptions { PropertyNameCaseInsensitive = true });

    protected VideoGenerationResult MapError(Exception ex, bool retryable = true) =>
        VideoGenerationResult.Fail(
            ex.Message,
            ex switch
            {
                HttpRequestException => GenerationErrorType.Temporary,
                TaskCanceledException => GenerationErrorType.Timeout,
                _ => GenerationErrorType.Processing
            },
            retryable);
}

/// <summary>
/// Hera — motion graphics, animações gráficas, tipografia animada.
/// Documentação: https://hera.video/
/// STATUS: Estrutura criada. Implementar chamadas reais à API oficial quando credenciais estiverem disponíveis.
/// </summary>
public sealed class HeraVideoProvider : ApiVideoProviderBase
{
    public HeraVideoProvider(string? apiKey, HttpClient httpClient, ILogger? logger = null)
        : base("Hera", VideoProviderKind.Hera, "motion", apiKey, httpClient, logger, ["hera-motion-1", "hera-typography-1"])
    {
    }

    public override Task<bool> CheckAvailabilityAsync(CancellationToken ct)
    {
        if (!IsConfigured) return Task.FromResult(false);
        // TODO: Implementar chamada real à API da Hera (GET /health ou similar)
        return Task.FromResult(true);
    }

    public override Task<VideoGenerationResult> GenerateAsync(VideoGenerationRequest request, CancellationToken ct)
    {
        // TODO: Implementar POST para a API da Hera com parâmetros de motion graphics/tipografia
        throw new NotImplementedException("Hera API não implementada. Configure Hera_API_KEY e implemente a chamada à https://hera.video/");
    }

    public override Task<VideoGenerationResult> PollStatusAsync(string externalTaskId, CancellationToken ct)
    {
        // TODO: Implementar GET para consultar status de task assíncrona da Hera
        throw new NotImplementedException("Hera API não implementada.");
    }

    public override Task<bool> CancelAsync(string externalTaskId, CancellationToken ct)
    {
        // TODO: Implementar DELETE para cancelar task da Hera
        return Task.FromResult(false);
    }
}

/// <summary>
/// Kling AI — cenas cinematográficas, animação de imagens e vídeo a partir de prompts.
/// Documentação: https://klingai.com/
/// STATUS: Estrutura criada. Implementar chamadas reais à API oficial quando credenciais estiverem disponíveis.
/// </summary>
public sealed class KlingVideoProvider : ApiVideoProviderBase
{
    public KlingVideoProvider(string? apiKey, HttpClient httpClient, ILogger? logger = null)
        : base("Kling", VideoProviderKind.Kling, "video", apiKey, httpClient, logger, ["kling-v1.5", "kling-v1.6"])
    {
    }

    public override Task<bool> CheckAvailabilityAsync(CancellationToken ct)
    {
        if (!IsConfigured) return Task.FromResult(false);
        // TODO: Implementar chamada real à API da Kling
        return Task.FromResult(true);
    }

    public override Task<VideoGenerationResult> GenerateAsync(VideoGenerationRequest request, CancellationToken ct)
    {
        // TODO: Implementar POST para a API da Kling (geração de vídeo a partir de prompt/imagem)
        throw new NotImplementedException("Kling API não implementada. Configure KLING_API_KEY e implemente a chamada à API oficial da Kling AI.");
    }

    public override Task<VideoGenerationResult> PollStatusAsync(string externalTaskId, CancellationToken ct)
    {
        throw new NotImplementedException("Kling API não implementada.");
    }

    public override Task<bool> CancelAsync(string externalTaskId, CancellationToken ct)
    {
        return Task.FromResult(false);
    }
}

/// <summary>
/// Google Veo — geração de cenas audiovisuais a partir de descrições e imagens.
/// Documentação: https://ai.google.dev/
/// STATUS: Estrutura criada. Implementar chamadas reais à API oficial quando credenciais estiverem disponíveis.
/// </summary>
public sealed class VeoVideoProvider : ApiVideoProviderBase
{
    public VeoVideoProvider(string? apiKey, HttpClient httpClient, ILogger? logger = null)
        : base("Veo", VideoProviderKind.Veo, "video", apiKey, httpClient, logger, ["veo-2", "veo-2-0"])
    {
    }

    public override Task<bool> CheckAvailabilityAsync(CancellationToken ct)
    {
        if (!IsConfigured) return Task.FromResult(false);
        // TODO: Implementar chamada real à API do Google Veo
        return Task.FromResult(true);
    }

    public override Task<VideoGenerationResult> GenerateAsync(VideoGenerationRequest request, CancellationToken ct)
    {
        // TODO: Implementar POST para a API do Google Veo
        throw new NotImplementedException("Google Veo API não implementada. Configure VEO_API_KEY e implemente a chamada à https://ai.google.dev/");
    }

    public override Task<VideoGenerationResult> PollStatusAsync(string externalTaskId, CancellationToken ct)
    {
        throw new NotImplementedException("Google Veo API não implementada.");
    }

    public override Task<bool> CancelAsync(string externalTaskId, CancellationToken ct)
    {
        return Task.FromResult(false);
    }
}

/// <summary>
/// Remotion — animações programáticas (React), gráficos, mapas, documentos, transições.
/// Documentação: https://www.remotion.dev/
/// STATUS: Estrutura criada. O Remotion roda localmente (Node.js + React), não é uma API remota.
/// Implementar invocação de processo Remotion local quando necessário.
/// </summary>
public sealed class RemotionVideoProvider : IVideoGenerationProvider
{
    public string Name { get; } = "Remotion";
    public VideoProviderKind Kind { get; } = VideoProviderKind.Remotion;
    public string GenerationType { get; } = "programmatic";
    public bool IsDemo { get; } = false;
    public bool IsConfigured { get; } = true; // não requer credenciais externas
    public IReadOnlyList<string> MissingConfiguration { get; } = [];
    public IReadOnlyList<string> SupportedModels { get; } = ["remotion-video-1"];

    public Task<bool> CheckAvailabilityAsync(CancellationToken ct)
    {
        // TODO: Verificar se Node.js e Remotion CLI estão instalados no ambiente
        return Task.FromResult(true);
    }

    public Task<VideoGenerationResult> GenerateAsync(VideoGenerationRequest request, CancellationToken ct)
    {
        // TODO: Implementar invocação de Remotion local (npx remotion render) com parâmetros de animação programática
        throw new NotImplementedException("Remotion não implementado. Instalar Node.js + Remotion CLI e implementar invocação de processo local.");
    }

    public Task<VideoGenerationResult> PollStatusAsync(string externalTaskId, CancellationToken ct)
    {
        throw new NotImplementedException("Remotion não implementado.");
    }

    public Task<bool> CancelAsync(string externalTaskId, CancellationToken ct)
    {
        return Task.FromResult(false);
    }
}
