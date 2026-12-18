using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Nexus.Application.Abstractions;
using Nexus.Application.Common;
using Nexus.Domain;
using Nexus.Infrastructure.Providers;

namespace Nexus.Infrastructure.Publishing;

internal static class PublisherHttp
{
    public static async Task<string> SendAsync(HttpClient client, HttpRequestMessage request, string provider, CancellationToken ct)
    {
        HttpResponseMessage response;
        try { response = await client.SendAsync(request, ct); }
        catch (HttpRequestException ex) { throw new ExternalServiceException($"{provider}: falha de rede — {ex.Message}", retryable: true, inner: ex); }
        catch (TaskCanceledException ex) when (!ct.IsCancellationRequested) { throw new ExternalServiceException($"{provider}: tempo limite excedido.", retryable: true, inner: ex); }
        using (response)
        {
            var body = await response.Content.ReadAsStringAsync(ct);
            if (response.IsSuccessStatusCode) return body;
            var retryable = (int)response.StatusCode >= 500 || response.StatusCode == HttpStatusCode.TooManyRequests || response.StatusCode == HttpStatusCode.RequestTimeout;
            throw new ExternalServiceException($"{provider}: HTTP {(int)response.StatusCode} — {TextAnalysis.Truncate(body, 400)}", retryable, (int)response.StatusCode);
        }
    }
}

/// <summary>Adaptador SIMULADO (modo demonstração): não faz chamadas externas e marca tudo como simulado.</summary>
public sealed class DemoPublisher : IPublisher
{
    public string Name => "demo";
    public Platform Platform { get; }
    public bool IsConfigured => true;
    public IReadOnlyList<string> MissingConfiguration => [];
    public string RedirectUri => string.Empty;

    public DemoPublisher(Platform platform) => Platform = platform;

    public string BuildAuthorizationUrl(string state, string redirectUri, string? codeVerifier) => "#demo-simulado";

    public Task<OAuthTokens> ExchangeCodeAsync(string code, string redirectUri, string? codeVerifier, CancellationToken ct) =>
        throw new NotSupportedException("Publicação simulada não realiza OAuth real.");

    public Task<OAuthTokens?> RefreshAsync(string refreshToken, CancellationToken ct) => Task.FromResult<OAuthTokens?>(null);

    public Task<PublishResult> PublishAsync(PublishRequest request, CancellationToken ct)
    {
        var slug = request.PublicationId.ToString("N")[..10];
        var id = $"demo-{Platform.ToString().ToLowerInvariant()}-{slug}";
        var url = Platform switch
        {
            Platform.YouTubeShorts => $"https://demo.nexus.local/youtube-shorts/{slug}",
            Platform.InstagramReels => $"https://demo.nexus.local/instagram-reels/{slug}",
            _ => $"https://demo.nexus.local/tiktok/{slug}"
        };
        return Task.FromResult(PublishResult.Ok(id, url, "{\"simulated\":true,\"note\":\"Publicação simulada do modo demonstração. Nada foi enviado a plataformas reais.\"}", 200));
    }

    public Task<MetricsResult> GetMetricsAsync(string externalId, string accessToken, CancellationToken ct) =>
        Task.FromResult(new MetricsResult { Success = false, Error = "Publicações de demonstração não possuem métricas reais." });
}

/// <summary>
/// YouTube Shorts pelos Dados Oficiais da API do YouTube (Data API v3): upload OAuth 2.0, metadados e estatísticas.
/// Requer projeto no Google Cloud com a YouTube Data API v3 ativada e tela de consentimento OAuth aprovada.
/// </summary>
public sealed class YouTubePublisher : IPublisher
{
    private readonly IHttpClientFactory _httpFactory;
    private readonly ProviderEnvironment _env;

    public YouTubePublisher(IHttpClientFactory httpFactory, ProviderEnvironment env)
    {
        _httpFactory = httpFactory;
        _env = env;
    }

    public string Name => "youtube";
    public Platform Platform => Platform.YouTubeShorts;
    public bool IsConfigured => !string.IsNullOrWhiteSpace(_env.YouTubeClientId) && !string.IsNullOrWhiteSpace(_env.YouTubeClientSecret);
    public IReadOnlyList<string> MissingConfiguration => IsConfigured ? [] : ["YOUTUBE_CLIENT_ID", "YOUTUBE_CLIENT_SECRET"];
    public string RedirectUri => _env.Get("YOUTUBE_REDIRECT_URI") ?? $"{ApiBase}/api/accounts/oauth/youtube/callback";
    private string ApiBase => _env.PublicApiBaseUrl ?? "http://localhost:5080";

    public string BuildAuthorizationUrl(string state, string redirectUri, string? codeVerifier)
    {
        var q = $"client_id={Uri.EscapeDataString(_env.YouTubeClientId ?? "")}&redirect_uri={Uri.EscapeDataString(redirectUri)}&response_type=code&scope={Uri.EscapeDataString("https://www.googleapis.com/auth/youtube.upload https://www.googleapis.com/auth/youtube.readonly")}&access_type=offline&prompt=consent&include_granted_scopes=true&state={Uri.EscapeDataString(state)}";
        return $"https://accounts.google.com/o/oauth2/v2/auth?{q}";
    }

