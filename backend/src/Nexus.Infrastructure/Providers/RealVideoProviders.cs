using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Nexus.Application.Abstractions;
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

    /// <summary>Adiciona o cabeçalho de autorização da API do Google (chave de API).</summary>
    protected void AddGoogleApiKey(HttpRequestMessage request, string? apiKey)
    {
        if (!string.IsNullOrWhiteSpace(apiKey))
            request.Headers.Add("x-goog-api-key", apiKey);
    }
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
        throw new NotImplementedException("Hera API não implementada. Configure HERA_API_KEY e implemente a chamada à https://hera.video/");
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
/// Implementação real usando a API oficial da Kling AI (v1/videos/generation).
/// Configure KLING_API_KEY com uma chave de API válida da Kling AI.
/// </summary>
public sealed class KlingVideoProvider : ApiVideoProviderBase
{
    private const string BaseUrl = "https://api.klingai.com/v1";

    public KlingVideoProvider(string? apiKey, HttpClient httpClient, ILogger? logger = null)
        : base("Kling", VideoProviderKind.Kling, "video", apiKey, httpClient, logger, ["kling-v1.5", "kling-v1.6"])
    {
    }

    public override Task<bool> CheckAvailabilityAsync(CancellationToken ct)
    {
        if (!IsConfigured) return Task.FromResult(false);
        try
        {
            var request = new HttpRequestMessage(HttpMethod.Get, $"{BaseUrl}/videos/generation");
            request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", ApiKey);
            var task = HttpClient.SendAsync(request, ct);
            task.Wait(TimeSpan.FromSeconds(10), ct);
            return Task.FromResult(task.IsCompletedSuccessfully && task.Result.IsSuccessStatusCode);
        }
        catch
        {
            return Task.FromResult(false);
        }
    }

    public override async Task<VideoGenerationResult> GenerateAsync(VideoGenerationRequest request, CancellationToken ct)
    {
        if (!IsConfigured)
            return VideoGenerationResult.Fail("Kling não configurado: KLING_API_KEY ausente.", GenerationErrorType.NotConfigured, false, Name);

        var url = $"{BaseUrl}/videos/generation";

        var payload = new Dictionary<string, object>
        {
            ["prompt"] = request.Prompt,
            ["model_name"] = string.IsNullOrWhiteSpace(request.Model) ? "kling-v1.5" : request.Model,
            ["duration"] = Math.Max(5, request.DurationSeconds),
            ["aspect_ratio"] = request.AspectRatio,
            ["negative_prompt"] = request.NegativePrompt ?? string.Empty,
            ["cfg_scale"] = 0.5
        };

        using var httpRequest = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = new StringContent(JsonSerializer.Serialize(payload), System.Text.Encoding.UTF8, "application/json")
        };
        httpRequest.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", ApiKey);

        _logger?.LogInformation("Kling: iniciando geração de vídeo (modelo={Modelo}, duração={Duracao}s, proporcao={Proporcao})", request.Model, request.DurationSeconds, request.AspectRatio);

