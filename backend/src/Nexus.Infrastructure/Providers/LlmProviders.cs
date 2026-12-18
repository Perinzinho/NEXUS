using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Nexus.Application.Abstractions;
using Nexus.Application.Common;

namespace Nexus.Infrastructure.Providers;

internal static class HttpHelpers
{
    public static async Task<string> ReadCheckedAsync(HttpResponseMessage response, string provider, CancellationToken ct)
    {
        var body = await response.Content.ReadAsStringAsync(ct);
        if (response.IsSuccessStatusCode) return body;
        var retryable = (int)response.StatusCode >= 500 || response.StatusCode == HttpStatusCode.TooManyRequests || response.StatusCode == HttpStatusCode.RequestTimeout;
        var snippet = body.Length > 400 ? body[..400] : body;
        throw new ExternalServiceException($"{provider}: HTTP {(int)response.StatusCode} — {snippet}", retryable, (int)response.StatusCode);
    }

    public static StringContent JsonContent(object payload) => new(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json");
}

/// <summary>LLM compatível com a API OpenAI (/chat/completions): OpenAI, Groq, DeepSeek, OpenRouter, LM Studio, vLLM etc.</summary>
public sealed class OpenAiCompatibleLlmProvider : ILlmProvider
{
    public const string HttpClientName = "llm";
    private readonly IHttpClientFactory _httpFactory;
    private readonly ProviderEnvironment _env;

    public OpenAiCompatibleLlmProvider(IHttpClientFactory httpFactory, ProviderEnvironment env)
    {
        _httpFactory = httpFactory;
        _env = env;
    }

    public string Name => "openai";
    public bool IsDemo => false;
    public bool IsConfigured => !string.IsNullOrWhiteSpace(_env.OpenAiApiKey);
    public IReadOnlyList<string> MissingConfiguration => IsConfigured ? [] : ["OPENAI_API_KEY"];

    public async Task<LlmResponse> CompleteAsync(LlmRequest request, CancellationToken ct)
    {
        if (!IsConfigured) throw new ProviderNotConfiguredException(Name, MissingConfiguration);
        var client = _httpFactory.CreateClient(HttpClientName);
        var model = string.IsNullOrWhiteSpace(request.Model) || request.Model == "auto" ? _env.OpenAiModel : request.Model!;
        var payload = new Dictionary<string, object?>
        {
            ["model"] = model,
            ["messages"] = new object[]
            {
                new { role = "system", content = request.SystemPrompt },
                new { role = "user", content = request.UserPrompt }
            },
            ["temperature"] = request.Temperature,
            ["max_tokens"] = request.MaxTokens
        };
        if (request.JsonMode && _env.OpenAiJsonMode) payload["response_format"] = new { type = "json_object" };

        using var httpRequest = new HttpRequestMessage(HttpMethod.Post, $"{_env.OpenAiBaseUrl}/chat/completions");
        httpRequest.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _env.OpenAiApiKey);
        httpRequest.Content = HttpHelpers.JsonContent(payload);

        HttpResponseMessage response;
        try { response = await client.SendAsync(httpRequest, ct); }
        catch (HttpRequestException ex) { throw new ExternalServiceException($"openai: falha de rede — {ex.Message}", retryable: true, inner: ex); }
        catch (TaskCanceledException ex) when (!ct.IsCancellationRequested) { throw new ExternalServiceException("openai: tempo limite da requisição excedido.", retryable: true, inner: ex); }

