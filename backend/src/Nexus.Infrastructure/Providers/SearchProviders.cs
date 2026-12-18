using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.RegularExpressions;
using Nexus.Application.Abstractions;
using Nexus.Application.Common;
using Nexus.Domain;

namespace Nexus.Infrastructure.Providers;

/// <summary>Busca na Wikipédia (API oficial MediaWiki, gratuita e sem chave) com extratos introdutórios reais.</summary>
public sealed class WikipediaSearchProvider : ISearchProvider
{
    public const string HttpClientName = "search";
    private static readonly Regex HtmlTagRegex = new("<[^>]+>", RegexOptions.Compiled);
    private readonly IHttpClientFactory _httpFactory;
    private readonly ProviderEnvironment _env;

    public WikipediaSearchProvider(IHttpClientFactory httpFactory, ProviderEnvironment env)
    {
        _httpFactory = httpFactory;
        _env = env;
    }

    public string Name => "wikipedia";
    public bool IsDemo => false;
    public bool IsConfigured => true;
    public IReadOnlyList<string> MissingConfiguration => [];

    private string Lang => _env.WikipediaLanguage;

    public async Task<SearchResult> SearchAsync(string query, int maxResults, CancellationToken ct)
    {
        var client = _httpFactory.CreateClient(HttpClientName);
        client.DefaultRequestHeaders.UserAgent.ParseAdd("NEXUSContentFactory/1.0 (pesquisa documental; https://github.com/nexus)");
        var limit = Math.Clamp(maxResults, 1, 10);
        var url = $"https://{Lang}.wikipedia.org/w/api.php?action=query&generator=search&gsrsearch={Uri.EscapeDataString(query)}&gsrlimit={limit}&gsrnamespace=0&prop=extracts&exintro=1&explaintext=1&exlimit=max&format=json&formatversion=2&utf8=1";
        HttpResponseMessage response;
        try { response = await client.GetAsync(url, ct); }
        catch (HttpRequestException ex) { throw new ExternalServiceException($"wikipedia: falha de rede — {ex.Message}", retryable: true, inner: ex); }
        catch (TaskCanceledException ex) when (!ct.IsCancellationRequested) { throw new ExternalServiceException("wikipedia: tempo limite excedido.", retryable: true, inner: ex); }

        using (response)
        {
            if (!response.IsSuccessStatusCode)
                throw new ExternalServiceException($"wikipedia: HTTP {(int)response.StatusCode}", (int)response.StatusCode >= 500 || (int)response.StatusCode == 429, (int)response.StatusCode);
            var body = await response.Content.ReadAsStringAsync(ct);
            var hits = new List<SearchHit>();
            try
            {
                using var doc = JsonDocument.Parse(body);
                if (doc.RootElement.TryGetProperty("query", out var queryEl) && queryEl.TryGetProperty("pages", out var pages) && pages.ValueKind == JsonValueKind.Array)
                {
                    foreach (var page in pages.EnumerateArray().OrderBy(p => p.TryGetProperty("index", out var idx) ? idx.GetInt32() : 999))
                    {
                        var title = page.TryGetProperty("title", out var t) ? t.GetString() ?? string.Empty : string.Empty;
                        if (string.IsNullOrWhiteSpace(title)) continue;
                        var extract = page.TryGetProperty("extract", out var e) ? e.GetString() ?? string.Empty : string.Empty;
                        extract = Regex.Replace(extract, @"\s+", " ").Trim();
                        var pageUrl = $"https://{Lang}.wikipedia.org/wiki/{Uri.EscapeDataString(title.Replace(' ', '_'))}";
                        hits.Add(new SearchHit(title, pageUrl, TextAnalysis.Truncate(extract, 400), $"Wikipédia ({Lang.ToUpperInvariant()})", null));
                    }
                }
            }
            catch (JsonException ex)
            {
                throw new ExternalServiceException($"wikipedia: resposta inválida — {ex.Message}", retryable: true, inner: ex);
            }
            return new SearchResult(Name, hits.Take(limit).ToList());
        }
    }

    /// <summary>Lê o texto introdutório completo de um artigo da Wikipédia (usado para enriquecer a pesquisa).</summary>
    public async Task<string?> ReadArticleAsync(string url, CancellationToken ct)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || !uri.Host.EndsWith("wikipedia.org", StringComparison.OrdinalIgnoreCase)) return null;
        var marker = "/wiki/";
        var idx = uri.AbsolutePath.IndexOf(marker, StringComparison.Ordinal);
        if (idx < 0) return null;
        var title = Uri.UnescapeDataString(uri.AbsolutePath[(idx + marker.Length)..]).Replace('_', ' ');
        var client = _httpFactory.CreateClient(HttpClientName);
        client.DefaultRequestHeaders.UserAgent.ParseAdd("NEXUSContentFactory/1.0 (pesquisa documental)");
        var lang = uri.Host.Split('.')[0];
        var api = $"https://{lang}.wikipedia.org/w/api.php?action=query&prop=extracts&explaintext=1&exchars=2400&redirects=1&titles={Uri.EscapeDataString(title)}&format=json&formatversion=2&utf8=1";
        using var response = await client.GetAsync(api, ct);
        if (!response.IsSuccessStatusCode) return null;
        var body = await response.Content.ReadAsStringAsync(ct);
        try
        {
            using var doc = JsonDocument.Parse(body);
            var page = doc.RootElement.GetProperty("query").GetProperty("pages")[0];
            return page.TryGetProperty("extract", out var ex) ? ex.GetString() : null;
        }
        catch { return null; }
    }
}

