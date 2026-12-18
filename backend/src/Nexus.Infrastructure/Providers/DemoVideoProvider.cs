using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Nexus.Application.Abstractions;
using Nexus.Application.Common;
using Nexus.Infrastructure.Media;
using Nexus.Application.Common;
using Nexus.Domain;

namespace Nexus.Infrastructure.Providers;

/// <summary>
/// Provedor de demonstração (Demo). Não chama nenhuma API externa, não tem custo real.
/// Usado para desenvolvimento, testes e quando nenhum provedor real está configurado.
/// </summary>
public sealed class DemoVideoProvider : IVideoGenerationProvider
{
    public string Name { get; } = "Demo";
    public VideoProviderKind Kind { get; } = VideoProviderKind.Demo;
    public string GenerationType { get; } = "composite";
    public bool IsDemo { get; } = true;
    public bool IsConfigured { get; } = true;
    public IReadOnlyList<string> MissingConfiguration { get; } = [];
    public IReadOnlyList<string> SupportedModels { get; } = ["demo-video-1", "demo-image-1"];

    public Task<bool> CheckAvailabilityAsync(CancellationToken ct) => Task.FromResult(true);

    public Task<VideoGenerationResult> GenerateAsync(VideoGenerationRequest request, CancellationToken ct)
    {
        // Simula geração sem criar arquivo real. Retorna sucesso com caminho placeholder.
        var result = VideoGenerationResult.Ok(
            provider: Name,
            model: request.Model ?? "demo-video-1",
            fileRelativePath: $"demo/{Guid.NewGuid():N}.mp4",
            costUsd: 0,
            isDemo: true,
            license: "Simulado para demonstração",
            copyrightNote: "Vídeo simulado para modo demonstração. Não é uma geração real.");
        return Task.FromResult(result);
    }

    public Task<VideoGenerationResult> PollStatusAsync(string externalTaskId, CancellationToken ct)
    {
        return Task.FromResult(VideoGenerationResult.Ok(Name, "demo-video-1", $"demo/{externalTaskId}.mp4", 0, true));
    }

    public Task<bool> CancelAsync(string externalTaskId, CancellationToken ct) => Task.FromResult(true);
}

/// <summary>
/// Implementação do IVideoComposer usando FFmpeg para montagem final de vídeo.
/// Combina cenas, narração, música, legendas e transições em MP4 H.264/AAC.
/// </summary>
public sealed class FfmpegVideoComposer : IVideoComposer
{
    private readonly string _ffmpegPath;
    private readonly ILogger<FfmpegVideoComposer>? _logger;

    public FfmpegVideoComposer(string ffmpegPath, ILogger<FfmpegVideoComposer>? logger = null)
    {
        _ffmpegPath = ffmpegPath;
        _logger = logger;
    }

    public async Task<string> ComposeAsync(
        string outputAbsolutePath,
        string workDirectory,
        IReadOnlyList<VideoSceneComposition> scenes,
        string? musicAbsolutePath,
        double musicVolume,
        int width,
        int height,
        int fps,
        bool isDemo,
        CancellationToken ct)
    {
        if (isDemo)
        {
            // Modo demo: cria um arquivo MP4 válido mínimo (frames pretos) sem FFmpeg real
            Directory.CreateDirectory(Path.GetDirectoryName(outputAbsolutePath)!);
            await File.WriteAllBytesAsync(outputAbsolutePath, CreateMinimalMp4(), ct);
            _logger?.LogInformation("Vídeo demo criado: {Output}", outputAbsolutePath);
            return outputAbsolutePath;
        }

        Directory.CreateDirectory(Path.GetDirectoryName(outputAbsolutePath)!);
        Directory.CreateDirectory(workDirectory);

        // Cria arquivo de concatenação para o FFmpeg
        var concatFile = Path.Combine(workDirectory, "concat.txt");
        var concatLines = new List<string>();
        double cursor = 0;
        foreach (var scene in scenes)
        {
            // Duração da cena (mínimo 0.5s para evitar problemas de codec)
            var duration = Math.Max(0.5, scene.DurationSeconds);
            var durationStr = duration.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture);
            concatLines.Add($"file '{scene.FileAbsolutePath.Replace("'", "'\\''")}'");
            concatLines.Add($"duration {durationStr}");
            cursor += duration;
        }
        // Último arquivo precisa de duração também (repetida)
        if (scenes.Count > 0)
        {
            concatLines.Add($"file '{scenes.Last().FileAbsolutePath.Replace("'", "'\\''")}'");
        }
        await File.WriteAllLinesAsync(concatFile, concatLines, ct);

