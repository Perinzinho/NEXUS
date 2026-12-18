using System.Diagnostics;
using Nexus.Application.Abstractions;
using Nexus.Infrastructure.Media;
using Nexus.Infrastructure.Providers;

namespace Nexus.Api.Support;

public sealed record IntegrationGroup(
    string Key, string Name, string Description, string Selected,
    IReadOnlyList<ProviderStatus> Providers, IReadOnlyList<string> MissingAny, string? Note = null);

public sealed record PublisherIntegration(
    string Platform, string Name, bool Configured, IReadOnlyList<string> MissingConfiguration, string RedirectUri, string ApprovalNote);

public sealed record ConfigStatus(
    bool DatabaseConfigured, string DatabaseDescription, bool FfmpegAvailable, string FfmpegVersion,
    bool WorkersEnabled, bool AutoMigrate, bool DemoModeSetting,
    IReadOnlyList<IntegrationGroup> Groups,
    IReadOnlyList<PublisherIntegration> Publishers,
    IReadOnlyList<IntegrationStatus> Integrations);

public static class IntegrationCatalog
{
    public const string YouTubeApprovalNote = "Requer projeto no Google Cloud com a YouTube Data API v3 ativada, tela de consentimento OAuth e, para uso público por terceiros, verificação do Google. Contas de teste precisam estar cadastradas como usuários de teste.";
    public const string InstagramApprovalNote = "Requer app no Meta for Developers com Login do Instagram/Instagram API, conta profissional do Instagram, permissões de publicação e insights aprovadas (App Review) e URL pública HTTPS do vídeo (PUBLIC_VIDEO_URL_TEMPLATE).";
    public const string TikTokApprovalNote = "Requer app no TikTok for Developers com Content Posting API, escopos video.publish/video.upload aprovados (auditoria) e URI de redirecionamento verificada. Apps não auditados publicam apenas como rascunho/privado.";

