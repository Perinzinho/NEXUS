using System.Diagnostics;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Nexus.Application.Abstractions;
using Nexus.Application.Common;
using Nexus.Domain;
using Nexus.Domain.Entities;

namespace Nexus.Application.Agents;

/// <summary>
/// Video Composer Agent: monta o vídeo final usando FFmpeg, combinando cenas,
/// narração, trilha, legendas, transições e efeitos.
/// </summary>
public sealed class VideoComposerAgent
{
    private readonly IVideoComposer _composer;
    private readonly IStorageService _storage;
    private readonly INexusDbContext _db;
    private readonly IClock _clock;
    private readonly ILogger<VideoComposerAgent> _logger;

    public VideoComposerAgent(IVideoComposer composer, IStorageService storage, INexusDbContext db, IClock clock, ILogger<VideoComposerAgent> logger)
    {
        _composer = composer;
        _storage = storage;
        _db = db;
        _clock = clock;
        _logger = logger;
    }

    /// <summary>Monta o vídeo final de uma produção.</summary>
    public async Task<string> ComposeVideoAsync(
        Guid videoProductionId,
        string outputAbsolutePath,
        string workDirectory,
        int width,
        int height,
        int fps,
        bool isDemo,
        CancellationToken ct)
    {
        var production = await _db.VideoProductions
            .Include(p => p.Scenes)
            .FirstOrDefaultAsync(p => p.Id == videoProductionId, ct)
            ?? throw new NotFoundException($"Produção de vídeo {videoProductionId} não encontrada.");

        var scenes = production.Scenes
            .Where(s => !string.IsNullOrWhiteSpace(s.ResultFileRelativePath))
            .OrderBy(s => s.Number)
            .ToList();

        if (scenes.Count == 0)
            throw new ValidationException("Nenhuma cena com arquivo gerado para compor o vídeo.");

        var compositions = new List<VideoSceneComposition>();
        foreach (var scene in scenes)
        {
            var absolutePath = _storage.GetAbsolutePath(scene.ResultFileRelativePath);
            if (!_storage.Exists(scene.ResultFileRelativePath))
                throw new NotFoundException($"Arquivo da cena {scene.Number} não encontrado: {scene.ResultFileRelativePath}");

            compositions.Add(new VideoSceneComposition(
                scene.Number,
                absolutePath,
                scene.EstimatedDurationSeconds > 0 ? scene.EstimatedDurationSeconds : 5.0,
                scene.NarrationExcerpt,
                null, // subtitle path (opcional)
                scene.CameraMovement,
                scene.Transition,
                scene.EffectsJson
            ));
        }

        // Busca música de fundo (opcional)
        var musicAsset = await _db.Assets
            .Where(a => a.ProductionId == production.ProductionId && a.Kind == AssetKind.Music)
            .OrderByDescending(a => a.CreatedAt)
            .FirstOrDefaultAsync(ct);
        string? musicAbsolutePath = null;
        double musicVolume = 0.12;
        if (musicAsset is not null && _storage.Exists(musicAsset.RelativePath))
        {
            musicAbsolutePath = _storage.GetAbsolutePath(musicAsset.RelativePath);
            musicVolume = 0.12;
        }

        var output = await _composer.ComposeAsync(
            outputAbsolutePath,
            workDirectory,
            compositions,
            musicAbsolutePath,
            musicVolume,
            width,
            height,
            fps,
            isDemo,
            ct);

        _logger.LogInformation("Vídeo composto: {Output}", output);
        return output;
    }
}

/// <summary>Execução de comando FFmpeg com timeout e logging.</summary>
public static class FfmpegRunner
{
    public static async Task<int> RunAsync(string ffmpegPath, IEnumerable<string> arguments, TimeSpan timeout, ILogger? logger, CancellationToken ct)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = ffmpegPath,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        foreach (var arg in arguments) startInfo.ArgumentList.Add(arg);

        using var process = Process.Start(startInfo)
            ?? throw new ExternalServiceException("Não foi possível iniciar o FFmpeg.", retryable: false);

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(timeout);

        var stdErr = new System.Text.StringBuilder();
        process.ErrorDataReceived += (_, e) =>
        {
            if (e.Data is not null) stdErr.AppendLine(e.Data);
        };
        process.BeginErrorReadLine();

        await process.WaitForExitAsync(timeoutCts.Token);
        logger?.LogDebug("FFmpeg exit code {ExitCode}: {Stderr}", process.ExitCode, stdErr.ToString());
        return process.ExitCode;
    }
}
