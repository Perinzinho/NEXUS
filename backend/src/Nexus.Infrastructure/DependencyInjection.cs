using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Nexus.Application.Abstractions;
using Nexus.Application.Agents;
using Nexus.Application.Services;
using Nexus.Infrastructure.Workers;
using Nexus.Infrastructure.Media;
using Nexus.Infrastructure.Neon;
using Nexus.Infrastructure.Persistence;
using Nexus.Infrastructure.Providers;
using Nexus.Infrastructure.Publishing;
using Nexus.Infrastructure.Security;
using Nexus.Infrastructure.Storage;

namespace Nexus.Infrastructure;

public static class DependencyInjection
{
    public const string HttpClientLlm = "llm";
    public const string HttpClientTts = "tts";
    public const string HttpClientImage = "image";
    public const string HttpClientSearch = "search";
    public const string HttpClientOAuth = "oauth";
    public const string HttpClientPublish = "publish";

    /// <summary>Registra persistência (Neon PostgreSQL), provedores, serviços de aplicação e workers.</summary>
    public static IServiceCollection AddNexusInfrastructure(this IServiceCollection services, IConfiguration config, string contentRoot)
    {
        services.AddSingleton(new ProviderEnvironment(config));

        // O NEXUS usa exclusivamente o Neon PostgreSQL. A URL pooled (DATABASE_URL) atende o tráfego da aplicação.
        // Render: a connection string também pode vir de ConnectionStrings__DefaultConnection (mapeada para
        // ConnectionStrings:DefaultConnection pelo provedor de configuração do ASP.NET Core).
        var databaseUrl = config["DATABASE_URL"] ?? config["ConnectionStrings:DefaultConnection"];
        if (string.IsNullOrWhiteSpace(databaseUrl))
        {
            var envUrl = Environment.GetEnvironmentVariable("DATABASE_URL")
                ?? Environment.GetEnvironmentVariable("ConnectionStrings__DefaultConnection");
            if (!string.IsNullOrWhiteSpace(envUrl)) databaseUrl = envUrl;
        }
        if (!string.IsNullOrWhiteSpace(databaseUrl))
        {
            var connectionString = NeonConnectionStringFactory.FromUrl(databaseUrl, pooled: true, applicationName: "nexus-api",
                maxPoolSize: int.TryParse(config["DATABASE_MAX_POOL_SIZE"], out var pool) ? pool : null);
            services.AddDbContext<NexusDbContext>(options =>
                options.UseNpgsql(connectionString, npgsql =>
                {
                    npgsql.CommandTimeout(90);
                    npgsql.EnableRetryOnFailure(maxRetryCount: 3, maxRetryDelay: TimeSpan.FromSeconds(5), errorCodesToAdd: null);
                }));
            services.AddScoped<INexusDbContext>(sp => sp.GetRequiredService<NexusDbContext>());
        }

        // ---------- Segurança e armazenamento ----------
        services.AddSingleton<IClock, SystemClock>();
        services.AddSingleton<IPasswordHasher, Pbkdf2PasswordHasher>();
        services.AddSingleton<ICredentialProtector>(sp =>
        {
            var env = sp.GetRequiredService<ProviderEnvironment>();
            var key = env.TokenEncryptionKey;
            if (string.IsNullOrWhiteSpace(key) || key.Length < 16)
                throw new InvalidOperationException("Defina TOKEN_ENCRYPTION_KEY (ou JWT_SECRET com pelo menos 16 caracteres) para cifrar tokens OAuth.");
            return new AesGcmCredentialProtector(key);
        });
        services.AddSingleton<IStorageService>(sp =>
        {
            var env = sp.GetRequiredService<ProviderEnvironment>();
            var root = env.Get("STORAGE_ROOT");
            if (string.IsNullOrWhiteSpace(root)) root = Path.Combine(contentRoot, "storage");
            else if (!Path.IsPathRooted(root)) root = Path.GetFullPath(Path.Combine(contentRoot, root));
            return new LocalStorageService(root);
        });

        // ---------- HTTP clients ----------
        services.AddHttpClient(HttpClientLlm, c => c.Timeout = TimeSpan.FromSeconds(150));
        services.AddHttpClient(HttpClientTts, c => c.Timeout = TimeSpan.FromSeconds(180));
        services.AddHttpClient(HttpClientImage, c => c.Timeout = TimeSpan.FromSeconds(240));
        services.AddHttpClient(HttpClientSearch, c => c.Timeout = TimeSpan.FromSeconds(40));
        services.AddHttpClient(HttpClientOAuth, c => c.Timeout = TimeSpan.FromSeconds(30));
        services.AddHttpClient(HttpClientPublish, c => c.Timeout = TimeSpan.FromSeconds(900));

        // ---------- Provedores de IA / busca / publicação ----------
        services.AddSingleton<ILlmProvider, OpenAiCompatibleLlmProvider>();
        services.AddSingleton<ILlmProvider, AnthropicLlmProvider>();
        services.AddSingleton<ILlmProvider, OllamaLlmProvider>();
        services.AddSingleton<ILlmProvider, DemoLlmProvider>();
        services.AddSingleton<ILlmRouter, LlmRouter>();

        services.AddSingleton<ITtsProvider, OpenAiTtsProvider>();
        services.AddSingleton<ITtsProvider, ElevenLabsTtsProvider>();
        services.AddSingleton<ITtsProvider, DemoSpeechTtsProvider>();
        services.AddSingleton<ITtsRouter, TtsRouter>();

        services.AddSingleton<IImageProvider, OpenAiImageProvider>();
        services.AddSingleton<IImageProvider, StabilityImageProvider>();
        services.AddSingleton<IImageProvider, DemoImageProvider>();
        services.AddSingleton<IImageRouter, ImageRouter>();

        services.AddSingleton<WikipediaSearchProvider>();
        services.AddSingleton<ISearchProvider>(sp => sp.GetRequiredService<WikipediaSearchProvider>());
        services.AddSingleton<ISearchProvider, TavilySearchProvider>();
        services.AddSingleton<ISearchProvider, BraveSearchProvider>();
        services.AddSingleton<ISearchProvider, DemoSearchProvider>();
        services.AddSingleton<ISearchRouter, SearchRouter>();
        services.AddSingleton<ISourceContentReader, WikipediaSourceContentReader>();

        services.AddSingleton<IPublisher, YouTubePublisher>();
        services.AddSingleton<IPublisher, InstagramPublisher>();
        services.AddSingleton<IPublisher, TikTokPublisher>();
        services.AddSingleton<IPublisherRouter, PublisherRouter>();

        // ---------- Mídia ----------
        services.AddSingleton(sp => FfmpegTools.FromEnvironment(sp.GetRequiredService<ProviderEnvironment>()));
        services.AddSingleton<IVideoRenderer, FfmpegRenderer>();
        services.AddSingleton<IMediaProbe, FfmpegProbe>();

        // ---------- Serviços de aplicação ----------
        services.AddScoped<SettingsService>();
        services.AddScoped<BudgetService>();
        services.AddScoped<AgentRunner>();
        services.AddScoped<ResearchService>();
        services.AddScoped<ScriptService>();
        services.AddScoped<StoryboardService>();
        services.AddScoped<VoiceService>();
        services.AddScoped<VisualService>();
        services.AddScoped<VideoProductionService>();
        services.AddScoped<QualityControlService>();
        services.AddScoped<PublishingService>();
        services.AddScoped<ProductionPipeline>();
        services.AddScoped<AnalyticsService>();

        // ---------- Workers ----------
        services.AddHostedService<ProductionWorker>();
        services.AddHostedService<PublicationWorker>();
        services.AddHostedService<AnalyticsWorker>();
        services.AddHostedService<SchedulerWorker>();

        return services;
    }

    public static IServiceCollection TryAddNexusDefault(this IServiceCollection services)
    {
        services.TryAddSingleton<IClock, SystemClock>();
        return services;
    }
}