        try
        {
            var response = await HttpClient.SendAsync(httpRequest, ct);
            var body = await response.Content.ReadAsStringAsync(ct);

            if (!response.IsSuccessStatusCode)
            {
                var retryable = (int)response.StatusCode >= 500 || response.StatusCode == System.Net.HttpStatusCode.TooManyRequests;
                var errorType = response.StatusCode switch
                {
                    System.Net.HttpStatusCode.Unauthorized or System.Net.HttpStatusCode.Forbidden => GenerationErrorType.Authentication,
                    System.Net.HttpStatusCode.TooManyRequests => GenerationErrorType.RateLimit,
                    System.Net.HttpStatusCode.RequestTimeout or System.Net.HttpStatusCode.GatewayTimeout => GenerationErrorType.Timeout,
                    _ => GenerationErrorType.Processing
                };
                return VideoGenerationResult.Fail($"Kling API HTTP {(int)response.StatusCode}: {TextAnalysis.Truncate(body, 500)}", errorType, retryable, Name, body, (int)response.StatusCode);
            }

            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;

            // Kling retorna task_id na resposta
            string? taskId = null;
            if (root.TryGetProperty("data", out var dataProp))
            {
                if (dataProp.TryGetProperty("task_id", out var taskIdProp))
                    taskId = taskIdProp.GetString();
            }
            if (string.IsNullOrWhiteSpace(taskId) && root.TryGetProperty("task_id", out var directTaskId))
                taskId = directTaskId.GetString();

            if (string.IsNullOrWhiteSpace(taskId))
                return VideoGenerationResult.Fail("Kling não retornou task_id.", GenerationErrorType.Processing, true, Name, body);

            decimal costUsd = EstimateKlingCost(request.Model, request.DurationSeconds);

            // Verifica se o resultado já está disponível (síncrono)
            string? videoUrl = null;
            if (dataProp.TryGetProperty("video_list", out var videoListProp) && videoListProp.ValueKind == JsonValueKind.Array && videoListProp.GetArrayLength() > 0)
            {
                var firstVideo = videoListProp[0];
                if (firstVideo.TryGetProperty("url", out var urlProp))
                    videoUrl = urlProp.GetString();
            }

            if (!string.IsNullOrWhiteSpace(videoUrl))
            {
                return new VideoGenerationResult
                {
                    Success = true,
                    Provider = Name,
                    Model = request.Model ?? "kling-v1.5",
                    FileRelativePath = null,
                    ResultUrl = videoUrl,
                    CostUsd = costUsd,
                    IsDemo = false,
                    License = "Kling AI - termos de serviço padrão",
                    CopyrightNote = "Conteúdo gerado por IA da Kling AI",
                    ResponseSummary = $"Vídeo gerado: {videoUrl}"
                };
            }

            // Caso contrário, é assíncrono: retorna task_id para polling
            return new VideoGenerationResult
            {
                Success = true,
                Provider = Name,
                Model = request.Model ?? "kling-v1.5",
                FileRelativePath = null,
                CostUsd = costUsd,
                IsDemo = false,
                IsAsync = true,
                ExternalTaskId = taskId,
                License = "Kling AI - termos de serviço padrão",
                CopyrightNote = "Conteúdo gerado por IA da Kling AI",
                ResponseSummary = $"Tarefa iniciada: {taskId}"
            };
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            return MapError(ex, true);
        }
    }

    public override async Task<VideoGenerationResult> PollStatusAsync(string externalTaskId, CancellationToken ct)
    {
        if (!IsConfigured)
            return VideoGenerationResult.Fail("Kling não configurado: KLING_API_KEY ausente.", GenerationErrorType.NotConfigured, false, Name);

        var url = $"{BaseUrl}/videos/generation/{externalTaskId}";
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", ApiKey);

        try
        {
            var response = await HttpClient.SendAsync(request, ct);
            var body = await response.Content.ReadAsStringAsync(ct);

            if (!response.IsSuccessStatusCode)
            {
                var retryable = (int)response.StatusCode >= 500 || response.StatusCode == System.Net.HttpStatusCode.TooManyRequests;
                return VideoGenerationResult.Fail($"Kling poll HTTP {(int)response.StatusCode}: {TextAnalysis.Truncate(body, 500)}", GenerationErrorType.Temporary, retryable, Name, body, (int)response.StatusCode);
            }

            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;

            // Kling retorna status: "succeeded", "failed", "processing"
            string? status = null;
            if (root.TryGetProperty("data", out var dataProp))
            {
                if (dataProp.TryGetProperty("status", out var statusProp))
                    status = statusProp.GetString();
            }
            if (string.IsNullOrWhiteSpace(status) && root.TryGetProperty("status", out var directStatus))
                status = directStatus.GetString();

            if (string.Equals(status, "failed", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(status, "error", StringComparison.OrdinalIgnoreCase))
            {
                var errorMsg = root.TryGetProperty("data", out var dp) && dp.TryGetProperty("fail_reason", out var fr) ? fr.GetString() ?? "Falha desconhecida" : "Falha desconhecida";
                return VideoGenerationResult.Fail($"Kling falhou: {errorMsg}", GenerationErrorType.Processing, false, Name, body);
            }

            if (!string.Equals(status, "succeeded", StringComparison.OrdinalIgnoreCase))
            {
                // Ainda processando
                return new VideoGenerationResult
                {
                    Success = true,
                    Provider = Name,
                    Model = string.Empty,
                    FileRelativePath = null,
                    CostUsd = 0,
                    IsDemo = false,
                    IsAsync = true,
                    ExternalTaskId = externalTaskId,
                    ResponseSummary = $"Operação ainda em processamento (status={status})."
                };
            }

            // Concluído: extrai URL do vídeo
            string? videoUrl = null;
            if (root.TryGetProperty("data", out var data2Prop))
            {
                if (data2Prop.TryGetProperty("video_list", out var videoListProp) && videoListProp.ValueKind == JsonValueKind.Array && videoListProp.GetArrayLength() > 0)
                {
                    var firstVideo = videoListProp[0];
                    if (firstVideo.TryGetProperty("url", out var urlProp))
                        videoUrl = urlProp.GetString();
                }
            }

            if (string.IsNullOrWhiteSpace(videoUrl))
                return VideoGenerationResult.Fail("Kling concluiu mas não retornou URL do vídeo.", GenerationErrorType.Processing, false, Name, body);

            decimal costUsd = EstimateKlingCost("kling-v1.5", 5);

            return new VideoGenerationResult
            {
                Success = true,
                Provider = Name,
                Model = "kling-v1.5",
                FileRelativePath = null,
                ResultUrl = videoUrl,
                CostUsd = costUsd,
                IsDemo = false,
                License = "Kling AI - termos de serviço padrão",
                CopyrightNote = "Conteúdo gerado por IA da Kling AI",
                ResponseSummary = $"Vídeo gerado: {videoUrl}"
            };
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            return MapError(ex, true);
        }
    }

    public override Task<bool> CancelAsync(string externalTaskId, CancellationToken ct)
    {
        // Kling não expõe cancelamento direto simples via REST
        return Task.FromResult(false);
    }

    private static decimal EstimateKlingCost(string? model, int durationSeconds)
    {
        // Estimativa aproximada (atualizar com preços oficiais da Kling AI)
        return durationSeconds * 0.08m;
    }
}

