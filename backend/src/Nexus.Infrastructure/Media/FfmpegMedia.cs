using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;
using Nexus.Application.Abstractions;
using Nexus.Application.Common;
using Nexus.Infrastructure.Providers;

namespace Nexus.Infrastructure.Media;

/// <summary>Construtor puro de argumentos FFmpeg (testável sem executar o binário).</summary>
public static class FfmpegArgBuilder
{
    public static string Inv(double value) => value.ToString("0.###", CultureInfo.InvariantCulture);

    /// <summary>Filtro de movimento de câmera (zoompan) para uma cena.</summary>
    public static string BuildZoomPanFilter(string movement, int frames, int width, int height, int fps, string inputLabel = "0:v", string outputLabel = "v")
    {
        var f = Math.Max(1, frames);
        var progress = $"min(on/{f},1)";
        var (z, x, y) = (movement ?? "zoom-in").Trim().ToLowerInvariant() switch
        {
            "zoom-out" => ($"max(1.18-{Inv(0.18 / f)}*on,1.0)", "iw/2-(iw/zoom/2)", "ih/2-(ih/zoom/2)"),
            "pan-left" => ("1.14", $"(iw-iw/zoom)*(1-{progress})", "ih/2-(ih/zoom/2)"),
            "pan-right" => ("1.14", $"(iw-iw/zoom)*{progress}", "ih/2-(ih/zoom/2)"),
            "pan-up" => ("1.14", "iw/2-(iw/zoom/2)", $"(ih-ih/zoom)*(1-{progress})"),
            "pan-down" => ("1.14", "iw/2-(iw/zoom/2)", $"(ih-ih/zoom)*{progress}"),
            _ => ($"min(1.0+{Inv(0.18 / f)}*on,1.18)", "iw/2-(iw/zoom/2)", "ih/2-(ih/zoom/2)")
        };
        return $"[{inputLabel}]scale={width}:{height}:force_original_aspect_ratio=increase,crop={width}:{height},zoompan=z='{z}':x='{x}':y='{y}':d={f}:s={width}x{height}:fps={fps},format=yuv420p,setsar=1[{outputLabel}]";
    }

    public static List<string> BuildSceneVideoArgs(string imagePath, string outputPath, string movement, double durationSeconds, int width, int height, int fps, int crf = 19)
    {
        var frames = Math.Max(1, (int)Math.Round(durationSeconds * fps));
        var filter = BuildZoomPanFilter(movement, frames, width, height, fps);
        return
        [
            "-y", "-hide_banner", "-loglevel", "error",
            "-i", imagePath,
            "-filter_complex", filter,
            "-map", "[v]",
            "-frames:v", frames.ToString(CultureInfo.InvariantCulture),
            "-c:v", "libx264", "-preset", "veryfast", "-crf", crf.ToString(CultureInfo.InvariantCulture),
            "-pix_fmt", "yuv420p", "-r", fps.ToString(CultureInfo.InvariantCulture),
            "-an", outputPath
        ];
    }

    /// <summary>Normaliza a narração da cena para exatamente a duração da cena (silêncio no final, corte se exceder).</summary>
    public static List<string> BuildSceneAudioArgs(string audioPath, string outputPath, double durationSeconds)
    {
        var dur = Inv(durationSeconds);
        return
        [
            "-y", "-hide_banner", "-loglevel", "error",
            "-i", audioPath,
            "-af", $"aresample=48000,aformat=sample_fmts=s16:channel_layouts=stereo,apad,atrim=0:{dur},asetpts=PTS-STARTPTS",
            "-c:a", "pcm_s16le", "-ar", "48000", "-ac", "2", outputPath
        ];
    }

