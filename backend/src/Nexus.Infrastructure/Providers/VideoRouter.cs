using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Nexus.Application.Abstractions;
using Nexus.Domain;
using Nexus.Domain.Entities;

namespace Nexus.Infrastructure.Providers;

/// <summary>
/// Implementação do IVideoGenerationRouter que resolve provedores registrados no DI.
/// Permite adicionar novos provedores simplesmente registrando-os no container.
/// </summary>
public sealed class VideoRouter : IVideoGenerationRouter
{
    private readonly IServiceProvider _services;
    private readonly ILogger<VideoRouter> _logger;
    private readonly Dictionary<VideoProviderKind, IVideoGenerationProvider> _providers = new();

    public VideoRouter(IServiceProvider services, ILogger<VideoRouter> logger)
    {
        _services = services;
        _logger = logger;
    }

    /// <summary>Registra um provedor na chave de kind.</summary>
    public void Register(VideoProviderKind kind, IVideoGenerationProvider provider)
    {
        _providers[kind] = provider;
        _logger.LogInformation("Provedor de vídeo registrado: {Kind} → {Name} (tipo {GenerationType})", kind, provider.Name, provider.GenerationType);
    }

    public IVideoGenerationProvider Resolve(VideoProviderKind kind, bool demo = false)
    {
        if (demo)
        {
            if (_providers.TryGetValue(VideoProviderKind.Demo, out var demoProvider))
                return demoProvider;
            throw new KeyNotFoundException("Provedor de demonstração não registrado.");
        }

        if (_providers.TryGetValue(kind, out var provider))
            return provider;

        throw new KeyNotFoundException($"Provedor de vídeo '{kind}' não registrado.");
    }

    public IVideoGenerationProvider? ResolveOptional(VideoProviderKind kind, bool demo = false)
    {
        try { return Resolve(kind, demo); }
        catch { return null; }
    }

    public IReadOnlyList<VideoProviderStatus> GetStatuses()
    {
        return _providers.Values.Select(p => new VideoProviderStatus(
            p.Kind.ToString(),
            p.Name,
            p.GenerationType,
            true,
            p.IsConfigured,
            p.MissingConfiguration,
            100, // prioridade padrão; pode ser sobrescrita por configuração no banco
            p.IsDemo
        )).ToList();
    }

    public async Task<RoutingDecision> RouteAsync(string taskType, VisualStyle visualStyle, int durationSeconds, int width, int height, bool isDemo, CancellationToken ct)
    {
        var available = _providers.Values
            .Where(p => (isDemo ? p.IsDemo : p.IsConfigured))
            .OrderBy(p => p.Name)
            .ToList();

        if (available.Count == 0)
        {
            if (_providers.TryGetValue(VideoProviderKind.Demo, out var demo))
                return new RoutingDecision
                {
                    ProviderName = demo.Name,
                    ProviderKind = demo.Kind,
                    EstimatedCostUsd = 0,
                    EstimatedSeconds = 1,
                    Reason = "Nenhum provedor real configurado. Usando modo demonstração.",
                    Alternatives = []
                };
            throw new Nexus.Application.Common.ProviderNotConfiguredException("Vídeo", ["Nenhum provedor de vídeo configurado e habilitado."]);
        }

        var selected = available.First();
        return new RoutingDecision
        {
            ProviderName = selected.Name,
            ProviderKind = selected.Kind,
            ModelId = selected.SupportedModels.FirstOrDefault(),
            EstimatedCostUsd = 0,
            EstimatedSeconds = durationSeconds * 2,
            Reason = $"Provedor {selected.Name} selecionado para tarefa {taskType}.",
            Alternatives = available.Where(p => p.Name != selected.Name).Select(p => p.Name).ToList()
        };
    }
}

/// <summary>Extensão para registrar provedores de vídeo no DI.</summary>
public static class VideoRouterExtensions
{
    public static IVideoGenerationRouter RegisterProvider(
        this IVideoGenerationRouter router,
        VideoProviderKind kind,
        IVideoGenerationProvider provider)
    {
        if (router is VideoRouter vr)
            vr.Register(kind, provider);
        return router;
    }
}