    public async Task<OAuthTokens> ExchangeCodeAsync(string code, string redirectUri, string? codeVerifier, CancellationToken ct)
    {
        var client = _httpFactory.CreateClient("oauth");
        using var request = new HttpRequestMessage(HttpMethod.Post, "https://oauth2.googleapis.com/token")
        {
            Content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["code"] = code,
                ["client_id"] = _env.YouTubeClientId ?? "",
                ["client_secret"] = _env.YouTubeClientSecret ?? "",
                ["redirect_uri"] = redirectUri,
                ["grant_type"] = "authorization_code"
            })
        };
        var body = await PublisherHttp.SendAsync(client, request, "YouTube OAuth", ct);
        var tokens = ParseTokenResponse(body);
        var displayName = await TryGetChannelTitleAsync(tokens.AccessToken, ct);
        return tokens with { DisplayName = displayName };
    }

    public async Task<OAuthTokens?> RefreshAsync(string refreshToken, CancellationToken ct)
    {
        var client = _httpFactory.CreateClient("oauth");
        using var request = new HttpRequestMessage(HttpMethod.Post, "https://oauth2.googleapis.com/token")
        {
            Content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["refresh_token"] = refreshToken,
                ["client_id"] = _env.YouTubeClientId ?? "",
                ["client_secret"] = _env.YouTubeClientSecret ?? "",
                ["grant_type"] = "refresh_token"
            })
        };
        var body = await PublisherHttp.SendAsync(client, request, "YouTube OAuth", ct);
        var tokens = ParseTokenResponse(body);
        return tokens with { RefreshToken = string.IsNullOrWhiteSpace(tokens.RefreshToken) ? refreshToken : tokens.RefreshToken };
    }

    private static OAuthTokens ParseTokenResponse(string body)
    {
        using var doc = JsonDocument.Parse(body);
        var root = doc.RootElement;
        var expiresIn = root.TryGetProperty("expires_in", out var ei) ? ei.GetInt64() : 3600;
        return new OAuthTokens
        {
            AccessToken = root.TryGetProperty("access_token", out var at) ? at.GetString() ?? string.Empty : string.Empty,
            RefreshToken = root.TryGetProperty("refresh_token", out var rt) ? rt.GetString() : null,
            ExpiresAt = DateTime.UtcNow.AddSeconds(expiresIn - 60),
            Scopes = root.TryGetProperty("scope", out var sc) ? sc.GetString() : null
        };
    }

    private async Task<string?> TryGetChannelTitleAsync(string accessToken, CancellationToken ct)
    {
        try
        {
            var client = _httpFactory.CreateClient("publish");
            using var request = new HttpRequestMessage(HttpMethod.Get, "https://www.googleapis.com/youtube/v3/channels?part=snippet&mine=true");
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
            var body = await PublisherHttp.SendAsync(client, request, "YouTube", ct);
            using var doc = JsonDocument.Parse(body);
            return doc.RootElement.GetProperty("items")[0].GetProperty("snippet").GetProperty("title").GetString();
        }
        catch { return null; }
    }

    public async Task<PublishResult> PublishAsync(PublishRequest request, CancellationToken ct)
    {
        if (!IsConfigured) return PublishResult.Fail($"YouTube não configurado: {string.Join(", ", MissingConfiguration)}", retryable: false);
        if (!File.Exists(request.VideoAbsolutePath)) return PublishResult.Fail("Arquivo de vídeo não encontrado.", retryable: false);

        var privacy = _env.GetOrDefault("YOUTUBE_PRIVACY_STATUS", "private");
        var title = TextAnalysis.Truncate(string.IsNullOrWhiteSpace(request.Title) ? "NEXUS Short" : request.Title, 95);
        if (!title.Contains("#Shorts", StringComparison.OrdinalIgnoreCase)) title += " #Shorts";
        var metadata = JsonSerializer.Serialize(new
        {
            snippet = new { title, description = request.Description, categoryId = _env.GetOrDefault("YOUTUBE_CATEGORY_ID", "24"), defaultLanguage = "pt-BR" },
            status = new { privacyStatus = privacy, selfDeclaredMadeForKids = false }
        });
        var videoBytes = await File.ReadAllBytesAsync(request.VideoAbsolutePath, ct);
        var boundary = "nexus" + Guid.NewGuid().ToString("N");
        using var content = new MultipartContent("related", boundary);
        var metaPart = new StringContent(metadata, Encoding.UTF8, "application/json");
        metaPart.Headers.ContentType = new MediaTypeHeaderValue("application/json") { CharSet = "utf-8" };
        content.Add(metaPart);
        var videoPart = new ByteArrayContent(videoBytes);
        videoPart.Headers.ContentType = new MediaTypeHeaderValue("video/mp4");
        content.Add(videoPart);

        var client = _httpFactory.CreateClient("publish");
        using var httpRequest = new HttpRequestMessage(HttpMethod.Post, "https://www.googleapis.com/upload/youtube/v3/videos?uploadType=multipart&part=snippet,status");
        httpRequest.Headers.Authorization = new AuthenticationHeaderValue("Bearer", request.AccessToken);
        httpRequest.Content = content;
        try
        {
            var body = await PublisherHttp.SendAsync(client, httpRequest, "YouTube", ct);
            using var doc = JsonDocument.Parse(body);
            var id = doc.RootElement.GetProperty("id").GetString() ?? string.Empty;
            return PublishResult.Ok(id, $"https://www.youtube.com/shorts/{id}", TextAnalysis.Truncate(body, 800), 200);
        }
        catch (ExternalServiceException ex)
        {
            return PublishResult.Fail(ex.Message, ex.Retryable && ex.HttpStatus != 401 && ex.HttpStatus != 403, ex.HttpStatus);
        }
    }

    public async Task<MetricsResult> GetMetricsAsync(string externalId, string accessToken, CancellationToken ct)
    {
        try
        {
            var client = _httpFactory.CreateClient("publish");
            using var request = new HttpRequestMessage(HttpMethod.Get, $"https://www.googleapis.com/youtube/v3/videos?part=statistics&id={Uri.EscapeDataString(externalId)}");
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
            var body = await PublisherHttp.SendAsync(client, request, "YouTube", ct);
            using var doc = JsonDocument.Parse(body);
            var items = doc.RootElement.GetProperty("items");
            if (items.GetArrayLength() == 0) return new MetricsResult { Success = false, Error = "Vídeo não encontrado no YouTube." };
            var s = items[0].GetProperty("statistics");
            long Get(string name) => s.TryGetProperty(name, out var el) && long.TryParse(el.GetString(), out var v) ? v : 0;
            return new MetricsResult
            {
                Success = true,
                Views = Get("viewCount"),
                Likes = Get("likeCount"),
                Comments = Get("commentCount"),
                Shares = 0,
                RawJson = s.GetRawText()
            };
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return new MetricsResult { Success = false, Error = ex.Message };
        }
    }
}