    /// <summary>Trilha ambiente gerada proceduralmente (drone harmônico suave) sem amostras de terceiros.</summary>
    public static List<string> BuildGeneratedMusicArgs(string outputPath, double totalSeconds)
    {
        var d = Inv(totalSeconds);
        var fadeOutStart = Inv(Math.Max(0, totalSeconds - 2.0));
        return
        [
            "-y", "-hide_banner", "-loglevel", "error",
            "-f", "lavfi", "-i", $"sine=f=110:d={d}:r=48000",
            "-f", "lavfi", "-i", $"sine=f=164.81:d={d}:r=48000",
            "-f", "lavfi", "-i", $"sine=f=220:d={d}:r=48000",
            "-filter_complex", $"[0:a][1:a][2:a]amix=inputs=3:duration=shortest:normalize=0,volume=0.22,lowpass=f=800,afade=t=in:st=0:d=1.5,afade=t=out:st={fadeOutStart}:d=2,aecho=0.8:0.6:140:0.25,aformat=channel_layouts=stereo[m]",
            "-map", "[m]", "-c:a", "pcm_s16le", "-ar", "48000", "-ac", "2", outputPath
        ];
    }

    /// <summary>Montagem final: concatena vídeo e narração, mistura trilha, queima legendas e exporta MP4 H.264/AAC.</summary>
    public static List<string> BuildFinalArgs(string clipsListFile, string narrationListFile, string? musicFile, string? subtitleAssFile, string outputPath, double totalSeconds, double musicVolume, int fps, string preset, int crf)
    {
        var args = new List<string> { "-y", "-hide_banner", "-loglevel", "error", "-f", "concat", "-safe", "0", "-i", clipsListFile, "-f", "concat", "-safe", "0", "-i", narrationListFile };
        var hasMusic = !string.IsNullOrWhiteSpace(musicFile);
        if (hasMusic) { args.Add("-i"); args.Add(musicFile!); }

        var videoChain = string.IsNullOrWhiteSpace(subtitleAssFile)
            ? "[0:v]setsar=1[v]"
            : $"[0:v]subtitles=filename={subtitleAssFile}:original_size=1080x1920,setsar=1[v]";
        string audioChain = hasMusic
            ? $"[1:a]volume=1.0[voice];[{2}:a]volume={Inv(Math.Clamp(musicVolume, 0, 1))}[mus];[voice][mus]amix=inputs=2:duration=first:normalize=0[a]"
            : "[1:a]anull[a]";
        args.Add("-filter_complex");
        args.Add(videoChain + ";" + audioChain);
        args.Add("-map"); args.Add("[v]");
        args.Add("-map"); args.Add("[a]");
        args.Add("-c:v"); args.Add("libx264");
        args.Add("-preset"); args.Add(preset);
        args.Add("-crf"); args.Add(crf.ToString(CultureInfo.InvariantCulture));
        args.Add("-profile:v"); args.Add("high");
        args.Add("-pix_fmt"); args.Add("yuv420p");
        args.Add("-r"); args.Add(fps.ToString(CultureInfo.InvariantCulture));
        args.Add("-c:a"); args.Add("aac");
        args.Add("-b:a"); args.Add("192k");
        args.Add("-ar"); args.Add("48000");
        args.Add("-ac"); args.Add("2");
        args.Add("-t"); args.Add(Inv(totalSeconds));
        args.Add("-movflags"); args.Add("+faststart");
        args.Add(outputPath);
        return args;
    }
}

internal static class ProcessRunner
{
    public sealed record ProcessResult(int ExitCode, string StdOut, string StdErr);

