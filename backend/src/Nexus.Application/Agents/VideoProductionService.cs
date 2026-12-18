using Microsoft.EntityFrameworkCore;
using Nexus.Application.Abstractions;
using Nexus.Application.Common;
using Nexus.Application.Services;
using Nexus.Domain;
using Nexus.Domain.Entities;

namespace Nexus.Application.Agents;

/// <summary>
/// Video Production Agent: entrega cenas + áudio ao renderizador FFmpeg, registra legendas,
/// prova o arquivo resultante e mantém o registro de vídeo (identificador interno único) da produção.
/// </summary>
public sealed class VideoProductionService
{
    public const int OutputWidth = 1080;
    public const int OutputHeight = 1920;
    public const int OutputFps = 30;

    private readonly INexusDbContext _db;
    private readonly IVideoRenderer _renderer;
    private readonly IMediaProbe _probe;
    private readonly IStorageService _storage;
    private readonly IClock _clock;

    public VideoProductionService(INexusDbContext db, IVideoRenderer renderer, IMediaProbe probe, IStorageService storage, IClock clock)
    {
        _db = db;
        _renderer = renderer;
        _probe = probe;
        _storage = storage;
        _clock = clock;
    }

    public async Task<(Video Video, AgentRunOutput Output)> RenderAsync(Production production, Channel channel, Script script, ContentCategory category, bool isDemo, CancellationToken ct)
    {
        var scenes = await _db.Scenes.Where(s => s.ScriptId == script.Id).OrderBy(s => s.Number).ToListAsync(ct);
        if (scenes.Count == 0) throw new ExternalServiceException("Não há cenas no storyboard para renderizar.", retryable: true);

        var assetIds = scenes.Where(s => s.ImageAssetId.HasValue).Select(s => s.ImageAssetId!.Value)
            .Concat(scenes.Where(s => s.NarrationAssetId.HasValue).Select(s => s.NarrationAssetId!.Value)).Distinct().ToList();
        var assets = await _db.Assets.Where(a => assetIds.Contains(a.Id)).ToDictionaryAsync(a => a.Id, ct);

        var renderScenes = new List<RenderScene>();
        foreach (var scene in scenes)
        {
            if (scene.ImageAssetId is not Guid imgId || !assets.TryGetValue(imgId, out var imageAsset) || !_storage.Exists(imageAsset.RelativePath))
                throw new ExternalServiceException($"A cena {scene.Number} está sem imagem para renderizar.", retryable: true);
            if (scene.NarrationAssetId is not Guid audId || !assets.TryGetValue(audId, out var audioAsset) || !_storage.Exists(audioAsset.RelativePath))
                throw new ExternalServiceException($"A cena {scene.Number} está sem narração para renderizar.", retryable: true);

            renderScenes.Add(new RenderScene
            {
                Number = scene.Number,
                ImageAbsolutePath = _storage.GetAbsolutePath(imageAsset.RelativePath),
                AudioAbsolutePath = _storage.GetAbsolutePath(audioAsset.RelativePath),
                DurationSeconds = scene.DurationSeconds > 0.3 ? scene.DurationSeconds : ScenePlanner.EstimateSeconds(scene.NarrationExcerpt, 0.45),
                NarrationText = scene.NarrationExcerpt,
                CameraMovement = scene.CameraMovement,
                Transition = scene.Transition
            });
        }

        var relativeOutput = $"productions/{production.Id}/output/{production.ReferenceCode}.mp4";
        var absoluteOutput = _storage.GetAbsolutePath(relativeOutput);
        _storage.EnsureDirectory($"productions/{production.Id}/output");
        var workRelative = $"productions/{production.Id}/work/render-{_clock.UtcNow:yyyyMMddHHmmssfff}";
        var workAbsolute = _storage.GetAbsolutePath(workRelative);
        _storage.EnsureDirectory(workRelative);

        // Trilha sonora: biblioteca local licenciada (se existir) ou trilha gerada proceduralmente.
        var libraryTracks = _storage.ListFiles("library/music", ".mp3", ".wav", ".m4a", ".ogg", ".flac");
        MusicMode musicMode;
        string? musicAbsolute = null;
        string musicLicense;
        string musicProvider;
        if (libraryTracks.Count > 0)
        {
            var index = Math.Abs(StableHash(production.ReferenceCode)) % libraryTracks.Count;
            var track = libraryTracks[index];
            musicAbsolute = _storage.GetAbsolutePath(track);
            musicMode = MusicMode.Library;
            musicLicense = "Trilha da biblioteca local do operador (licença declarada em storage/library/music/LICENSES.md)";
            musicProvider = "library";
        }
        else
        {
            musicMode = MusicMode.Generated;
            musicLicense = "Trilha ambiente gerada proceduralmente pelo FFmpeg (sem direitos de terceiros)";
            musicProvider = "ffmpeg-generated";
        }

        var renderResult = await _renderer.RenderAsync(new RenderRequest
        {
            OutputAbsolutePath = absoluteOutput,
            WorkDirectory = workAbsolute,
            Scenes = renderScenes,
            MusicAbsolutePath = musicAbsolute,
            MusicMode = musicMode,
            MusicVolume = channel.MusicVolume <= 0 ? 0.12 : Math.Clamp(channel.MusicVolume, 0, 1),
            IsDemo = isDemo,
            Width = OutputWidth,
            Height = OutputHeight,
            Fps = OutputFps
        }, null, ct);

        if (!File.Exists(absoluteOutput))
            throw new ExternalServiceException("O renderizador não produziu o arquivo de vídeo esperado.", retryable: true);

        var probe = await _probe.ProbeAsync(absoluteOutput, ct);
        if (!probe.Success)
            throw new ExternalServiceException($"O vídeo renderizado não pôde ser lido pelo ffprobe: {probe.Error}", retryable: true);

        var now = _clock.UtcNow;
        var sha = await _storage.ComputeSha256Async(absoluteOutput, ct);
        var size = new FileInfo(absoluteOutput).Length;

        // Registra as legendas como ativos da produção.
        var subtitleAsset = await _db.Assets.FirstOrDefaultAsync(a => a.ProductionId == production.Id && a.Kind == AssetKind.Subtitle, ct);
        if (subtitleAsset is null)
        {
            subtitleAsset = new Asset { ProductionId = production.Id, ChannelId = channel.Id, Kind = AssetKind.Subtitle, CreatedAt = now };
            _db.Assets.Add(subtitleAsset);
        }
        if (!string.IsNullOrWhiteSpace(renderResult.SubtitleSrtPath) && File.Exists(renderResult.SubtitleSrtPath))
        {
            var srtRelative = $"productions/{production.Id}/subtitles/captions.srt";
            var srtBytes = await File.ReadAllBytesAsync(renderResult.SubtitleSrtPath, ct);
            await _storage.SaveAsync(srtRelative, srtBytes, ct);
            subtitleAsset.FileName = "captions.srt";
            subtitleAsset.RelativePath = srtRelative;
            subtitleAsset.MimeType = "application/x-subrip";
            subtitleAsset.SizeBytes = srtBytes.Length;
            subtitleAsset.Provider = "ffmpeg";
            subtitleAsset.IsDemo = isDemo;
            subtitleAsset.License = "Legenda gerada automaticamente a partir da narração";
            subtitleAsset.CopyrightNote = "Gerada pelo NEXUS (sem direitos de terceiros).";
            subtitleAsset.Sha256 = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(srtBytes)).ToLowerInvariant();
        }