public sealed class WikipediaSourceContentReader : ISourceContentReader
{
    private readonly WikipediaSearchProvider _wikipedia;
    private readonly IHttpClientFactory _httpFactory;
    private readonly ProviderEnvironment _env;

    public WikipediaSourceContentReader(WikipediaSearchProvider wikipedia, IHttpClientFactory httpFactory, ProviderEnvironment env)
    {
        _wikipedia = wikipedia;
        _httpFactory = httpFactory;
        _env = env;
    }

    public async Task<string?> ReadAsync(string url, CancellationToken ct)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)) return null;
        if (uri.Host.EndsWith("wikipedia.org", StringComparison.OrdinalIgnoreCase))
        {
            // Usa a Wikipédia do idioma configurado no NEXUS; artigos de outro idioma são consultados no próprio idioma do link.
            return await _wikipedia.ReadArticleAsync(url, ct);
        }
        return null;
    }
}

/// <summary>Busca Tavily (API oficial para LLMs).</summary>
public sealed class TavilySearchProvider : ISearchProvider
{
    private readonly IHttpClientFactory _httpFactory;
    private readonly ProviderEnvironment _env;

    public TavilySearchProvider(IHttpClientFactory httpFactory, ProviderEnvironment env)
    {
        _httpFactory = httpFactory;
        _env = env;
    }

    public string Name => "tavily";
    public bool IsDemo => false;
    public bool IsConfigured => !string.IsNullOrWhiteSpace(_env.TavilyApiKey);
    public IReadOnlyList<string> MissingConfiguration => IsConfigured ? [] : ["TAVILY_API_KEY"];

    public async Task<SearchResult> SearchAsync(string query, int maxResults, CancellationToken ct)
    {
        if (!IsConfigured) throw new ProviderNotConfiguredException("Tavily", MissingConfiguration);
        var client = _httpFactory.CreateClient(WikipediaSearchProvider.HttpClientName);
        using var request = new HttpRequestMessage(HttpMethod.Post, $"{_env.TavilyBaseUrl}/search");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _env.TavilyApiKey);
        request.Content = HttpHelpers.JsonContent(new { query, max_results = Math.Clamp(maxResults, 1, 10), search_depth = "basic", include_answer = false });
        HttpResponseMessage response;
        try { response = await client.SendAsync(request, ct); }
        catch (HttpRequestException ex) { throw new ExternalServiceException($"tavily: falha de rede — {ex.Message}", retryable: true, inner: ex); }
        catch (TaskCanceledException ex) when (!ct.IsCancellationRequested) { throw new ExternalServiceException("tavily: tempo limite excedido.", retryable: true, inner: ex); }

        using (response)
        {
            if (!response.IsSuccessStatusCode)
            {
                var err = await response.Content.ReadAsStringAsync(ct);
                var retryable = (int)response.StatusCode >= 500 || (int)response.StatusCode == 429;
                throw new ExternalServiceException($"tavily: HTTP {(int)response.StatusCode} — {TextAnalysis.Truncate(err, 300)}", retryable, (int)response.StatusCode);
            }
            var body = await response.Content.ReadAsStringAsync(ct);
            var hits = new List<SearchHit>();
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.TryGetProperty("results", out var results))
            {
                foreach (var r in results.EnumerateArray())
                {
                    var url = r.TryGetProperty("url", out var u) ? u.GetString() ?? string.Empty : string.Empty;
                    var title = r.TryGetProperty("title", out var t) ? t.GetString() ?? string.Empty : string.Empty;
                    var content = r.TryGetProperty("content", out var c) ? c.GetString() ?? string.Empty : string.Empty;
                    DateTime? published = null;
                    if (r.TryGetProperty("published_date", out var pd) && DateTime.TryParse(pd.GetString(), out var parsed)) published = parsed.ToUniversalTime();
                    hits.Add(new SearchHit(title, url, content, HostOf(url), published));
                }
            }
            return new SearchResult(Name, hits);
        }
    }

    internal static string HostOf(string url) => Uri.TryCreate(url, UriKind.Absolute, out var uri) ? uri.Host : string.Empty;
}

/// <summary>Busca Brave Search (API oficial).</summary>
public sealed class BraveSearchProvider : ISearchProvider
{
    private readonly IHttpClientFactory _httpFactory;
    private readonly ProviderEnvironment _env;

    public BraveSearchProvider(IHttpClientFactory httpFactory, ProviderEnvironment env)
    {
        _httpFactory = httpFactory;
        _env = env;
    }