    public static async Task<ProcessResult> RunAsync(string fileName, IReadOnlyList<string> arguments, string? workingDirectory, CancellationToken ct)
    {
        var psi = new ProcessStartInfo
        {
            FileName = fileName,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        if (!string.IsNullOrWhiteSpace(workingDirectory)) psi.WorkingDirectory = workingDirectory;
        foreach (var arg in arguments) psi.ArgumentList.Add(arg);

        using var process = new Process { StartInfo = psi };
        var stdout = new StringBuilder();
        var stderr = new StringBuilder();
        process.OutputDataReceived += (_, e) => { if (e.Data is not null) lock (stdout) stdout.AppendLine(e.Data); };
        process.ErrorDataReceived += (_, e) => { if (e.Data is not null) lock (stderr) stderr.AppendLine(e.Data); };

        try { process.Start(); }
        catch (System.ComponentModel.Win32Exception ex)
        {
            throw new ExternalServiceException($"Não foi possível executar '{fileName}'. Verifique se o FFmpeg está instalado e configurado em FFMPEG_PATH/FFPROBE_PATH (ou no PATH). Detalhe: {ex.Message}", retryable: true, inner: ex);
        }
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        try
        {
            await process.WaitForExitAsync(ct);
        }
        catch (OperationCanceledException)
        {
            try { if (!process.HasExited) process.Kill(entireProcessTree: true); } catch { /* ignore */ }
            throw;
        }
        return new ProcessResult(process.ExitCode, stdout.ToString(), stderr.ToString());
    }
}

public sealed class FfmpegTools
{
    public string FfmpegPath { get; }
    public string FfprobePath { get; }
    public string SubtitleFont { get; }

    public FfmpegTools(string? ffmpegPath, string? ffprobePath, string? subtitleFont)
    {
        FfmpegPath = string.IsNullOrWhiteSpace(ffmpegPath) ? "ffmpeg" : ffmpegPath;
        FfprobePath = string.IsNullOrWhiteSpace(ffprobePath) ? "ffprobe" : ffprobePath;
        SubtitleFont = string.IsNullOrWhiteSpace(subtitleFont) ? "Arial" : subtitleFont;
    }

    public static FfmpegTools FromEnvironment(ProviderEnvironment env)
        => new(env.Get("FFMPEG_PATH"), env.Get("FFPROBE_PATH"), env.Get("SUBTITLE_FONT"));
}

/// <summary>Renderizador FFmpeg: cenas (imagem + zoompan + narração sincronizada) → montagem final com legendas e trilha.</summary>
public sealed class FfmpegRenderer : IVideoRenderer
{
    private readonly FfmpegTools _tools;
    private readonly ILogger<FfmpegRenderer> _logger;

    public FfmpegRenderer(FfmpegTools tools, ILogger<FfmpegRenderer> logger)
    {
        _tools = tools;
        _logger = logger;
    }