/// <summary>
/// Google Veo — geração de cenas audiovisuais a partir de descrições e imagens.
/// Documentação: https://ai.google.dev/
/// Implementação real usando a Google Generative Language API (predictLongRunning + operations poll).
/// Configure VEO_API_KEY com uma chave de API do Google Cloud com a API Generative Language ativada.
/// </summary>
public sealed class VeoVideoProvider : ApiVideoProviderBase
{
    private const string BaseUrl = "https://generativelanguage.googleapis.com/v1beta";

    public VeoVideoProvider(string? apiKey, HttpClient httpClient, ILogger? logger = null)
        : base("Veo", VideoProviderKind.Veo, "video", apiKey, httpClient, logger, ["veo-2.0-generate-001", "veo-2-0"])
    {
    }

    public override Task<bool> CheckAvailabilityAsync(CancellationToken ct)
    {
        if (!IsConfigured) return Task.FromResult(false);
        // Verifica se a chave de API é válida listando modelos disponíveis
        try
        {
            var request = new HttpRequestMessage(HttpMethod.Get, $"{BaseUrl}/models");
            AddGoogleApiKey(request, ApiKey);
            var task = HttpClient.SendAsync(request, ct);
            task.Wait(TimeSpan.FromSeconds(10), ct);
            return Task.FromResult(task.IsCompletedSuccessfully && task.Result.IsSuccessStatusCode);
        }
        catch
        {
            return Task.FromResult(false);
        }
    }

