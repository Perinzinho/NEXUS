using System.Globalization;
using Microsoft.Extensions.Configuration;

namespace Nexus.Infrastructure.Providers;

/// <summary>Leitura tipada das variáveis de ambiente que configuram os provedores de IA, busca e publicação.</summary>
public sealed class ProviderEnvironment
{
    private readonly IConfiguration _config;

    public ProviderEnvironment(IConfiguration config) => _config = config;

    public string? Get(string key) => string.IsNullOrWhiteSpace(_config[key]) ? null : _config[key]!.Trim();

    public string GetOrDefault(string key, string fallback) => Get(key) ?? fallback;

    public bool GetBool(string key, bool fallback)
    {
        var raw = Get(key);
        return raw is null ? fallback : raw.Equals("true", StringComparison.OrdinalIgnoreCase) || raw == "1";
    }

    public decimal GetDecimal(string key, decimal fallback)
    {
        var raw = Get(key);
        return raw is not null && decimal.TryParse(raw, NumberStyles.Number, CultureInfo.InvariantCulture, out var value) ? value : fallback;
    }

    public double GetDouble(string key, double fallback)
    {
        var raw = Get(key);
        return raw is not null && double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) ? value : fallback;
    }

    // ---------- LLM ----------
    public string LlmProvider => GetOrDefault("LLM_PROVIDER", "auto").ToLowerInvariant();
    public string? OpenAiApiKey => Get("OPENAI_API_KEY");
    public string OpenAiBaseUrl => GetOrDefault("OPENAI_BASE_URL", "https://api.openai.com/v1").TrimEnd('/');
    public string OpenAiModel => GetOrDefault("OPENAI_MODEL", "gpt-4o-mini");
    public bool OpenAiJsonMode => GetBool("OPENAI_JSON_MODE", true);
    public decimal OpenAiPriceInputPer1M => GetDecimal("LLM_PRICE_INPUT_PER_1M", 0.15m);
    public decimal OpenAiPriceOutputPer1M => GetDecimal("LLM_PRICE_OUTPUT_PER_1M", 0.60m);

    public string? AnthropicApiKey => Get("ANTHROPIC_API_KEY");
    public string AnthropicBaseUrl => GetOrDefault("ANTHROPIC_BASE_URL", "https://api.anthropic.com").TrimEnd('/');
    public string AnthropicModel => GetOrDefault("ANTHROPIC_MODEL", "claude-3-5-haiku-latest");
    public decimal AnthropicPriceInputPer1M => GetDecimal("ANTHROPIC_PRICE_INPUT_PER_1M", 0.80m);
    public decimal AnthropicPriceOutputPer1M => GetDecimal("ANTHROPIC_PRICE_OUTPUT_PER_1M", 4.00m);

    public string OllamaBaseUrl => GetOrDefault("OLLAMA_BASE_URL", "http://localhost:11434").TrimEnd('/');
    public string OllamaModel => GetOrDefault("OLLAMA_MODEL", "llama3.1");

    // ---------- TTS ----------
    public string TtsProvider => GetOrDefault("TTS_PROVIDER", "auto").ToLowerInvariant();
    public string OpenAiTtsModel => GetOrDefault("OPENAI_TTS_MODEL", "gpt-4o-mini-tts");
    public string OpenAiTtsVoice => GetOrDefault("OPENAI_TTS_VOICE", "alloy");
    public decimal OpenAiTtsPricePer1KChars => GetDecimal("TTS_PRICE_PER_1K_CHARS", 0.015m);
    public string? ElevenLabsApiKey => Get("ELEVENLABS_API_KEY");
    public string ElevenLabsBaseUrl => GetOrDefault("ELEVENLABS_BASE_URL", "https://api.elevenlabs.io").TrimEnd('/');
    public string ElevenLabsVoiceId => GetOrDefault("ELEVENLABS_VOICE_ID", "21m00Tcm4TlvDq8ikWAM");
    public string ElevenLabsModel => GetOrDefault("ELEVENLABS_MODEL_ID", "eleven_multilingual_v2");
    public decimal ElevenLabsPricePer1KChars => GetDecimal("ELEVENLABS_PRICE_PER_1K_CHARS", 0.15m);

    // ---------- Imagens ----------
    public string ImageProvider => GetOrDefault("IMAGE_PROVIDER", "auto").ToLowerInvariant();
    public string OpenAiImageModel => GetOrDefault("OPENAI_IMAGE_MODEL", "gpt-image-1");
    public string OpenAiImageSize => GetOrDefault("OPENAI_IMAGE_SIZE", "1024x1536");
    public decimal OpenAiImagePriceUsd => GetDecimal("OPENAI_IMAGE_PRICE_USD", 0.04m);
    public string? StabilityApiKey => Get("STABILITY_API_KEY");
    public string StabilityBaseUrl => GetOrDefault("STABILITY_BASE_URL", "https://api.stability.ai").TrimEnd('/');
    public string StabilityModel => GetOrDefault("STABILITY_IMAGE_MODEL", "stable-image/generate/core");
    public decimal StabilityImagePriceUsd => GetDecimal("STABILITY_IMAGE_PRICE_USD", 0.03m);

    // ---------- Busca ----------
    public string SearchProvider => GetOrDefault("SEARCH_PROVIDER", "auto").ToLowerInvariant();
    public string? TavilyApiKey => Get("TAVILY_API_KEY");
    public string TavilyBaseUrl => GetOrDefault("TAVILY_BASE_URL", "https://api.tavily.com").TrimEnd('/');
    public string? BraveApiKey => Get("BRAVE_SEARCH_API_KEY");
    public string BraveBaseUrl => GetOrDefault("BRAVE_BASE_URL", "https://api.search.brave.com").TrimEnd('/');
    public string WikipediaLanguage => GetOrDefault("WIKIPEDIA_LANGUAGE", "pt");

    // ---------- Publicação ----------
    public string? YouTubeClientId => Get("YOUTUBE_CLIENT_ID");
    public string? YouTubeClientSecret => Get("YOUTUBE_CLIENT_SECRET");
    public string? YouTubeRefreshToken => Get("YOUTUBE_REFRESH_TOKEN");
    public string? InstagramAppId => Get("INSTAGRAM_APP_ID");
    public string? InstagramAppSecret => Get("INSTAGRAM_APP_SECRET");
    public string? InstagramRedirectUri => Get("INSTAGRAM_REDIRECT_URI");
    public string? TikTokClientKey => Get("TIKTOK_CLIENT_KEY");
    public string? TikTokClientSecret => Get("TIKTOK_CLIENT_SECRET");
    public string? TikTokRedirectUri => Get("TIKTOK_REDIRECT_URI");
    public string? PublicApiBaseUrl => Get("PUBLIC_API_BASE_URL");

    // ---------- Facebook ----------
    public string? FacebookAppId => Get("FACEBOOK_APP_ID");
    public string? FacebookAppSecret => Get("FACEBOOK_APP_SECRET");
    public string? FacebookRedirectUri => Get("FACEBOOK_REDIRECT_URI");

    // ---------- Vídeo (NEXUS Video Engine) ----------
    public string? HeraApiKey => Get("HERA_API_KEY");
    public string? KlingApiKey => Get("KLING_API_KEY");
    public string? VeoApiKey => Get("VEO_API_KEY");

    // ---------- Segurança / app ----------
    public string? JwtSecret => Get("JWT_SECRET");
    public string? TokenEncryptionKey => Get("TOKEN_ENCRYPTION_KEY") ?? Get("JWT_SECRET");
    public string? BootstrapAdminEmail => Get("ADMIN_EMAIL");
    public string? BootstrapAdminPassword => Get("ADMIN_PASSWORD");
    public string? BootstrapAdminName => GetOrDefault("ADMIN_NAME", "Administrador");
    public string FrontendUrl => GetOrDefault("FRONTEND_URL", "http://localhost:5173").TrimEnd('/');
}