        using (response)
        {
            var body = await HttpHelpers.ReadCheckedAsync(response, "openai", ct);
            try
            {
                using var doc = JsonDocument.Parse(body);
                var root = doc.RootElement;
                var text = root.GetProperty("choices")[0].GetProperty("message").GetProperty("content").GetString() ?? string.Empty;
                long tokensIn = 0, tokensOut = 0;
                if (root.TryGetProperty("usage", out var usage) && usage.ValueKind == JsonValueKind.Object)
                {
                    if (usage.TryGetProperty("prompt_tokens", out var pt)) tokensIn = pt.GetInt64();
                    if (usage.TryGetProperty("completion_tokens", out var ctk)) tokensOut = ctk.GetInt64();
                }
                var cost = Math.Round(tokensIn / 1_000_000m * _env.OpenAiPriceInputPer1M + tokensOut / 1_000_000m * _env.OpenAiPriceOutputPer1M, 6);
                return new LlmResponse { Text = text, Provider = Name, Model = model, TokensIn = tokensIn, TokensOut = tokensOut, CostUsd = cost };
            }
            catch (Exception ex) when (ex is not ExternalServiceException)
            {
                throw new ExternalServiceException($"openai: resposta inválida do modelo — {ex.Message}", retryable: true, inner: ex);
            }
        }
    }
}

/// <summary>LLM Anthropic (Messages API).</summary>
public sealed class AnthropicLlmProvider : ILlmProvider
{
    private readonly IHttpClientFactory _httpFactory;
    private readonly ProviderEnvironment _env;

    public AnthropicLlmProvider(IHttpClientFactory httpFactory, ProviderEnvironment env)
    {
        _httpFactory = httpFactory;
        _env = env;
    }

    public string Name => "anthropic";
    public bool IsDemo => false;
    public bool IsConfigured => !string.IsNullOrWhiteSpace(_env.AnthropicApiKey);
    public IReadOnlyList<string> MissingConfiguration => IsConfigured ? [] : ["ANTHROPIC_API_KEY"];

    public async Task<LlmResponse> CompleteAsync(LlmRequest request, CancellationToken ct)
    {
        if (!IsConfigured) throw new ProviderNotConfiguredException(Name, MissingConfiguration);
        var client = _httpFactory.CreateClient(OpenAiCompatibleLlmProvider.HttpClientName);
        var model = string.IsNullOrWhiteSpace(request.Model) || request.Model == "auto" ? _env.AnthropicModel : request.Model!;
        var payload = new Dictionary<string, object?>
        {
            ["model"] = model,
            ["max_tokens"] = request.MaxTokens,
            ["temperature"] = Math.Clamp(request.Temperature, 0, 1),
            ["system"] = request.SystemPrompt,
            ["messages"] = new object[] { new { role = "user", content = request.UserPrompt } }
        };
        using var httpRequest = new HttpRequestMessage(HttpMethod.Post, $"{_env.AnthropicBaseUrl}/v1/messages");
        httpRequest.Headers.Add("x-api-key", _env.AnthropicApiKey);
        httpRequest.Headers.Add("anthropic-version", "2023-06-01");
        httpRequest.Content = HttpHelpers.JsonContent(payload);

        HttpResponseMessage response;
        try { response = await client.SendAsync(httpRequest, ct); }
        catch (HttpRequestException ex) { throw new ExternalServiceException($"anthropic: falha de rede — {ex.Message}", retryable: true, inner: ex); }
        catch (TaskCanceledException ex) when (!ct.IsCancellationRequested) { throw new ExternalServiceException("anthropic: tempo limite da requisição excedido.", retryable: true, inner: ex); }

        using (response)
        {
            var body = await HttpHelpers.ReadCheckedAsync(response, "anthropic", ct);
            try
            {
                using var doc = JsonDocument.Parse(body);
                var root = doc.RootElement;
                var sb = new StringBuilder();
                foreach (var block in root.GetProperty("content").EnumerateArray())
                    if (block.TryGetProperty("type", out var t) && t.GetString() == "text" && block.TryGetProperty("text", out var tx))
                        sb.Append(tx.GetString());
                long tokensIn = 0, tokensOut = 0;
                if (root.TryGetProperty("usage", out var usage))
                {
                    if (usage.TryGetProperty("input_tokens", out var it)) tokensIn = it.GetInt64();
                    if (usage.TryGetProperty("output_tokens", out var ot)) tokensOut = ot.GetInt64();
                }
                var cost = Math.Round(tokensIn / 1_000_000m * _env.AnthropicPriceInputPer1M + tokensOut / 1_000_000m * _env.AnthropicPriceOutputPer1M, 6);
                return new LlmResponse { Text = sb.ToString(), Provider = Name, Model = model, TokensIn = tokensIn, TokensOut = tokensOut, CostUsd = cost };
            }
            catch (Exception ex) when (ex is not ExternalServiceException)
            {
                throw new ExternalServiceException($"anthropic: resposta inválida do modelo — {ex.Message}", retryable: true, inner: ex);
            }
        }
    }
}