    public override async Task<VideoGenerationResult> GenerateAsync(VideoGenerationRequest request, CancellationToken ct)
    {
        if (!IsConfigured)
            return VideoGenerationResult.Fail("Veo não configurado: VEO_API_KEY ausente.", GenerationErrorType.NotConfigured, false, Name);

        var model = string.IsNullOrWhiteSpace(request.Model) ? "veo-2.0-generate-001" : request.Model;
        var url = $"{BaseUrl}/models/{model}:predictLongRunning";

        // Monta o payload da requisição conforme a API do Google Veo
        var payload = new Dictionary<string, object>
        {
            ["prompt"] = request.Prompt,
            ["video"] = new Dictionary<string, object>
            {
                ["durationSeconds"] = Math.Max(1, request.DurationSeconds),
                ["aspectRatio"] = request.AspectRatio,
                ["personGeneration"] = "allow",
                ["resolution"] = "1080p"
            }
        };

        if (!string.IsNullOrWhiteSpace(request.NegativePrompt))
            payload["negativePrompt"] = request.NegativePrompt;

        using var httpRequest = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = new StringContent(JsonSerializer.Serialize(payload), System.Text.Encoding.UTF8, "application/json")
        };
        AddGoogleApiKey(httpRequest, ApiKey);

        _logger?.LogInformation("Veo: iniciando geração de vídeo (modelo={Modelo}, duração={Duracao}s, proporcao={Proporcao})", model, request.DurationSeconds, request.AspectRatio);