    public async Task<RenderResult> RenderAsync(RenderRequest request, IProgress<int>? progress, CancellationToken ct)
    {
        if (request.Scenes.Count == 0) throw new ValidationException("Nenhuma cena para renderizar.");
        var work = request.WorkDirectory;
        Directory.CreateDirectory(work);
        Directory.CreateDirectory(Path.GetDirectoryName(request.OutputAbsolutePath)!);
        var steps = new List<string>();
        var total = request.Scenes.Sum(s => s.DurationSeconds);
        var sceneCount = request.Scenes.Count;

        // 1) Cenas: clipes de vídeo + áudio normalizado.
        var clipNames = new List<string>();
        var audioNames = new List<string>();
        var cursor = 0.0;
        var cues = new List<Application.Media.SubtitleCue>();
        for (var i = 0; i < sceneCount; i++)
        {
            ct.ThrowIfCancellationRequested();
            var scene = request.Scenes[i];
            var frameCount = Math.Max(1, (int)Math.Round(scene.DurationSeconds * request.Fps));
            var exactDuration = frameCount / (double)request.Fps;
            var clipName = $"clip-{scene.Number:00}.mp4";
            var audioName = $"audio-{scene.Number:00}.wav";
            var imageCopy = $"img-{scene.Number:00}{Path.GetExtension(scene.ImageAbsolutePath)}";
            var audioCopy = $"nar-{scene.Number:00}{Path.GetExtension(scene.AudioAbsolutePath)}";
            File.Copy(scene.ImageAbsolutePath, Path.Combine(work, imageCopy), overwrite: true);
            File.Copy(scene.AudioAbsolutePath, Path.Combine(work, audioCopy), overwrite: true);

            var videoArgs = FfmpegArgBuilder.BuildSceneVideoArgs(imageCopy, clipName, scene.CameraMovement, scene.DurationSeconds, request.Width, request.Height, request.Fps, request.Crf);
            var videoResult = await ProcessRunner.RunAsync(_tools.FfmpegPath, videoArgs, work, ct);
            if (videoResult.ExitCode != 0) throw new ExternalServiceException($"FFmpeg falhou ao renderizar a cena {scene.Number}: {Tail(videoResult.StdErr)}", retryable: true);

            var audioArgs = FfmpegArgBuilder.BuildSceneAudioArgs(audioCopy, audioName, exactDuration);
            var audioResult = await ProcessRunner.RunAsync(_tools.FfmpegPath, audioArgs, work, ct);
            if (audioResult.ExitCode != 0) throw new ExternalServiceException($"FFmpeg falhou ao preparar o áudio da cena {scene.Number}: {Tail(audioResult.StdErr)}", retryable: true);

            clipNames.Add(clipName);
            audioNames.Add(audioName);

            // Legendas com tempos exatos das cenas renderizadas.
            var chunks = Application.Media.SubtitleBuilder.ChunkText(scene.NarrationText);
            if (chunks.Count > 0)
            {
                var totalChars = chunks.Sum(c => Math.Max(1, c.Length));
                var localCursor = cursor;
                for (var c = 0; c < chunks.Count; c++)
                {
                    var share = Math.Max(1, chunks[c].Length) / (double)totalChars;
                    var chunkDuration = Math.Max(0.35, exactDuration * share);
                    var cueEnd = c == chunks.Count - 1 ? cursor + exactDuration : Math.Min(cursor + exactDuration, localCursor + chunkDuration);
                    if (cueEnd <= localCursor) cueEnd = Math.Min(cursor + exactDuration, localCursor + 0.35);
                    cues.Add(new Application.Media.SubtitleCue(cues.Count + 1, Math.Round(localCursor, 3), Math.Round(cueEnd, 3), chunks[c]));
                    localCursor = cueEnd;
                }
            }
            cursor += exactDuration;
            progress?.Report(5 + (int)(65.0 * (i + 1) / sceneCount));
            steps.Add($"Cena {scene.Number}: {exactDuration:0.00}s ({scene.CameraMovement})");
        }
        total = cursor;

        // 2) Legendas (SRT + ASS).
        var srtPath = Path.Combine(work, "captions.srt");
        var assName = "captions.ass";
        var assPath = Path.Combine(work, assName);
        await File.WriteAllTextAsync(srtPath, Application.Media.SubtitleBuilder.BuildSrt(cues), new UTF8Encoding(false), ct);
        await File.WriteAllTextAsync(assPath, Application.Media.SubtitleBuilder.BuildAss(cues, fontName: _tools.SubtitleFont, width: request.Width, height: request.Height), new UTF8Encoding(false), ct);
        progress?.Report(75);

        // 3) Listas de concatenação (caminhos relativos ao diretório de trabalho).
        var clipsList = "clips.txt";
        var audioList = "audios.txt";
        await File.WriteAllTextAsync(Path.Combine(work, clipsList), string.Join("\n", clipNames.Select(n => $"file '{n}'")) + "\n", new UTF8Encoding(false), ct);
        await File.WriteAllTextAsync(Path.Combine(work, audioList), string.Join("\n", audioNames.Select(n => $"file '{n}'")) + "\n", new UTF8Encoding(false), ct);

        // 4) Trilha sonora.
        string? musicFile = null;
        var musicLicense = "Sem trilha sonora";
        var musicProvider = "none";
        var musicIsDemo = false;
        if (request.MusicMode == MusicMode.Library && !string.IsNullOrWhiteSpace(request.MusicAbsolutePath) && File.Exists(request.MusicAbsolutePath))
        {
            var ext = Path.GetExtension(request.MusicAbsolutePath);
            musicFile = "music" + (string.IsNullOrWhiteSpace(ext) ? ".mp3" : ext);
            File.Copy(request.MusicAbsolutePath, Path.Combine(work, musicFile), overwrite: true);
            musicLicense = "Trilha da biblioteca local do operador (licença declarada pelo operador)";
            musicProvider = "library";
        }
        else if (request.MusicMode != MusicMode.None)
        {
            musicFile = "music-generated.wav";
            var musicArgs = FfmpegArgBuilder.BuildGeneratedMusicArgs(musicFile, total);
            var musicResult = await ProcessRunner.RunAsync(_tools.FfmpegPath, musicArgs, work, ct);
            if (musicResult.ExitCode != 0) throw new ExternalServiceException($"FFmpeg falhou ao gerar a trilha: {Tail(musicResult.StdErr)}", retryable: true);
            musicLicense = "Trilha ambiente gerada proceduralmente pelo FFmpeg (sem direitos de terceiros)";
            musicProvider = "ffmpeg-generated";
            musicIsDemo = request.IsDemo;
        }
        progress?.Report(82);

        // 5) Montagem final.
        var outputName = "output.mp4";
        var finalArgs = FfmpegArgBuilder.BuildFinalArgs(clipsList, audioList, musicFile, assName, outputName, total, request.MusicVolume, request.Fps, request.Preset, request.Crf);
        var finalResult = await ProcessRunner.RunAsync(_tools.FfmpegPath, finalArgs, work, ct);
        if (finalResult.ExitCode != 0) throw new ExternalServiceException($"FFmpeg falhou na montagem final: {Tail(finalResult.StdErr)}", retryable: true);
        File.Copy(Path.Combine(work, outputName), request.OutputAbsolutePath, overwrite: true);
        progress?.Report(100);
        steps.Add($"Montagem final: {request.Width}x{request.Height}@{request.Fps}fps, {cues.Count} bloco(s) de legenda, trilha: {musicProvider}");

        _logger.LogInformation("Vídeo renderizado em {Output} ({Duration:0.00}s, {Scenes} cenas)", request.OutputAbsolutePath, total, sceneCount);
        return new RenderResult
        {
            OutputPath = request.OutputAbsolutePath,
            SubtitleSrtPath = srtPath,
            SubtitleAssPath = assPath,
            DurationSeconds = total,
            MusicLicense = musicLicense,
            MusicProvider = musicProvider,
            MusicIsDemo = musicIsDemo,
            Steps = steps
        };
    }