/// <summary>
/// Instagram Reels pela API oficial do Instagram (Instagram API com Login do Instagram / Graph API).
/// Requer app Meta aprovado, conta profissional e URL pública HTTPS do vídeo (PUBLIC_VIDEO_URL_TEMPLATE).
/// </summary>
public sealed class InstagramPublisher : IPublisher
{
    private readonly IHttpClientFactory _httpFactory;
    private readonly ProviderEnvironment _env;

    public InstagramPublisher(IHttpClientFactory httpFactory, ProviderEnvironment env)
    {
        _httpFactory = httpFactory;
        _env = env;
    }

    public string Name => "instagram";
    public Platform Platform => Platform.InstagramReels;
    public bool IsConfigured => !string.IsNullOrWhiteSpace(_env.InstagramAppId) && !string.IsNullOrWhiteSpace(_env.InstagramAppSecret);
    public IReadOnlyList<string> MissingConfiguration => IsConfigured ? [] : ["INSTAGRAM_APP_ID", "INSTAGRAM_APP_SECRET"];
    public string RedirectUri => _env.InstagramRedirectUri ?? $"{_env.PublicApiBaseUrl ?? "http://localhost:5080"}/api/accounts/oauth/instagram/callback";
    private string GraphBase => $"https://graph.instagram.com/{_env.GetOrDefault("INSTAGRAM_GRAPH_VERSION", "v23.0")}";

    public string BuildAuthorizationUrl(string state, string redirectUri, string? codeVerifier)
    {
        var q = $"client_id={Uri.EscapeDataString(_env.InstagramAppId ?? "")}&redirect_uri={Uri.EscapeDataString(redirectUri)}&response_type=code&scope={Uri.EscapeDataString("instagram_business_basic,instagram_business_content_publish,instagram_business_manage_insights")}&state={Uri.EscapeDataString(state)}";
        return $"https://www.instagram.com/oauth/authorize?{q}";
    }