/// <summary>LLM local via Ollama (sem custo de API).</summary>
public sealed class OllamaLlmProvider : ILlmProvider
{
    private static readonly HttpClient Probe = new() { Timeout = TimeSpan.FromSeconds(2) };
    private readonly IHttpClientFactory _httpFactory;
    private readonly ProviderEnvironment _env;

    public OllamaLlmProvider(IHttpClientFactory httpFactory, ProviderEnvironment env)
    {
        _httpFactory = httpFactory;
        _env = env;
    }

    public string Name => "ollama";
    public bool IsDemo => false;
    public bool IsConfigured
    {
        get
        {
            if (!_env.GetBool("OLLAMA_ENABLED", false)) return false;
            try
            {
                using var response = Probe.GetAsync($"{_env.OllamaBaseUrl}/api/tags").GetAwaiter().GetResult();
                return response.IsSuccessStatusCode;
            }
            catch { return false; }
        }
    }

    public IReadOnlyList<string> MissingConfiguration => IsConfigured ? [] : ["OLLAMA_ENABLED=true", $"Ollama acessível em {_env.OllamaBaseUrl}"];

    public async Task<LlmResponse> CompleteAsync(LlmRequest request, CancellationToken ct)
    {
        if (!IsConfigured) throw new ProviderNotConfiguredException(Name, MissingConfiguration);
        var client = _httpFactory.CreateClient(OpenAiCompatibleLlmProvider.HttpClientName);
        var model = string.IsNullOrWhiteSpace(request.Model) || request.Model == "auto" ? _env.OllamaModel : request.Model!;
        var payload = new Dictionary<string, object?>
        {
            ["model"] = model,
            ["stream"] = false,
            ["messages"] = new object[]
            {
                new { role = "system", content = request.SystemPrompt },
                new { role = "user", content = request.UserPrompt }
            },
            ["options"] = new { temperature = request.Temperature, num_predict = request.MaxTokens }
        };
        if (request.JsonMode) payload["format"] = "json";

        using var httpRequest = new HttpRequestMessage(HttpMethod.Post, $"{_env.OllamaBaseUrl}/api/chat");
        httpRequest.Content = HttpHelpers.JsonContent(payload);
        HttpResponseMessage response;
        try { response = await client.SendAsync(httpRequest, ct); }
        catch (HttpRequestException ex) { throw new ExternalServiceException($"ollama: falha de rede — {ex.Message}", retryable: true, inner: ex); }
        catch (TaskCanceledException ex) when (!ct.IsCancellationRequested) { throw new ExternalServiceException("ollama: tempo limite da requisição excedido.", retryable: true, inner: ex); }

        using (response)
        {
            var body = await HttpHelpers.ReadCheckedAsync(response, "ollama", ct);
            try
            {
                using var doc = JsonDocument.Parse(body);
                var root = doc.RootElement;
                var text = root.GetProperty("message").GetProperty("content").GetString() ?? string.Empty;
                long tokensIn = root.TryGetProperty("prompt_eval_count", out var pe) ? pe.GetInt64() : 0;
                long tokensOut = root.TryGetProperty("eval_count", out var ec) ? ec.GetInt64() : 0;
                return new LlmResponse { Text = text, Provider = Name, Model = model, TokensIn = tokensIn, TokensOut = tokensOut, CostUsd = 0m };
            }
            catch (Exception ex) when (ex is not ExternalServiceException)
            {
                throw new ExternalServiceException($"ollama: resposta inválida do modelo — {ex.Message}", retryable: true, inner: ex);
            }
        }
    }
}

