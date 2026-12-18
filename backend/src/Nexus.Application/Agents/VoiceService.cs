using Microsoft.EntityFrameworkCore;
using Nexus.Application.Abstractions;
using Nexus.Application.Common;
using Nexus.Application.Services;
using Nexus.Domain;
using Nexus.Domain.Entities;

namespace Nexus.Application.Agents;

/// <summary>
/// Voice Agent: gera a narração artificial em pt-BR cena a cena, salva os arquivos de áudio organizados
/// e sincroniza a linha do tempo das cenas com a duração real de cada trecho.
/// </summary>
public sealed class VoiceService
{
    private readonly INexusDbContext _db;
    private readonly ITtsRouter _ttsRouter;
    private readonly IMediaProbe _probe;
    private readonly IStorageService _storage;
    private readonly IClock _clock;

    public VoiceService(INexusDbContext db, ITtsRouter ttsRouter, IMediaProbe probe, IStorageService storage, IClock clock)
    {
        _db = db;
        _ttsRouter = ttsRouter;
        _probe = probe;
        _storage = storage;
        _clock = clock;
    }

    public async Task<(List<Scene> Scenes, AgentRunOutput Output)> GenerateAsync(
        Production production, Channel channel, bool isDemo, Agent agent, Script script, bool forceRegenerate, CancellationToken ct)
    {
        var scenes = await _db.Scenes.Where(s => s.ScriptId == script.Id).OrderBy(s => s.Number).ToListAsync(ct);
        if (scenes.Count == 0) throw new ValidationException("O storyboard ainda não possui cenas para narrar.");

        var preferred = isDemo ? "demo" : (!string.IsNullOrWhiteSpace(channel.VoiceProvider) ? channel.VoiceProvider : agent.Provider);
        var provider = _ttsRouter.Resolve(preferred);

        var now = _clock.UtcNow;
        decimal totalCost = 0;
        long totalChars = 0;
        var generatedCount = 0;
        var reusedCount = 0;
        string model = string.Empty;
        double cursor = 0;

        var assetIds = scenes.Where(s => s.NarrationAssetId.HasValue).Select(s => s.NarrationAssetId!.Value).ToList();
        var assets = await _db.Assets.Where(a => assetIds.Contains(a.Id)).ToDictionaryAsync(a => a.Id, ct);

        foreach (var scene in scenes)
        {
            Asset? asset = scene.NarrationAssetId is Guid aid && assets.TryGetValue(aid, out var found) ? found : null;
            var canReuse = !forceRegenerate && asset is not null && _storage.Exists(asset.RelativePath) && asset.DurationSeconds > 0.05 && scene.DurationSeconds > 0.5;

            if (canReuse)
            {
                reusedCount++;
            }
            else
            {
                if (string.IsNullOrWhiteSpace(scene.NarrationExcerpt))
                    throw new ValidationException($"A cena {scene.Number} não possui trecho de narração.");

                var tts = await provider.SynthesizeAsync(new TtsRequest
                {
                    Text = scene.NarrationExcerpt,
                    Language = "pt-BR",
                    VoiceId = isDemo ? null : channel.VoiceId,
                    Speed = channel.VoiceSpeed <= 0 ? 1.0 : channel.VoiceSpeed,
                    Purpose = "narration"
                }, ct);

                if (tts.Audio.Length < 100)
                    throw new ExternalServiceException($"O provedor de voz '{provider.Name}' retornou áudio vazio para a cena {scene.Number}.", retryable: true);

                var relativePath = $"productions/{production.Id}/audio/scene-{scene.Number:00}.{tts.FileExtension}";
                await _storage.SaveAsync(relativePath, tts.Audio, ct);
                var probe = await _probe.ProbeAsync(_storage.GetAbsolutePath(relativePath), ct);
                var audioDuration = probe.Success && probe.DurationSeconds > 0.05
                    ? probe.DurationSeconds
                    : ScenePlanner.EstimateSeconds(scene.NarrationExcerpt, 0);

                if (asset is null)
                {
                    asset = new Asset { Id = Guid.NewGuid(), ProductionId = production.Id, Kind = AssetKind.Narration, CreatedAt = now };
                    _db.Assets.Add(asset);
                    scene.NarrationAssetId = asset.Id;
                }

                asset.ChannelId = channel.Id;
                asset.FileName = Path.GetFileName(relativePath);
                asset.RelativePath = relativePath;
                asset.MimeType = tts.MimeType;
                asset.SizeBytes = tts.Audio.Length;
                asset.DurationSeconds = Math.Round(audioDuration, 3);
                asset.Provider = tts.Provider;
                asset.IsDemo = tts.IsDemo;
                asset.License = tts.License;
                asset.CopyrightNote = isDemo ? "Voz simulada para demonstração (não é uma voz real)." : "Narração sintetizada por IA; nenhuma voz humana foi gravada.";
                asset.Sha256 = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(tts.Audio)).ToLowerInvariant();

                // Pequena folga entre cenas para respiração e transição.
                scene.DurationSeconds = Math.Round(Math.Max(1.2, audioDuration + 0.45), 2);
                scene.UpdatedAt = now;
                totalCost += tts.CostUsd;
                totalChars += scene.NarrationExcerpt.Length;
                if (!string.IsNullOrWhiteSpace(tts.Model)) model = tts.Model;
                generatedCount++;
            }

            scene.StartSeconds = Math.Round(cursor, 2);
            scene.EndSeconds = Math.Round(cursor + scene.DurationSeconds, 2);
            cursor += scene.DurationSeconds;
        }

        production.UpdatedAt = now;
        await _db.SaveChangesAsync(ct);

        return (scenes, new AgentRunOutput
        {
            OutputSummary = $"Narração pronta: {generatedCount} cena(s) gerada(s), {reusedCount} reutilizada(s), duração total {cursor:0.0}s.",
            Provider = provider.Name,
            Model = model,
            CostUsd = totalCost,
            CostQuantity = totalChars,
            CostUnit = "chars",
            CostCategory = CostCategory.Tts
        });
    }
}