    public async Task<OAuthTokens> ExchangeCodeAsync(string code, string redirectUri, string? codeVerifier, CancellationToken ct)
    {
        var client = _httpFactory.CreateClient("oauth");
        using var request = new HttpRequestMessage(HttpMethod.Post, "https://api.instagram.com/oauth/access_token")
        {
            Content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["client_id"] = _env.InstagramAppId ?? "",
                ["client_secret"] = _env.InstagramAppSecret ?? "",
                ["grant_type"] = "authorization_code",
                ["redirect_uri"] = redirectUri,
                ["code"] = code
            })
        };
        var body = await PublisherHttp.SendAsync(client, request, "Instagram OAuth", ct);
        using var doc = JsonDocument.Parse(body);
        var root = doc.RootElement;
        var accessToken = root.GetProperty("access_token").GetString() ?? string.Empty;
        var userId = root.TryGetProperty("user_id", out var uid) ? uid.GetString() ?? uid.ToString() : null;
        long expiresIn = root.TryGetProperty("expires_in", out var ei) ? ei.GetInt64() : 3600;
        string? username = null;

        // Troca por token de longa duração (60 dias) quando disponível.
        try
        {
            using var longReq = new HttpRequestMessage(HttpMethod.Get, $"https://graph.instagram.com/access_token?grant_type=ig_exchange_token&client_secret={Uri.EscapeDataString(_env.InstagramAppSecret ?? "")}&access_token={Uri.EscapeDataString(accessToken)}");
            var longBody = await PublisherHttp.SendAsync(client, longReq, "Instagram OAuth", ct);
            using var longDoc = JsonDocument.Parse(longBody);
            if (longDoc.RootElement.TryGetProperty("access_token", out var lat) && lat.GetString() is { Length: > 0 } latValue)
            {
                accessToken = latValue;
                if (longDoc.RootElement.TryGetProperty("expires_in", out var lei)) expiresIn = lei.GetInt64();
            }
        }
        catch { /* mantém o token de curta duração */ }

        if (!string.IsNullOrWhiteSpace(userId))
        {
            try
            {
                using var meReq = new HttpRequestMessage(HttpMethod.Get, $"{GraphBase}/{userId}?fields=username&access_token={Uri.EscapeDataString(accessToken)}");
                var meBody = await PublisherHttp.SendAsync(client, meReq, "Instagram", ct);
                using var meDoc = JsonDocument.Parse(meBody);
                if (meDoc.RootElement.TryGetProperty("username", out var un)) username = un.GetString();
            }
            catch { /* opcional */ }
        }

        return new OAuthTokens
        {
            AccessToken = accessToken,
            ExpiresAt = DateTime.UtcNow.AddSeconds(Math.Max(300, expiresIn - 120)),
            ExternalAccountId = userId,
            DisplayName = username ?? userId
        };
    }

    public Task<OAuthTokens?> RefreshAsync(string refreshToken, CancellationToken ct) => Task.FromResult<OAuthTokens?>(null);

    public async Task<PublishResult> PublishAsync(PublishRequest request, CancellationToken ct)
    {
        if (!IsConfigured) return PublishResult.Fail($"Instagram não configurado: {string.Join(", ", MissingConfiguration)}", retryable: false);
        if (string.IsNullOrWhiteSpace(request.ExternalAccountId)) return PublishResult.Fail("Conta do Instagram sem identificador de usuário (IG User ID).", retryable: false);
        if (string.IsNullOrWhiteSpace(request.PublicVideoUrl))
            return PublishResult.Fail("O Instagram exige uma URL pública HTTPS do vídeo. Configure PUBLIC_VIDEO_URL_TEMPLATE (ex.: https://cdn.seudominio.com/nexus/{videoFile}) apontando para o armazenamento público.", retryable: false);

        var client = _httpFactory.CreateClient("publish");
        try
        {
            var caption = TextAnalysis.Truncate(request.Description, 2100);
            using var createReq = new HttpRequestMessage(HttpMethod.Post, $"{GraphBase}/{request.ExternalAccountId}/media")
            {
                Content = new FormUrlEncodedContent(new Dictionary<string, string>
                {
                    ["media_type"] = "REELS",
                    ["video_url"] = request.PublicVideoUrl,
                    ["caption"] = caption,
                    ["share_to_feed"] = "true",
                    ["access_token"] = request.AccessToken
                })
            };
            var createBody = await PublisherHttp.SendAsync(client, createReq, "Instagram", ct);
            using var createDoc = JsonDocument.Parse(createBody);
            var containerId = createDoc.RootElement.GetProperty("id").GetString() ?? string.Empty;

            // Aguarda o processamento do contêiner (até ~3 minutos).
            var finished = false;
            for (var i = 0; i < 36; i++)
            {
                await Task.Delay(TimeSpan.FromSeconds(5), ct);
                using var statusReq = new HttpRequestMessage(HttpMethod.Get, $"{GraphBase}/{containerId}?fields=status_code,status&access_token={Uri.EscapeDataString(request.AccessToken)}");
                var statusBody = await PublisherHttp.SendAsync(client, statusReq, "Instagram", ct);
                using var statusDoc = JsonDocument.Parse(statusBody);
                var code = statusDoc.RootElement.TryGetProperty("status_code", out var sc) ? sc.GetString() : null;
                if (string.Equals(code, "FINISHED", StringComparison.OrdinalIgnoreCase)) { finished = true; break; }
                if (string.Equals(code, "ERROR", StringComparison.OrdinalIgnoreCase) || string.Equals(code, "EXPIRED", StringComparison.OrdinalIgnoreCase))
                    return PublishResult.Fail($"Instagram rejeitou o processamento do vídeo: {statusBody}", retryable: false, summary: TextAnalysis.Truncate(statusBody, 800));
            }
            if (!finished) return PublishResult.Fail("Tempo esgotado aguardando o processamento do Reel no Instagram.", retryable: true);

            using var publishReq = new HttpRequestMessage(HttpMethod.Post, $"{GraphBase}/{request.ExternalAccountId}/media_publish")
            {
                Content = new FormUrlEncodedContent(new Dictionary<string, string> { ["creation_id"] = containerId, ["access_token"] = request.AccessToken })
            };
            var publishBody = await PublisherHttp.SendAsync(client, publishReq, "Instagram", ct);
            using var publishDoc = JsonDocument.Parse(publishBody);
            var mediaId = publishDoc.RootElement.GetProperty("id").GetString() ?? string.Empty;
            var permalink = $"https://www.instagram.com/reel/{mediaId}";
            try
            {
                using var linkReq = new HttpRequestMessage(HttpMethod.Get, $"{GraphBase}/{mediaId}?fields=permalink&access_token={Uri.EscapeDataString(request.AccessToken)}");
                var linkBody = await PublisherHttp.SendAsync(client, linkReq, "Instagram", ct);
                using var linkDoc = JsonDocument.Parse(linkBody);
                if (linkDoc.RootElement.TryGetProperty("permalink", out var pl) && pl.GetString() is { Length: > 0 } plv) permalink = plv;
            }
            catch { /* usa URL padrão */ }
            return PublishResult.Ok(mediaId, permalink, TextAnalysis.Truncate(publishBody, 800), 200);
        }
        catch (ExternalServiceException ex)
        {
            return PublishResult.Fail(ex.Message, ex.Retryable && ex.HttpStatus != 401 && ex.HttpStatus != 403, ex.HttpStatus);
        }
    }

    public async Task<MetricsResult> GetMetricsAsync(string externalId, string accessToken, CancellationToken ct)
    {
        try
        {
            var client = _httpFactory.CreateClient("publish");
            using var req = new HttpRequestMessage(HttpMethod.Get, $"{GraphBase}/{externalId}?fields=like_count,comments_count&access_token={Uri.EscapeDataString(accessToken)}");
            var body = await PublisherHttp.SendAsync(client, req, "Instagram", ct);
            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;
            long likes = root.TryGetProperty("like_count", out var lc) ? lc.GetInt64() : 0;
            long comments = root.TryGetProperty("comments_count", out var cc) ? cc.GetInt64() : 0;
            long views = 0, shares = 0; long? saves = null;
            try
            {
                using var insReq = new HttpRequestMessage(HttpMethod.Get, $"{GraphBase}/{externalId}/insights?metric=views,shares,saved&access_token={Uri.EscapeDataString(accessToken)}");
                var insBody = await PublisherHttp.SendAsync(client, insReq, "Instagram", ct);
                using var insDoc = JsonDocument.Parse(insBody);
                foreach (var item in insDoc.RootElement.GetProperty("data").EnumerateArray())
                {
                    var name = item.GetProperty("name").GetString();
                    var value = item.GetProperty("values")[0].GetProperty("value").GetInt64();
                    if (name == "views") views = value;
                    else if (name == "shares") shares = value;
                    else if (name == "saved") saves = value;
                }
            }
            catch { /* métricas de insights exigem permissão adicional */ }
            return new MetricsResult { Success = true, Views = views, Likes = likes, Comments = comments, Shares = shares, Saves = saves, RawJson = TextAnalysis.Truncate(body, 2000) };
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return new MetricsResult { Success = false, Error = ex.Message };
        }
    }
}