        try
        {
            var response = await HttpClient.SendAsync(httpRequest, ct);
            var body = await response.Content.ReadAsStringAsync(ct);

            if (!response.IsSuccessStatusCode)
            {
                var retryable = (int)response.StatusCode >= 500 || response.StatusCode == System.Net.HttpStatusCode.TooManyRequests;
                var errorType = response.StatusCode switch
                {
                    System.Net.HttpStatusCode.Unauthorized or System.Net.HttpStatusCode.Forbidden => GenerationErrorType.Authentication,
                    System.Net.HttpStatusCode.TooManyRequests => GenerationErrorType.RateLimit,
                    System.Net.HttpStatusCode.RequestTimeout or System.Net.HttpStatusCode.GatewayTimeout => GenerationErrorType.Timeout,
                    _ => GenerationErrorType.Processing
                };
                return VideoGenerationResult.Fail($"Veo API HTTP {(int)response.StatusCode}: {TextAnalysis.Truncate(body, 500)}", errorType, retryable, Name, body, (int)response.StatusCode);
            }

            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;

            // A API do Google retorna uma operação de longa duração (LRO)
            string? operationName = null;
            if (root.TryGetProperty("name", out var nameProp))
                operationName = nameProp.GetString();

            if (string.IsNullOrWhiteSpace(operationName))
                return VideoGenerationResult.Fail("Veo não retornou nome de operação.", GenerationErrorType.Processing, true, Name, body);

            // Para Veo, a geração pode ser síncrona (resultado direto) ou assíncrona (operacao)
            // Verifica se já há um resultado de vídeo na resposta
            string? videoUri = null;
            if (root.TryGetProperty("response", out var responseProp))
            {
                if (responseProp.TryGetProperty("videos", out var videosProp) && videosProp.ValueKind == JsonValueKind.Array && videosProp.GetArrayLength() > 0)
                {
                    var firstVideo = videosProp[0];
                    if (firstVideo.TryGetProperty("video", out var videoProp))
                    {
                        if (videoProp.TryGetProperty("uri", out var uriProp))
                            videoUri = uriProp.GetString();
                    }
                }
            }

            decimal costUsd = EstimateVeoCost(model, request.DurationSeconds);

            if (!string.IsNullOrWhiteSpace(videoUri))
            {
                // Resultado direto disponível
                return new VideoGenerationResult
                {
                    Success = true,
                    Provider = Name,
                    Model = model,
                    FileRelativePath = null,
                    CostUsd = costUsd,
                    IsDemo = false,
                    License = "Google Veo - termos de serviço padrão",
                    CopyrightNote = "Conteúdo gerado por IA do Google Veo"
                };
            }

            // Operação assíncrona: retorna o externalTaskId para polling
            return new VideoGenerationResult
            {
                Success = true,
                Provider = Name,
                Model = model,
                FileRelativePath = null,
                CostUsd = costUsd,
                IsDemo = false,
                IsAsync = true,
                ExternalTaskId = operationName,
                License = "Google Veo - termos de serviço padrão",
                CopyrightNote = "Conteúdo gerado por IA do Google Veo",
                ResponseSummary = $"Operação iniciada: {operationName}"
            };
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            return MapError(ex, true);
        }
    }

    public override async Task<VideoGenerationResult> PollStatusAsync(string externalTaskId, CancellationToken ct)
    {
        if (!IsConfigured)
            return VideoGenerationResult.Fail("Veo não configurado: VEO_API_KEY ausente.", GenerationErrorType.NotConfigured, false, Name);

        var url = $"{BaseUrl}/{externalTaskId}";
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        AddGoogleApiKey(request, ApiKey);

        try
        {
            var response = await HttpClient.SendAsync(request, ct);
            var body = await response.Content.ReadAsStringAsync(ct);

            if (!response.IsSuccessStatusCode)
            {
                var retryable = (int)response.StatusCode >= 500 || response.StatusCode == System.Net.HttpStatusCode.TooManyRequests;
                return VideoGenerationResult.Fail($"Veo poll HTTP {(int)response.StatusCode}: {TextAnalysis.Truncate(body, 500)}", GenerationErrorType.Temporary, retryable, Name, body, (int)response.StatusCode);
            }

            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;

            // Verifica se a operação está concluída
            bool done = root.TryGetProperty("done", out var doneProp) && doneProp.GetBoolean();

            if (!done)
            {
                // Ainda processando
                return new VideoGenerationResult
                {
                    Success = true,
                    Provider = Name,
                    Model = string.Empty,
                    FileRelativePath = null,
                    CostUsd = 0,
                    IsDemo = false,
                    IsAsync = true,
                    ExternalTaskId = externalTaskId,
                    ResponseSummary = "Operação ainda em processamento."
                };
            }

            // Operação concluída: extrai o resultado
            string? videoUri = null;
            if (root.TryGetProperty("response", out var responseProp))
            {
                if (responseProp.TryGetProperty("videos", out var videosProp) && videosProp.ValueKind == JsonValueKind.Array && videosProp.GetArrayLength() > 0)
                {
                    var firstVideo = videosProp[0];
                    if (firstVideo.TryGetProperty("video", out var videoProp))
                    {
                        if (videoProp.TryGetProperty("uri", out var uriProp))
                            videoUri = uriProp.GetString();
                    }
                }
            }

            if (root.TryGetProperty("error", out var errorProp))
            {
                var errorMsg = errorProp.TryGetProperty("message", out var msgProp) ? msgProp.GetString() ?? "Erro desconhecido" : "Erro desconhecido";
                return VideoGenerationResult.Fail($"Veo erro na operação: {errorMsg}", GenerationErrorType.Processing, false, Name, body);
            }

            if (string.IsNullOrWhiteSpace(videoUri))
                return VideoGenerationResult.Fail("Veo concluiu mas não retornou URI de vídeo.", GenerationErrorType.Processing, false, Name, body);

            decimal costUsd = EstimateVeoCost("veo-2.0-generate-001", 5);

            return new VideoGenerationResult
            {
                Success = true,
                Provider = Name,
                Model = "veo-2.0-generate-001",
                FileRelativePath = null,
                ResultUrl = videoUri,
                CostUsd = costUsd,
                IsDemo = false,
                License = "Google Veo - termos de serviço padrão",
                CopyrightNote = "Conteúdo gerado por IA do Google Veo",
                ResponseSummary = $"Vídeo gerado: {videoUri}"
            };
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            return MapError(ex, true);
        }
    }

    public override Task<bool> CancelAsync(string externalTaskId, CancellationToken ct)
    {
        // O Google não expõe cancelamento direto para operações Veo via REST simples
        return Task.FromResult(false);
    }

    private static decimal EstimateVeoCost(string model, int durationSeconds)
    {
        // Estimativa aproximada (atualizar com preços oficiais do Google)
        return model switch
        {
            "veo-2.0-generate-001" => durationSeconds * 0.06m,
            "veo-2-0" => durationSeconds * 0.06m,
            _ => durationSeconds * 0.05m
        };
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