    private static string Tail(string text, int max = 500)
    {
        var trimmed = text.Trim();
        return trimmed.Length <= max ? trimmed : trimmed[^max..];
    }
}

/// <summary>Análise técnica do vídeo com ffprobe/ffmpeg: streams, duração, volume médio e quadros pretos.</summary>
public sealed class FfmpegProbe : IMediaProbe
{
    private static readonly Regex MeanVolumeRegex = new(@"mean_volume:\s*(-?[\d.]+)\s*dB", RegexOptions.Compiled);
    private static readonly Regex BlackDurationRegex = new(@"black_duration:\s*([\d.]+)", RegexOptions.Compiled);
    private readonly FfmpegTools _tools;

    public FfmpegProbe(FfmpegTools tools) => _tools = tools;

    public async Task<MediaInfo> ProbeAsync(string absolutePath, CancellationToken ct)
    {
        if (!File.Exists(absolutePath)) return new MediaInfo { Success = false, Error = "Arquivo não encontrado." };
        try
        {
            var probeArgs = new List<string> { "-v", "error", "-print_format", "json", "-show_format", "-show_streams", absolutePath };
            var probe = await ProcessRunner.RunAsync(_tools.FfprobePath, probeArgs, null, ct);
            if (probe.ExitCode != 0) return new MediaInfo { Success = false, Error = $"ffprobe falhou: {probe.StdErr.Trim()}" };

            var info = new MediaInfo { Success = true, SizeBytes = new FileInfo(absolutePath).Length };
            using (var doc = JsonDocument.Parse(probe.StdOut))
            {
                var root = doc.RootElement;
                if (root.TryGetProperty("format", out var format))
                {
                    info = info with
                    {
                        FormatName = format.TryGetProperty("format_name", out var fn) ? fn.GetString() ?? string.Empty : string.Empty,
                        DurationSeconds = format.TryGetProperty("duration", out var d) && double.TryParse(d.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var dv) ? dv : 0,
                        BitRate = format.TryGetProperty("bit_rate", out var br) && long.TryParse(br.GetString(), out var brv) ? brv : 0,
                        SizeBytes = format.TryGetProperty("size", out var sz) && long.TryParse(sz.GetString(), out var szv) ? szv : new FileInfo(absolutePath).Length
                    };
                }
                if (root.TryGetProperty("streams", out var streams))
                {
                    foreach (var stream in streams.EnumerateArray())
                    {
                        var codecType = stream.TryGetProperty("codec_type", out var ctEl) ? ctEl.GetString() : null;
                        if (codecType == "video" && !info.HasVideo)
                        {
                            var fpsText = stream.TryGetProperty("avg_frame_rate", out var afr) ? afr.GetString() : null;
                            if (string.IsNullOrWhiteSpace(fpsText) || fpsText == "0/0") fpsText = stream.TryGetProperty("r_frame_rate", out var rfr) ? rfr.GetString() : null;
                            info = info with
                            {
                                HasVideo = true,
                                VideoCodec = stream.TryGetProperty("codec_name", out var cn) ? cn.GetString() ?? string.Empty : string.Empty,
                                Width = stream.TryGetProperty("width", out var w) ? w.GetInt32() : 0,
                                Height = stream.TryGetProperty("height", out var h) ? h.GetInt32() : 0,
                                Fps = ParseFraction(fpsText)
                            };
                        }
                        else if (codecType == "audio" && !info.HasAudio)
                        {
                            info = info with
                            {
                                HasAudio = true,
                                AudioCodec = stream.TryGetProperty("codec_name", out var ac) ? ac.GetString() ?? string.Empty : string.Empty
                            };
                        }
                    }
                }
            }

            if (info.HasAudio)
            {
                var volArgs = new List<string> { "-hide_banner", "-nostats", "-i", absolutePath, "-map", "0:a:0", "-af", "volumedetect", "-f", "null", "-" };
                var vol = await ProcessRunner.RunAsync(_tools.FfmpegPath, volArgs, null, ct);
                var match = MeanVolumeRegex.Match(vol.StdErr);
                if (match.Success && double.TryParse(match.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var meanDb))
                    info = info with { MeanVolumeDb = meanDb };
            }

            if (info.HasVideo)
            {
                var blackArgs = new List<string> { "-hide_banner", "-nostats", "-i", absolutePath, "-an", "-vf", "blackdetect=d=0.1:pix_th=0.10", "-f", "null", "-" };
                var black = await ProcessRunner.RunAsync(_tools.FfmpegPath, blackArgs, null, ct);
                double blackSum = 0;
                foreach (Match m in BlackDurationRegex.Matches(black.StdErr))
                    if (double.TryParse(m.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var bd)) blackSum += bd;
                info = info with { BlackDurationSeconds = blackSum };
            }
            return info;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            return new MediaInfo { Success = false, Error = ex.Message };
        }
    }

    private static double ParseFraction(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return 0;
        var parts = text.Split('/');
        if (parts.Length == 2 && double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var a) && double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var b) && b != 0)
            return a / b;
        return double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : 0;
    }
}