/// <summary>
/// TikTok pela Content Posting API oficial (upload direto FILE_UPLOAD + consulta de criador).
/// Requer app auditado/aprovado no TikTok for Developers e domínio de redirecionamento verificado.
/// </summary>
public sealed class TikTokPublisher : IPublisher
{
    private readonly IHttpClientFactory _httpFactory;
    private readonly ProviderEnvironment _env;

    public TikTokPublisher(IHttpClientFactory httpFactory, ProviderEnvironment env)
    {
        _httpFactory = httpFactory;
        _env = env;
    }

    public string Name => "tiktok";
    public Platform Platform => Platform.TikTok;
    public bool IsConfigured => !string.IsNullOrWhiteSpace(_env.TikTokClientKey) && !string.IsNullOrWhiteSpace(_env.TikTokClientSecret);
    public IReadOnlyList<string> MissingConfiguration => IsConfigured ? [] : ["TIKTOK_CLIENT_KEY", "TIKTOK_CLIENT_SECRET"];
    public string RedirectUri => _env.TikTokRedirectUri ?? $"{_env.PublicApiBaseUrl ?? "http://localhost:5080"}/api/accounts/oauth/tiktok/callback";

    public string BuildAuthorizationUrl(string state, string redirectUri, string? codeVerifier)
    {
        var q = $"client_key={Uri.EscapeDataString(_env.TikTokClientKey ?? "")}&scope={Uri.EscapeDataString("user.info.basic,video.publish,video.upload")}&response_type=code&redirect_uri={Uri.EscapeDataString(redirectUri)}&state={Uri.EscapeDataString(state)}";
        if (!string.IsNullOrWhiteSpace(codeVerifier))
        {
            var challenge = Convert.ToBase64String(System.Security.Cryptography.SHA256.HashData(Encoding.ASCII.GetBytes(codeVerifier))).TrimEnd('=').Replace('+', '-').Replace('/', '_');
            q += $"&code_challenge={challenge}&code_challenge_method=S256";
        }
        return $"https://www.tiktok.com/v2/auth/authorize/?{q}";
    }

    public async Task<OAuthTokens> ExchangeCodeAsync(string code, string redirectUri, string? codeVerifier, CancellationToken ct)
    {
        var client = _httpFactory.CreateClient("oauth");
        var form = new Dictionary<string, string>
        {
            ["client_key"] = _env.TikTokClientKey ?? "",
            ["client_secret"] = _env.TikTokClientSecret ?? "",
            ["code"] = code,
            ["grant_type"] = "authorization_code",
            ["redirect_uri"] = redirectUri
        };
        if (!string.IsNullOrWhiteSpace(codeVerifier)) form["code_verifier"] = codeVerifier!;
        using var request = new HttpRequestMessage(HttpMethod.Post, "https://open.tiktokapis.com/v2/oauth/token/") { Content = new FormUrlEncodedContent(form) };
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        var body = await PublisherHttp.SendAsync(client, request, "TikTok OAuth", ct);
        var tokens = ParseTokens(body);

        string? displayName = null;
        try
        {
            using var infoReq = new HttpRequestMessage(HttpMethod.Get, "https://open.tiktokapis.com/v2/user/info/?fields=display_name,username");
            infoReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", tokens.AccessToken);
            var infoBody = await PublisherHttp.SendAsync(client, infoReq, "TikTok", ct);
            using var doc = JsonDocument.Parse(infoBody);
            var user = doc.RootElement.GetProperty("data").GetProperty("user");
            displayName = user.TryGetProperty("display_name", out var dn) ? dn.GetString() : null;
            if (string.IsNullOrWhiteSpace(tokens.ExternalAccountId) && user.TryGetProperty("username", out var un)) tokens = tokens with { ExternalAccountId = un.GetString() };
        }
        catch { /* opcional */ }
        return tokens with { DisplayName = displayName ?? tokens.DisplayName };
    }

