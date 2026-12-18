using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Nexus.Application.Abstractions;
using Nexus.Application.Agents;
using Nexus.Application.Services;
using Nexus.Domain;
using Nexus.Infrastructure.Media;
using Nexus.Infrastructure.Neon;
using Nexus.Infrastructure.Persistence;
using Nexus.Infrastructure.Providers;
using Nexus.Infrastructure.Publishing;
using Nexus.Infrastructure.Security;
using Nexus.Infrastructure.Storage;
using Nexus.Infrastructure.Workers;

namespace Nexus.Infrastructure;

public static class DependencyInjection
{
    public const string HttpClientLlm = "llm";
    public const string HttpClientTts = "tts";
    public const string HttpClientImage = "image";
    public const string HttpClientSearch = "search";
    public const string HttpClientOAuth = "oauth";
    public const string HttpClientPublish = "publish";
    public const string HttpClientVideo = "video";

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
        services.AddHttpClient(HttpClientVideo, c => c.Timeout = TimeSpan.FromSeconds(300));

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
        services.AddSingleton<IPublisher, FacebookPublisher>();
        services.AddSingleton<IPublisherRouter, PublisherRouter>();

        // ---------- Mídia (FFmpeg) ----------
        services.AddSingleton(sp => FfmpegTools.FromEnvironment(sp.GetRequiredService<ProviderEnvironment>()));
        services.AddSingleton<IVideoRenderer, FfmpegRenderer>();
        services.AddSingleton<IMediaProbe, FfmpegProbe>();

        // ---------- Provedores de vídeo (NEXUS Video Engine) ----------
        // Demo é sempre registrado (funciona sem credenciais).
        var videoRouter = new VideoRouter(services.BuildServiceProvider(), new NullLogger<VideoRouter>());
        videoRouter.Register(VideoProviderKind.Demo, new DemoVideoProvider());
        services.AddSingleton(videoRouter);
        services.AddSingleton<IVideoGenerationRouter>(sp => sp.GetRequiredService<VideoRouter>());

        // Provedores reais — registrados apenas se as credenciais estiverem presentes.
        var env = services.BuildServiceProvider().GetRequiredService<ProviderEnvironment>();
        var videoHttp = services.BuildServiceProvider().GetRequiredService<IHttpClientFactory>().CreateClient(HttpClientVideo);

        if (!string.IsNullOrWhiteSpace(env.Get("HERA_API_KEY")))
            videoRouter.Register(VideoProviderKind.Hera, new HeraVideoProvider(env.HeraApiKey, videoHttp));
        if (!string.IsNullOrWhiteSpace(env.Get("KLING_API_KEY")))
            videoRouter.Register(VideoProviderKind.Kling, new KlingVideoProvider(env.KlingApiKey, videoHttp));
        if (!string.IsNullOrWhiteSpace(env.Get("VEO_API_KEY")))
            videoRouter.Register(VideoProviderKind.Veo, new VeoVideoProvider(env.VeoApiKey, videoHttp));
        videoRouter.Register(VideoProviderKind.Remotion, new RemotionVideoProvider());

        // ---------- Vídeo: composer, qualidade, router, custo ----------
        services.AddSingleton<IVideoComposer>(sp => new FfmpegVideoComposer(
            sp.GetRequiredService<ProviderEnvironment>().Get("FFMPEG_PATH") ?? "ffmpeg",
            sp.GetRequiredService<ILogger<FfmpegVideoComposer>>()));
        services.AddSingleton<IVideoQualityEvaluator, FfmpegVideoQualityEvaluator>();
        services.AddScoped<ModelRouterService>();
        services.AddScoped<CostManager>();
        services.AddScoped<VideoGenerationAgent>();
        services.AddScoped<VideoQualityAgent>();
        services.AddScoped<VideoComposerAgent>();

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
        services.AddScoped<PublicationSchedulingService>();
        services.AddHostedService<ScheduledPublicationWorker>();
        services.AddScoped<ProductionPipeline>();
        services.AddScoped<AnalyticsService>();

        // ---------- Workers ----------
        services.AddHostedService<ProductionWorker>();
        services.AddHostedService<PublicationWorker>();
        services.AddHostedService<AnalyticsWorker>();
        services.AddHostedService<SchedulerWorker>();
        services.AddHostedService<VideoGenerationWorker>();

        return services;
    }

    public static IServiceCollection TryAddNexusDefault(this IServiceCollection services)
    {
        services.TryAddSingleton<IClock, SystemClock>();
        return services;
    }
}

/// <summary>Logger nulo para evitar dependência de ILoggerFactory no registro de DI.</summary>
internal sealed class NullLogger<T> : ILogger<T>
{
    public IDisposable BeginScope<TState>(TState state) => NullScope.Instance;
    public bool IsEnabled(LogLevel logLevel) => false;
    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) { }
    private sealed class NullScope : IDisposable
    {
        public static readonly NullScope Instance = new();
        public void Dispose() { }
    }
}

