using Microsoft.EntityFrameworkCore;
using Nexus.Application.Abstractions;
using Nexus.Application.Common;
using Nexus.Application.Services;
using Nexus.Domain;
using Nexus.Domain.Entities;

namespace Nexus.Application.Agents;

/// <summary>
/// Produção visual: gera uma imagem original por cena a partir do prompt do storyboard,
/// registrando licença/direitos de utilização e permitindo retomar sem regerar cenas já prontas.
/// </summary>
public sealed class VisualService
{
    private readonly INexusDbContext _db;
    private readonly IImageRouter _imageRouter;
    private readonly IStorageService _storage;
    private readonly IClock _clock;

    public VisualService(INexusDbContext db, IImageRouter imageRouter, IStorageService storage, IClock clock)
    {
        _db = db;
        _imageRouter = imageRouter;
        _storage = storage;
        _clock = clock;
    }

    public async Task<(List<Scene> Scenes, AgentRunOutput Output)> GenerateAsync(
        Production production, Channel channel, bool isDemo, Script script, ContentCategory category, bool forceRegenerate, CancellationToken ct)
    {
        var scenes = await _db.Scenes.Where(s => s.ScriptId == script.Id).OrderBy(s => s.Number).ToListAsync(ct);
        if (scenes.Count == 0) throw new ValidationException("O storyboard ainda não possui cenas para gerar imagens.");

        var provider = _imageRouter.Resolve(isDemo ? "demo" : null);
        var now = _clock.UtcNow;
        var assetIds = scenes.Where(s => s.ImageAssetId.HasValue).Select(s => s.ImageAssetId!.Value).ToList();
        var assets = await _db.Assets.Where(a => assetIds.Contains(a.Id)).ToDictionaryAsync(a => a.Id, ct);

        decimal totalCost = 0;
        var generatedCount = 0;
        var reusedCount = 0;
        string model = string.Empty;

        foreach (var scene in scenes)
        {
            Asset? asset = scene.ImageAssetId is Guid imageId && assets.TryGetValue(imageId, out var found) ? found : null;
            if (!forceRegenerate && asset is not null && _storage.Exists(asset.RelativePath) && scene.Status == SceneStatus.ImageReady)
            {
                reusedCount++;
                continue;
            }

            try
            {
                var prompt = string.IsNullOrWhiteSpace(scene.ImagePrompt)
                    ? $"{channel.VisualStylePrompt}. {scene.VisualDescription}"
                    : scene.ImagePrompt;

                var image = await provider.GenerateAsync(new ImageRequest
                {
                    Prompt = $"{prompt} Vertical 9:16 composition.",
                    AspectRatio = "9:16",
                    Width = 1080,
                    Height = 1920
                }, ct);

                if (image.Bytes.Length < 500)
                    throw new ExternalServiceException($"O provedor de imagens '{provider.Name}' retornou uma imagem inválida na cena {scene.Number}.", retryable: true);

                var relativePath = $"productions/{production.Id}/images/scene-{scene.Number:00}.{image.FileExtension}";
                await _storage.SaveAsync(relativePath, image.Bytes, ct);

                if (asset is null)
                {
                    asset = new Asset { Id = Guid.NewGuid(), ProductionId = production.Id, Kind = AssetKind.SceneImage, CreatedAt = now };
                    _db.Assets.Add(asset);
                    scene.ImageAssetId = asset.Id;
                }

                asset.ChannelId = channel.Id;
                asset.FileName = Path.GetFileName(relativePath);
                asset.RelativePath = relativePath;
                asset.MimeType = image.MimeType;
                asset.SizeBytes = image.Bytes.Length;
                asset.Width = image.Width > 0 ? image.Width : 1080;
                asset.Height = image.Height > 0 ? image.Height : 1920;
                asset.Provider = image.Provider;
                asset.IsDemo = image.IsDemo;
                asset.License = image.License;
                asset.CopyrightNote = isDemo ? "Imagem procedural simulada para demonstração." : "Imagem original gerada por IA a partir do prompt da cena.";
                asset.Sha256 = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(image.Bytes)).ToLowerInvariant();
                scene.Status = SceneStatus.ImageReady;
                scene.UpdatedAt = now;

                totalCost += image.CostUsd;
                if (!string.IsNullOrWhiteSpace(image.Model)) model = image.Model;
                generatedCount++;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch
            {
                scene.Status = SceneStatus.Failed;
                scene.UpdatedAt = now;
                await _db.SaveChangesAsync(CancellationToken.None);
                throw;
            }
        }

        production.UpdatedAt = now;
        await _db.SaveChangesAsync(ct);

        return (scenes, new AgentRunOutput
        {
            OutputSummary = $"Imagens prontas: {generatedCount} gerada(s), {reusedCount} reutilizada(s).",
            Provider = provider.Name,
            Model = model,
            CostUsd = totalCost,
            CostQuantity = generatedCount,
            CostUnit = "image",
            CostCategory = CostCategory.Image
        });
    }
}