    public async Task<OAuthTokens?> RefreshAsync(string refreshToken, CancellationToken ct)
    {
        var client = _httpFactory.CreateClient("oauth");
        using var request = new HttpRequestMessage(HttpMethod.Post, "https://open.tiktokapis.com/v2/oauth/token/")
        {
            Content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["client_key"] = _env.TikTokClientKey ?? "",
                ["client_secret"] = _env.TikTokClientSecret ?? "",
                ["grant_type"] = "refresh_token",
                ["refresh_token"] = refreshToken
            })
        };
        var body = await PublisherHttp.SendAsync(client, request, "TikTok OAuth", ct);
        return ParseTokens(body);
    }

    private static OAuthTokens ParseTokens(string body)
    {
        using var doc = JsonDocument.Parse(body);
        var root = doc.RootElement;
        var expiresIn = root.TryGetProperty("expires_in", out var ei) ? ei.GetInt64() : 86400;
        return new OAuthTokens
        {
            AccessToken = root.TryGetProperty("access_token", out var at) ? at.GetString() ?? string.Empty : string.Empty,
            RefreshToken = root.TryGetProperty("refresh_token", out var rt) ? rt.GetString() : null,
            ExpiresAt = DateTime.UtcNow.AddSeconds(Math.Max(60, expiresIn - 120)),
            Scopes = root.TryGetProperty("scope", out var sc) ? sc.GetString() : null,
            ExternalAccountId = root.TryGetProperty("open_id", out var oi) ? oi.GetString() : null
        };
    }

    public async Task<PublishResult> PublishAsync(PublishRequest request, CancellationToken ct)
    {
        if (!IsConfigured) return PublishResult.Fail($"TikTok não configurado: {string.Join(", ", MissingConfiguration)}", retryable: false);
        if (!File.Exists(request.VideoAbsolutePath)) return PublishResult.Fail("Arquivo de vídeo não encontrado.", retryable: false);
        var client = _httpFactory.CreateClient("publish");
        try
        {
            // 1) Consulta as opções de privacidade permitidas para a conta (exigido pela API).
            string privacy = _env.GetOrDefault("TIKTOK_PRIVACY_LEVEL", "SELF_ONLY");
            using (var creatorReq = new HttpRequestMessage(HttpMethod.Post, "https://open.tiktokapis.com/v2/post/publish/creator_info/query/"))
            {
                creatorReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", request.AccessToken);
                creatorReq.Content = new StringContent("{}", Encoding.UTF8, "application/json");
                var creatorBody = await PublisherHttp.SendAsync(client, creatorReq, "TikTok", ct);
                using var cdoc = JsonDocument.Parse(creatorBody);
                if (cdoc.RootElement.TryGetProperty("data", out var cdata) && cdata.TryGetProperty("privacy_level_options", out var opts) && opts.GetArrayLength() > 0)
                {
                    var allowed = opts.EnumerateArray().Select(o => o.GetString() ?? string.Empty).ToList();
                    if (!allowed.Contains(privacy)) privacy = allowed[0];
                }
            }

            // 2) Inicializa o upload direto (arquivo único).
            var size = new FileInfo(request.VideoAbsolutePath).Length;
            var initPayload = new
            {
                post_info = new
                {
                    title = TextAnalysis.Truncate(request.Title + "\n" + request.Description, 2100),
                    privacy_level = privacy,
                    disable_duet = false,
                    disable_comment = false,
                    disable_stitch = false,
                    video_cover_timestamp_ms = 1000
                },
                source_info = new { source = "FILE_UPLOAD", video_size = size, chunk_size = size, total_chunk_count = 1 }
            };
            using var initReq = new HttpRequestMessage(HttpMethod.Post, "https://open.tiktokapis.com/v2/post/publish/video/init/") { Content = new StringContent(JsonSerializer.Serialize(initPayload), Encoding.UTF8, "application/json") };
            initReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", request.AccessToken);
            var initBody = await PublisherHttp.SendAsync(client, initReq, "TikTok", ct);
            using var idoc = JsonDocument.Parse(initBody);
            var data = idoc.RootElement.GetProperty("data");
            var publishId = data.GetProperty("publish_id").GetString() ?? string.Empty;
            var uploadUrl = data.GetProperty("upload_url").GetString() ?? string.Empty;

            // 3) Envia o arquivo para a URL de upload.
            var bytes = await File.ReadAllBytesAsync(request.VideoAbsolutePath, ct);
            using var uploadReq = new HttpRequestMessage(HttpMethod.Put, uploadUrl) { Content = new ByteArrayContent(bytes) };
            uploadReq.Content.Headers.ContentType = new MediaTypeHeaderValue("video/mp4");
            uploadReq.Content.Headers.ContentRange = new ContentRangeHeaderValue(0, size - 1, size);
            await PublisherHttp.SendAsync(client, uploadReq, "TikTok upload", ct);

            return PublishResult.Ok(publishId, null, $"{{\"publish_id\":\"{publishId}\",\"privacy_level\":\"{privacy}\",\"note\":\"Envio concluído; o TikTok processa o vídeo de forma assíncrona.\"}}", 200);
        }
        catch (ExternalServiceException ex)
        {
            return PublishResult.Fail(ex.Message, ex.Retryable && ex.HttpStatus != 401 && ex.HttpStatus != 403, ex.HttpStatus);
        }
    }

    public async Task<MetricsResult> GetMetricsAsync(string externalId, string accessToken, CancellationToken ct)
    {
        try
        {
            var client = _httpFactory.CreateClient("publish");
            using var req = new HttpRequestMessage(HttpMethod.Post, "https://open.tiktokapis.com/v2/video/list/?fields=id,view_count,like_count,comment_count,share_count")
            {
                Content = new StringContent("{\"max_count\":20}", Encoding.UTF8, "application/json")
            };
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
            var body = await PublisherHttp.SendAsync(client, req, "TikTok", ct);
            using var doc = JsonDocument.Parse(body);
            foreach (var video in doc.RootElement.GetProperty("data").GetProperty("videos").EnumerateArray())
            {
                if (video.GetProperty("id").GetString() != externalId) continue;
                long Get(string name) => video.TryGetProperty(name, out var el) ? el.GetInt64() : 0;
                return new MetricsResult
                {
                    Success = true,
                    Views = Get("view_count"),
                    Likes = Get("like_count"),
                    Comments = Get("comment_count"),
                    Shares = Get("share_count"),
                    RawJson = video.GetRawText()
                };
            }
            return new MetricsResult { Success = false, Error = "Vídeo não encontrado na listagem recente do TikTok." };
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return new MetricsResult { Success = false, Error = ex.Message };
        }
    }
}