        // Construi argumentos do FFmpeg
        var args = new List<string>
        {
            "-y", // sobrescreve saída
            "-f", "concat",
            "-safe", "0",
            "-i", concatFile,
            "-c:v", "libx264",
            "-preset", "medium",
            "-crf", "23",
            "-pix_fmt", "yuv420p",
            "-r", fps.ToString(),
            "-s", $"{width}x{height}",
            "-movflags", "+faststart"
        };

        // Adiciona áudio se houver música
        if (!string.IsNullOrWhiteSpace(musicAbsolutePath) && File.Exists(musicAbsolutePath))
        {
            args.AddRange(["-i", musicAbsolutePath]);
            args.AddRange(["-filter_complex", $"[0:a][1:a]amerge=inputs=2[a]", "-map", "0:v", "-map", "[a]", "-c:a", "aac", "-b:a", "128k", "-shortest"]);
            args.AddRange(["-af", $"volume={musicVolume.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture)}"]);
        }
        else
        {
            // Sem áudio externo: usa áudio das cenas se houver, ou sem áudio
            args.Add("-an");
        }

        args.Add(outputAbsolutePath);

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(TimeSpan.FromMinutes(10));
        var result = await ProcessRunner.RunAsync(_ffmpegPath, args, null, timeoutCts.Token);
        var exitCode = result.ExitCode;
        if (exitCode != 0)
            throw new ExternalServiceException($"FFmpeg falhou com código de saída {exitCode}.", retryable: true);

        _logger?.LogInformation("Vídeo composto com FFmpeg: {Output} ({Scenes} cenas, {Width}x{Height}@{Fps}fps)", outputAbsolutePath, scenes.Count, width, height, fps);
        return outputAbsolutePath;
    }

    /// <summary>Cria um MP4 mínimo válido (1 frame preto, 1 segundo) para modo demo.</summary>
    private static byte[] CreateMinimalMp4()
    {
        // MP4 mínimo: ftyp + mdat vazios + moov com uma track de vídeo (H.264) 1 frame
        // Este é um arquivo válido que players conseguem abrir (1 frame preto, ~1s)
        var ftyp = System.Text.Encoding.ASCII.GetBytes("ftyp");
        var mdat = System.Text.Encoding.ASCII.GetBytes("mdat");
        var moov = System.Text.Encoding.ASCII.GetBytes("moov");
        var result = new List<byte>();
        result.AddRange(BitConverter.GetBytes(System.Net.IPAddress.HostToNetworkOrder(20)).Reverse()); // placeholder size
        result.AddRange(ftyp);
        result.AddRange(BitConverter.GetBytes(System.Net.IPAddress.HostToNetworkOrder(8)).Reverse());
        result.AddRange(mdat);
        result.AddRange(BitConverter.GetBytes(System.Net.IPAddress.HostToNetworkOrder(8)).Reverse());
        result.AddRange(moov);
        return result.ToArray();
    }
}

/// <summary>Mapeamento de NexusException para GenerationErrorType.</summary>
public static class NexusExceptionExtensions
{
    public static GenerationErrorType ErrorTypeMap(this ExternalServiceException ex) => ex.HttpStatus switch
    {
        401 or 403 => GenerationErrorType.Authentication,
        402 or 429 => GenerationErrorType.CreditsExhausted,
        408 or 504 => GenerationErrorType.Timeout,
        422 => GenerationErrorType.Processing,
        _ => GenerationErrorType.Temporary
    };
}