/// <summary>LLM simulado (modo demonstração/testes). Nunca é escolhido automaticamente pelo roteador.</summary>
public sealed class DemoLlmProvider : ILlmProvider
{
    public string Name => "demo";
    public bool IsDemo => true;
    public bool IsConfigured => true;
    public IReadOnlyList<string> MissingConfiguration => [];

    public Task<LlmResponse> CompleteAsync(LlmRequest request, CancellationToken ct) =>
        Task.FromResult(new LlmResponse
        {
            Text = "{\"demo\":true,\"message\":\"Resposta simulada do provedor de LLM demo. O modo demonstração usa conteúdo determinístico próprio.\"}",
            Provider = Name,
            Model = "demo",
            CostUsd = 0m,
            IsDemo = true
        });
}

/// <summary>Roteador de LLM: escolhe o provedor pelo nome ou pelo primeiro configurado (auto). O provedor "demo" nunca entra no modo automático.</summary>
public sealed class LlmRouter : ILlmRouter
{
    private readonly IReadOnlyList<ILlmProvider> _providers;
    private readonly ProviderEnvironment _env;

    public LlmRouter(IEnumerable<ILlmProvider> providers, ProviderEnvironment env)
    {
        _providers = providers.ToList();
        _env = env;
    }

    public ILlmProvider Resolve(string? preferred)
    {
        var chosen = ResolveOptional(preferred);
        if (chosen is not null) return chosen;
        if (!string.IsNullOrWhiteSpace(preferred) && preferred != "auto")
        {
            var named = Find(preferred);
            if (named is not null) throw new ProviderNotConfiguredException(named.Name, named.MissingConfiguration);
            throw new ProviderNotConfiguredException(preferred, [$"provedor de LLM '{preferred}' não existe (use openai, anthropic, ollama, demo ou auto)"]);
        }
        var global = Find(_env.LlmProvider);
        if (global is not null) throw new ProviderNotConfiguredException(global.Name, global.MissingConfiguration);
        // "auto" sem nenhum provedor real configurado: NUNCA cair silenciosamente no provedor demo
        // em produção real. O provedor demo só é usado quando pedido explicitamente ou em produções IsDemo.
        var missing = new List<string>();
        foreach (var p in _providers.Where(p => !p.IsDemo))
            foreach (var item in p.MissingConfiguration)
                if (!missing.Contains(item)) missing.Add(item);
        throw new ProviderNotConfiguredException("LLM", missing);
    }

    public ILlmProvider? ResolveOptional(string? preferred)
    {
        if (!string.IsNullOrWhiteSpace(preferred) && preferred != "auto")
        {
            var named = Find(preferred);
            return named is not null && named.IsConfigured ? named : null;
        }
        var order = _env.LlmProvider != "auto" ? new[] { _env.LlmProvider } : new[] { "openai", "anthropic", "ollama" };
        foreach (var name in order)
        {
            var p = Find(name);
            if (p is not null && p.IsConfigured) return p;
        }
        return null;
    }

    public IReadOnlyList<ProviderStatus> GetStatuses() =>
        _providers.Select(p => new ProviderStatus("llm", p.Name, p.IsConfigured, p.MissingConfiguration, p.IsDemo)).ToList();

    private ILlmProvider? Find(string? name) => string.IsNullOrWhiteSpace(name) ? null : _providers.FirstOrDefault(p => p.Name.Equals(name.Trim(), StringComparison.OrdinalIgnoreCase));
}