/// <summary>
/// Facebook Reels pela API oficial do Meta (Graph API).
/// Requer app Meta aprovado, página do Facebook e URL pública HTTPS do vídeo.
/// </summary>
public sealed class FacebookPublisher : IPublisher
{
    private readonly IHttpClientFactory _httpFactory;
    private readonly ProviderEnvironment _env;

    public FacebookPublisher(IHttpClientFactory httpFactory, ProviderEnvironment env)
    {
        _httpFactory = httpFactory;
        _env = env;
    }

    public string Name => "facebook";
    public Platform Platform => Platform.FacebookReels;
    public bool IsConfigured => !string.IsNullOrWhiteSpace(_env.FacebookAppId) && !string.IsNullOrWhiteSpace(_env.FacebookAppSecret);
    public IReadOnlyList<string> MissingConfiguration => IsConfigured ? [] : ["FACEBOOK_APP_ID", "FACEBOOK_APP_SECRET"];
    public string RedirectUri => _env.FacebookRedirectUri ?? $"{_env.PublicApiBaseUrl ?? "http://localhost:5080"}/api/accounts/oauth/facebook/callback";
    private string GraphBase => $"https://graph.facebook.com/{_env.GetOrDefault("FACEBOOK_GRAPH_VERSION", "v23.0")}";

    public string BuildAuthorizationUrl(string state, string redirectUri, string? codeVerifier)
    {
        var q = $"client_id={Uri.EscapeDataString(_env.FacebookAppId ?? "")}&redirect_uri={Uri.EscapeDataString(redirectUri)}&response_type=code&scope={Uri.EscapeDataString("pages_manage_posts,pages_read_engagement,instagram_basic,pages_show_list")}&state={Uri.EscapeDataString(state)}";
        return $"https://www.facebook.com/{_env.GetOrDefault("FACEBOOK_GRAPH_VERSION", "v23.0")}/dialog/oauth?{q}";
    }