    public string Name => "brave";
    public bool IsDemo => false;
    public bool IsConfigured => !string.IsNullOrWhiteSpace(_env.BraveApiKey);
    public IReadOnlyList<string> MissingConfiguration => IsConfigured ? [] : ["BRAVE_SEARCH_API_KEY"];

    public async Task<SearchResult> SearchAsync(string query, int maxResults, CancellationToken ct)
    {
        if (!IsConfigured) throw new ProviderNotConfiguredException("Brave Search", MissingConfiguration);
        var client = _httpFactory.CreateClient(WikipediaSearchProvider.HttpClientName);
        using var request = new HttpRequestMessage(HttpMethod.Get, $"{_env.BraveBaseUrl}/res/v1/web/search?q={Uri.EscapeDataString(query)}&count={Math.Clamp(maxResults, 1, 10)}");
        request.Headers.Add("X-Subscription-Token", _env.BraveApiKey);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        HttpResponseMessage response;
        try { response = await client.SendAsync(request, ct); }
        catch (HttpRequestException ex) { throw new ExternalServiceException($"brave: falha de rede — {ex.Message}", retryable: true, inner: ex); }
        catch (TaskCanceledException ex) when (!ct.IsCancellationRequested) { throw new ExternalServiceException("brave: tempo limite excedido.", retryable: true, inner: ex); }

        using (response)
        {
            if (!response.IsSuccessStatusCode)
            {
                var err = await response.Content.ReadAsStringAsync(ct);
                var retryable = (int)response.StatusCode >= 500 || (int)response.StatusCode == 429;
                throw new ExternalServiceException($"brave: HTTP {(int)response.StatusCode} — {TextAnalysis.Truncate(err, 300)}", retryable, (int)response.StatusCode);
            }
            var body = await response.Content.ReadAsStringAsync(ct);
            var hits = new List<SearchHit>();
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.TryGetProperty("web", out var web) && web.TryGetProperty("results", out var results))
            {
                foreach (var r in results.EnumerateArray())
                {
                    var url = r.TryGetProperty("url", out var u) ? u.GetString() ?? string.Empty : string.Empty;
                    var title = r.TryGetProperty("title", out var t) ? t.GetString() ?? string.Empty : string.Empty;
                    var desc = r.TryGetProperty("description", out var d) ? d.GetString() ?? string.Empty : string.Empty;
                    DateTime? published = null;
                    if (r.TryGetProperty("age", out var age) && DateTime.TryParse(age.GetString(), out var parsed)) published = parsed.ToUniversalTime();
                    hits.Add(new SearchHit(title, url, Regex.Replace(desc, "<[^>]+>", string.Empty), TavilySearchProvider.HostOf(url), published));
                }
            }
            return new SearchResult(Name, hits);
        }
    }
}

/// <summary>Busca simulada (modo demonstração): nunca é usada em produções reais.</summary>
public sealed class DemoSearchProvider : ISearchProvider
{
    public string Name => "demo";
    public bool IsDemo => true;
    public bool IsConfigured => true;
    public IReadOnlyList<string> MissingConfiguration => [];

    public Task<SearchResult> SearchAsync(string query, int maxResults, CancellationToken ct) =>
        Task.FromResult(new SearchResult(Name,
        [
            new SearchHit("[DEMO] Fonte simulada", "https://demo.nexus.local/fonte-1", "Conteúdo fictício do modo demonstração.", "Acervo Demonstrativo NEXUS", null)
        ]));
}

public sealed class SearchRouter : ISearchRouter
{
    private readonly IReadOnlyList<ISearchProvider> _providers;
    private readonly ProviderEnvironment _env;

    public SearchRouter(IEnumerable<ISearchProvider> providers, ProviderEnvironment env)
    {
        _providers = providers.ToList();
        _env = env;
    }

    public ISearchProvider Resolve(string? preferred)
    {
        if (!string.IsNullOrWhiteSpace(preferred) && preferred != "auto")
        {
            var named = Find(preferred) ?? throw new ProviderNotConfiguredException(preferred, [$"provedor de busca '{preferred}' não existe (use wikipedia, tavily, brave ou auto)"]);
            if (!named.IsConfigured) throw new ProviderNotConfiguredException($"Busca {named.Name}", named.MissingConfiguration);
            return named;
        }
        var global = _env.SearchProvider;
        var order = global != "auto" ? new[] { global } : new[] { "tavily", "brave", "wikipedia" };
        foreach (var name in order)
        {
            var p = Find(name);
            if (p is not null && p.IsConfigured) return p;
        }
        throw new ProviderNotConfiguredException("busca na web", ["TAVILY_API_KEY ou BRAVE_SEARCH_API_KEY (ou use wikipedia)"]);
    }

    public IReadOnlyList<ProviderStatus> GetStatuses() =>
        _providers.Select(p => new ProviderStatus("search", p.Name, p.IsConfigured, p.MissingConfiguration, p.IsDemo)).ToList();

    private ISearchProvider? Find(string name) => _providers.FirstOrDefault(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
}