        // Registra a trilha usada como ativo (licença/direitos).
        var musicAsset = await _db.Assets.FirstOrDefaultAsync(a => a.ProductionId == production.Id && a.Kind == AssetKind.Music, ct);
        if (musicAsset is null)
        {
            musicAsset = new Asset { ProductionId = production.Id, ChannelId = channel.Id, Kind = AssetKind.Music, CreatedAt = now };
            _db.Assets.Add(musicAsset);
        }
        musicAsset.FileName = musicAbsolute is not null ? Path.GetFileName(musicAbsolute) : "trilha-gerada.wav";
        musicAsset.RelativePath = musicAbsolute is not null ? _storage.ToRelativePath(musicAbsolute) : $"productions/{production.Id}/audio/music-generated.wav";
        musicAsset.MimeType = "audio/mpeg";
        musicAsset.Provider = musicProvider;
        musicAsset.IsDemo = isDemo && musicMode == MusicMode.Generated;
        musicAsset.License = musicLicense;
        musicAsset.CopyrightNote = musicMode == MusicMode.Library ? "Trilha fornecida pelo operador; mantenha a licença documentada." : "Gerada proceduralmente, sem amostras de terceiros.";
        musicAsset.DurationSeconds = renderResult.DurationSeconds;

        // Vídeo: um registro por produção, com identificador interno único e versão incrementada a cada renderização.
        var video = await _db.Videos.FirstOrDefaultAsync(v => v.ProductionId == production.Id, ct);
        if (video is null)
        {
            video = new Video
            {
                ProductionId = production.Id,
                Code = $"VID-{now:yyyyMMdd}-{Guid.NewGuid().ToString("N")[..6].ToUpperInvariant()}",
                Version = 1,
                CreatedAt = now
            };
            _db.Videos.Add(video);
        }
        else
        {
            video.Version++;
        }

        video.ChannelId = channel.Id;
        video.TopicId = production.TopicId;
        video.Category = category;
        video.Title = script.Title;
        video.Description = script.Description;
        video.FileName = Path.GetFileName(absoluteOutput);
        video.RelativePath = relativeOutput;
        video.FileSizeBytes = size;
        video.DurationSeconds = Math.Round(probe.DurationSeconds, 3);
        video.Width = probe.Width;
        video.Height = probe.Height;
        video.Fps = Math.Round(probe.Fps, 2);
        video.Sha256 = sha;
        video.QualityStatus = VideoQualityStatus.Pending;
        video.QualityReportJson = "{}";
        video.QualityScore = 0;
        video.IsDemo = isDemo;

        production.UpdatedAt = now;
        await _db.SaveChangesAsync(ct);

        return (video, new AgentRunOutput
        {
            OutputSummary = $"Vídeo renderizado: {probe.Width}x{probe.Height}, {probe.DurationSeconds:0.0}s, {size / 1024.0 / 1024.0:0.00} MB, código {video.Code}. Trilha: {musicProvider}.",
            Provider = "ffmpeg",
            Model = "libx264/aac"
        });
    }

    private static int StableHash(string text)
    {
        unchecked
        {
            var hash = 23;
            foreach (var ch in text) hash = hash * 31 + ch;
            return hash;
        }
    }
}