    public async Task<OAuthTokens> ExchangeCodeAsync(string code, string redirectUri, string? codeVerifier, CancellationToken ct)
    {
        var client = _httpFactory.CreateClient("oauth");
        using var request = new HttpRequestMessage(HttpMethod.Post, "https://graph.facebook.com/oauth/access_token")
        {
            Content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["client_id"] = _env.FacebookAppId ?? "",
                ["client_secret"] = _env.FacebookAppSecret ?? "",
                ["grant_type"] = "authorization_code",
                ["redirect_uri"] = redirectUri,
                ["code"] = code
            })
        };
        var body = await PublisherHttp.SendAsync(client, request, "Facebook OAuth", ct);
        using var doc = JsonDocument.Parse(body);
        var root = doc.RootElement;
        var accessToken = root.GetProperty("access_token").GetString() ?? string.Empty;
        long expiresIn = root.TryGetProperty("expires_in", out var ei) ? ei.GetInt64() : 3600;

        // Troca por token de longa duração quando disponível.
        try
        {
            using var longReq = new HttpRequestMessage(HttpMethod.Get, $"https://graph.facebook.com/oauth/access_token?grant_type=fb_exchange_token&client_id={Uri.EscapeDataString(_env.FacebookAppId ?? "")}&client_secret={Uri.EscapeDataString(_env.FacebookAppSecret ?? "")}&fb_exchange_token={Uri.EscapeDataString(accessToken)}");
            var longBody = await PublisherHttp.SendAsync(client, longReq, "Facebook OAuth", ct);
            using var longDoc = JsonDocument.Parse(longBody);
            if (longDoc.RootElement.TryGetProperty("access_token", out var lat) && lat.GetString() is { Length: > 0 } latValue)
            {
                accessToken = latValue;
                if (longDoc.RootElement.TryGetProperty("expires_in", out var lei)) expiresIn = lei.GetInt64();
            }
        }
        catch { /* mantém o token de curta duração */ }

        // Lista páginas do usuário para obter o Page ID e nome da página.
        string? pageId = null;
        string? pageName = null;
        try
        {
            using var pagesReq = new HttpRequestMessage(HttpMethod.Get, $"https://graph.facebook.com/me/accounts?fields=id,name&access_token={Uri.EscapeDataString(accessToken)}");
            var pagesBody = await PublisherHttp.SendAsync(client, pagesReq, "Facebook", ct);
            using var pagesDoc = JsonDocument.Parse(pagesBody);
            var data = pagesDoc.RootElement.GetProperty("data");
            if (data.GetArrayLength() > 0)
            {
                pageId = data[0].GetProperty("id").GetString();
                pageName = data[0].TryGetProperty("name", out var pn) ? pn.GetString() : pageId;
            }
        }
        catch { /* opcional */ }

        return new OAuthTokens
        {
            AccessToken = accessToken,
            ExpiresAt = DateTime.UtcNow.AddSeconds(Math.Max(300, expiresIn - 120)),
            ExternalAccountId = pageId,
            DisplayName = pageName ?? pageId
        };
    }

    public Task<OAuthTokens?> RefreshAsync(string refreshToken, CancellationToken ct) => Task.FromResult<OAuthTokens?>(null);

    public async Task<PublishResult> PublishAsync(PublishRequest request, CancellationToken ct)
    {
        if (!IsConfigured) return PublishResult.Fail($"Facebook não configurado: {string.Join(", ", MissingConfiguration)}", retryable: false);
        if (string.IsNullOrWhiteSpace(request.ExternalAccountId))
            return PublishResult.Fail("Conta do Facebook sem identificador de página (Page ID).", retryable: false);
        if (string.IsNullOrWhiteSpace(request.PublicVideoUrl))
            return PublishResult.Fail("O Facebook exige uma URL pública HTTPS do vídeo. Configure FACEBOOK_VIDEO_URL_TEMPLATE (ex.: https://cdn.seudominio.com/nexus/{videoFile}).", retryable: false);

        var client = _httpFactory.CreateClient("publish");
        try
        {
            var caption = TextAnalysis.Truncate(request.Description, 2000);
            using var createReq = new HttpRequestMessage(HttpMethod.Post, $"{GraphBase}/{request.ExternalAccountId}/video_reels")
            {
                Content = new FormUrlEncodedContent(new Dictionary<string, string>
                {
                    ["video_url"] = request.PublicVideoUrl,
                    ["description"] = caption,
                    ["access_token"] = request.AccessToken
                })
            };
            var createBody = await PublisherHttp.SendAsync(client, createReq, "Facebook", ct);
            using var createDoc = JsonDocument.Parse(createBody);
            var reelId = createDoc.RootElement.TryGetProperty("id", out var rid) ? rid.GetString() ?? string.Empty : string.Empty;

            var permalink = $"https://www.facebook.com/reel/{reelId}";
            try
            {
                using var linkReq = new HttpRequestMessage(HttpMethod.Get, $"{GraphBase}/{reelId}?fields=permalink&access_token={Uri.EscapeDataString(request.AccessToken)}");
                var linkBody = await PublisherHttp.SendAsync(client, linkReq, "Facebook", ct);
                using var linkDoc = JsonDocument.Parse(linkBody);
                if (linkDoc.RootElement.TryGetProperty("permalink", out var pl) && pl.GetString() is { Length: > 0 } plv) permalink = plv;
            }
            catch { /* usa URL padrão */ }

            return PublishResult.Ok(reelId, permalink, TextAnalysis.Truncate(createBody, 800), 200);
        }
        catch (ExternalServiceException ex)
        {
            return PublishResult.Fail(ex.Message, ex.Retryable && ex.HttpStatus != 401 && ex.HttpStatus != 403, ex.HttpStatus);
        }
    }

    public async Task<MetricsResult> GetMetricsAsync(string externalId, string accessToken, CancellationToken ct)
    {
        try
        {
            var client = _httpFactory.CreateClient("publish");
            using var req = new HttpRequestMessage(HttpMethod.Get, $"{GraphBase}/{externalId}?fields=likes.summary(total_count),comments.summary(total_count),shares&access_token={Uri.EscapeDataString(accessToken)}");
            var body = await PublisherHttp.SendAsync(client, req, "Facebook", ct);
            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;
            long likes = root.TryGetProperty("likes", out var l) && l.TryGetProperty("summary", out var ls) ? ls.TryGetProperty("total_count", out var lc) ? lc.GetInt64() : 0 : 0;
            long comments = root.TryGetProperty("comments", out var c) && c.TryGetProperty("summary", out var cs) ? cs.TryGetProperty("total_count", out var cc) ? cc.GetInt64() : 0 : 0;
            long shares = root.TryGetProperty("shares", out var s) ? s.TryGetProperty("count", out var sc) ? sc.GetInt64() : 0 : 0;
            return new MetricsResult { Success = true, Views = 0, Likes = likes, Comments = comments, Shares = shares, RawJson = TextAnalysis.Truncate(body, 2000) };
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return new MetricsResult { Success = false, Error = ex.Message };
        }
    }
}

/// <summary>Roteador de publicadores por plataforma.</summary>
public sealed class PublisherRouter : IPublisherRouter
{
    private readonly IReadOnlyDictionary<Platform, IPublisher> _publishers;

    public PublisherRouter(IEnumerable<IPublisher> publishers)
    {
        _publishers = publishers.GroupBy(p => p.Platform).ToDictionary(g => g.Key, g => g.First());
    }

    public IPublisher Resolve(Platform platform, bool demo = false)
    {
        if (demo) return new DemoPublisher(platform);
        if (_publishers.TryGetValue(platform, out var publisher)) return publisher;
        throw new ProviderNotConfiguredException(platform.PtBr(), [$"adaptador não registrado para {platform}"]);
    }

    public IReadOnlyList<PublisherStatus> GetStatuses() =>
        Enum.GetValues<Platform>().Select(p =>
        {
            var pub = _publishers[p];
            return new PublisherStatus(p.ToString(), pub.IsConfigured, pub.MissingConfiguration, pub.RedirectUri);
        }).ToList();
}