/// <summary>Avaliador de qualidade de vídeo baseado em FFmpeg probe (verificação técnica, sem IA multimodal).</summary>
public sealed class FfmpegVideoQualityEvaluator : IVideoQualityEvaluator
{
    private readonly IMediaProbe _probe;
    private readonly IStorageService _storage;
    private readonly ILogger<FfmpegVideoQualityEvaluator>? _logger;

    public FfmpegVideoQualityEvaluator(IMediaProbe probe, IStorageService storage, ILogger<FfmpegVideoQualityEvaluator>? logger = null)
    {
        _probe = probe;
        _storage = storage;
        _logger = logger;
    }

    public async Task<VideoQualityCheckResult> EvaluateAsync(string absoluteFilePath, string narrationText, string visualDescription, VisualStyle style, int minScore, CancellationToken ct)
    {
        var checks = new List<VideoQualityCheckResult.QualityCheckItem>();
        int score = 100;

        if (!File.Exists(absoluteFilePath))
        {
            checks.Add(new VideoQualityCheckResult.QualityCheckItem("Arquivo existe", false, "Arquivo não encontrado no caminho informado."));
            return new VideoQualityCheckResult { Score = 0, Passed = false, MinScore = minScore, Summary = "Arquivo de vídeo não encontrado.", DetailsJson = "{}" };
        }

        var info = await _probe.ProbeAsync(absoluteFilePath, ct);

        // 1) Arquivo válido
        if (!info.Success)
        {
            checks.Add(new VideoQualityCheckResult.QualityCheckItem("Arquivo válido", false, info.Error));
            score -= 40;
        }
        else
        {
            checks.Add(new VideoQualityCheckResult.QualityCheckItem("Arquivo válido", true, $"Formato {info.FormatName}, {info.SizeBytes / 1024.0 / 1024.0:0.00} MB"));
        }

        // 2) Tem vídeo
        if (!info.HasVideo)
        {
            checks.Add(new VideoQualityCheckResult.QualityCheckItem("Stream de vídeo", false, "Não há stream de vídeo detectado."));
            score -= 30;
        }
        else
        {
            checks.Add(new VideoQualityCheckResult.QualityCheckItem("Stream de vídeo", true, $"{info.VideoCodec} {info.Width}x{info.Height}@{info.Fps:0.00}fps"));
        }

        // 3) Tem áudio
        if (!info.HasAudio)
        {
            checks.Add(new VideoQualityCheckResult.QualityCheckItem("Stream de áudio", false, "Não há stream de áudio detectado."));
            score -= 10;
        }
        else
        {
            checks.Add(new VideoQualityCheckResult.QualityCheckItem("Stream de áudio", true, info.AudioCodec));
        }

        // 4) Resolução vertical 9:16 (ou próxima)
        if (info.Width > 0 && info.Height > 0)
        {
            var ratio = info.Width / (double)info.Height;
            var isVertical = Math.Abs(ratio - 9.0 / 16.0) < 0.05;
            checks.Add(new VideoQualityCheckResult.QualityCheckItem("Proporção 9:16", isVertical, $"{info.Width}x{info.Height} (proporção {ratio:0.00})"));
            if (!isVertical) score -= 10;
        }

        // 5) Duração razoável
        if (info.DurationSeconds > 0)
        {
            var durationOk = info.DurationSeconds >= 5 && info.DurationSeconds <= 180;
            checks.Add(new VideoQualityCheckResult.QualityCheckItem("Duração", durationOk, $"{info.DurationSeconds:0.0}s"));
            if (!durationOk) score -= 10;
        }

        // 6) Não há quadros pretos excessivos
        if (info.BlackDurationSeconds > info.DurationSeconds * 0.3)
        {
            checks.Add(new VideoQualityCheckResult.QualityCheckItem("Quadros pretos", false, $"{info.BlackDurationSeconds:0.0}s de preto ({info.BlackDurationSeconds / info.DurationSeconds:P0} do vídeo)"));
            score -= 15;
        }
        else
        {
            checks.Add(new VideoQualityCheckResult.QualityCheckItem("Quadros pretos", true, $"Dentro do limite aceitável"));
        }

        // 7) Volume de áudio não silencioso
        if (info.HasAudio && info.MeanVolumeDb < -50)
        {
            checks.Add(new VideoQualityCheckResult.QualityCheckItem("Volume de áudio", false, $"Muito baixo ({info.MeanVolumeDb:0.0} dB)"));
            score -= 10;
        }
        else if (info.HasAudio)
        {
            checks.Add(new VideoQualityCheckResult.QualityCheckItem("Volume de áudio", true, $"{info.MeanVolumeDb:0.0} dB"));
        }

        // Clamp
        score = Math.Clamp(score, 0, 100);
        var passed = score >= minScore;

        var summary = passed
            ? $"Vídeo aprovado no controle de qualidade técnico (score {score}/100)."
            : $"Vídeo reprovado no controle de qualidade técnico (score {score}/100, mínimo {minScore}).";

        return new VideoQualityCheckResult
        {
            Score = score,
            Passed = passed,
            MinScore = minScore,
            Summary = summary,
            Checks = checks,
            DetailsJson = System.Text.Json.JsonSerializer.Serialize(checks.Select(c => new { c.Name, Passed = c.Passed, Detail = c.Detail }))
        };
    }
}