    public static ConfigStatus Build(IServiceProvider sp, Microsoft.Extensions.Configuration.IConfiguration config)
    {
        var env = sp.GetRequiredService<ProviderEnvironment>();
        var llm = sp.GetRequiredService<ILlmRouter>();
        var tts = sp.GetRequiredService<ITtsRouter>();
        var image = sp.GetRequiredService<IImageRouter>();
        var search = sp.GetRequiredService<ISearchRouter>();
        var publishers = sp.GetRequiredService<IPublisherRouter>();
        var ffmpeg = sp.GetRequiredService<FfmpegTools>();

        var (ffmpegOk, ffmpegVersion) = CheckFfmpeg(ffmpeg.FfmpegPath);
        var demo = env.GetBool("DEMO_MODE_ENABLED", true);

        var groups = new List<IntegrationGroup>
        {
            new("llm", "LLM (texto)", "Gera roteiros, storyboards, síntese de pesquisa e análise. Em 'auto' usa o primeiro provedor real configurado (OpenAI → Anthropic → Ollama).",
                env.LlmProvider, llm.GetStatuses().Where(p => p.Name != "demo").ToList(), MissingFor(llm.GetStatuses(), env.LlmProvider == "auto" ? ["OPENAI_API_KEY", "ANTHROPIC_API_KEY", "OLLAMA_ENABLED"] : env.LlmProvider switch { "openai" => ["OPENAI_API_KEY"], "anthropic" => ["ANTHROPIC_API_KEY"], "ollama" => ["OLLAMA_ENABLED=true"], _ => [] })),
            new("tts", "Voz (TTS)", "Sintetiza a narração em pt-BR. Em 'auto' prefere ElevenLabs e depois OpenAI.",
                env.TtsProvider, tts.GetStatuses().Where(p => p.Name != "demo").ToList(), MissingFor(tts.GetStatuses(), env.TtsProvider == "auto" ? ["ELEVENLABS_API_KEY ou OPENAI_API_KEY"] : env.TtsProvider == "openai" ? ["OPENAI_API_KEY"] : env.TtsProvider == "elevenlabs" ? ["ELEVENLABS_API_KEY"] : [])),
            new("image", "Imagens", "Gera as imagens originais das cenas (formato vertical). Em 'auto' usa OpenAI e depois Stability.",
                env.ImageProvider, image.GetStatuses().Where(p => p.Name != "demo").ToList(), MissingFor(image.GetStatuses(), env.ImageProvider == "auto" ? ["OPENAI_API_KEY ou STABILITY_API_KEY"] : env.ImageProvider == "openai" ? ["OPENAI_API_KEY"] : env.ImageProvider == "stability" ? ["STABILITY_API_KEY"] : [])),
            new("search", "Pesquisa e fontes", "Busca fontes verificáveis. A Wikipédia funciona sem chave; Tavily e Brave são opcionais.",
                env.SearchProvider, search.GetStatuses().Where(p => p.Name != "demo").ToList(), []),
        };
        _ = demo;

        var publisherIntegrations = new List<PublisherIntegration>
        {
            new("YouTubeShorts", "YouTube Shorts", publishers.GetStatuses().FirstOrDefault(p => p.Platform == "YouTubeShorts")?.IsConfigured ?? false,
                publishers.GetStatuses().FirstOrDefault(p => p.Platform == "YouTubeShorts")?.MissingConfiguration ?? ["YOUTUBE_CLIENT_ID", "YOUTUBE_CLIENT_SECRET"],
                publishers.GetStatuses().FirstOrDefault(p => p.Platform == "YouTubeShorts")?.RedirectUri ?? string.Empty, YouTubeApprovalNote),
            new("InstagramReels", "Instagram Reels", publishers.GetStatuses().FirstOrDefault(p => p.Platform == "InstagramReels")?.IsConfigured ?? false,
                publishers.GetStatuses().FirstOrDefault(p => p.Platform == "InstagramReels")?.MissingConfiguration ?? ["INSTAGRAM_APP_ID", "INSTAGRAM_APP_SECRET"],
                publishers.GetStatuses().FirstOrDefault(p => p.Platform == "InstagramReels")?.RedirectUri ?? string.Empty, InstagramApprovalNote),
            new("TikTok", "TikTok", publishers.GetStatuses().FirstOrDefault(p => p.Platform == "TikTok")?.IsConfigured ?? false,
                publishers.GetStatuses().FirstOrDefault(p => p.Platform == "TikTok")?.MissingConfiguration ?? ["TIKTOK_CLIENT_KEY", "TIKTOK_CLIENT_SECRET"],
                publishers.GetStatuses().FirstOrDefault(p => p.Platform == "TikTok")?.RedirectUri ?? string.Empty, TikTokApprovalNote),
        };

        var jwtOk = !string.IsNullOrWhiteSpace(config["JWT_SECRET"]) && (config["JWT_SECRET"]?.Length ?? 0) >= 32;
        var encryptOk = !string.IsNullOrWhiteSpace(env.TokenEncryptionKey) && env.TokenEncryptionKey!.Length >= 16;
        var storageRoot = env.Get("STORAGE_ROOT") ?? "(padrão: storage na pasta da API)";
        var integrations = new List<IntegrationStatus>
        {
            new("database", "Neon PostgreSQL", "Banco de dados", !string.IsNullOrWhiteSpace(config["DATABASE_URL"]), "DATABASE_URL (pooled) + DATABASE_URL_UNPOOLED (migrações)"),
            new("jwt", "Autenticação JWT", "Segurança", jwtOk, jwtOk ? null : "JWT_SECRET (mínimo 32 caracteres)"),
            new("token_key", "Criptografia de tokens OAuth", "Segurança", encryptOk, encryptOk ? null : "TOKEN_ENCRYPTION_KEY (mínimo 16 caracteres)"),
            new("storage", "Armazenamento local de mídia", "Infraestrutura", true, $"STORAGE_ROOT = {storageRoot}"),
            new("ffmpeg", "FFmpeg / FFprobe", "Infraestrutura", ffmpegOk, ffmpegOk ? ffmpegVersion : "Instale o FFmpeg ou defina FFMPEG_PATH e FFPROBE_PATH"),
            new("workers", "Workers em segundo plano", "Infraestrutura", env.GetBool("WORKERS_ENABLED", true), env.GetBool("WORKERS_ENABLED", true) ? null : "WORKERS_ENABLED=false"),
        };

        var db = config["DATABASE_URL"];
        var dbDescription = "não configurado";
        if (!string.IsNullOrWhiteSpace(db))
        {
            // DescribeTarget espera a URL original (postgresql://...) e nunca imprime usuário/senha.
            dbDescription = Nexus.Infrastructure.Neon.NeonConnectionStringFactory.DescribeTarget(db);
        }

        return new ConfigStatus(
            DatabaseConfigured: !string.IsNullOrWhiteSpace(db),
            DatabaseDescription: dbDescription,
            FfmpegAvailable: ffmpegOk,
            FfmpegVersion: ffmpegVersion,
            WorkersEnabled: env.GetBool("WORKERS_ENABLED", true),
            AutoMigrate: !config.GetValue("SKIP_MIGRATIONS", false),
            DemoModeSetting: demo,
            Groups: groups,
            Publishers: publisherIntegrations,
            Integrations: integrations);
    }

    private static List<string> MissingFor(IReadOnlyList<ProviderStatus> statuses, IReadOnlyList<string> fallback)
    {
        if (statuses.Any(s => s.IsConfigured)) return [];
        var missing = statuses.SelectMany(s => s.MissingConfiguration).Distinct().ToList();
        return missing.Count > 0 ? missing : fallback.ToList();
    }

    public static (bool Ok, string Version) CheckFfmpeg(string ffmpegPath)
    {
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = ffmpegPath,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            psi.ArgumentList.Add("-version");
            using var process = Process.Start(psi);
            if (process is null) return (false, string.Empty);
            var output = process.StandardOutput.ReadToEnd();
            if (!process.WaitForExit(5000))
            {
                try { process.Kill(entireProcessTree: true); } catch { /* ignore */ }
                return (false, string.Empty);
            }
            var firstLine = output.Split('\n', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()?.Trim() ?? string.Empty;
            return (process.ExitCode == 0, firstLine);
        }
        catch
        {
            return (false, string.Empty);
        }
    }
}
