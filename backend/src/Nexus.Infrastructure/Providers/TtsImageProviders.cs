using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Nexus.Application.Abstractions;
using Nexus.Application.Common;
using Nexus.Domain;
using SkiaSharp;

namespace Nexus.Infrastructure.Providers;

// ============================ TTS ============================

/// <summary>TTS da OpenAI (ou compatível): /audio/speech — vozes sintéticas oficiais.</summary>
public sealed class OpenAiTtsProvider : ITtsProvider
{
    public const string HttpClientName = "tts";
    private readonly IHttpClientFactory _httpFactory;
    private readonly ProviderEnvironment _env;

    public OpenAiTtsProvider(IHttpClientFactory httpFactory, ProviderEnvironment env)
    {
        _httpFactory = httpFactory;
        _env = env;
    }

    public string Name => "openai";
    public bool IsDemo => false;
    public bool IsConfigured => !string.IsNullOrWhiteSpace(_env.OpenAiApiKey);
    public IReadOnlyList<string> MissingConfiguration => IsConfigured ? [] : ["OPENAI_API_KEY"];

    public async Task<TtsResult> SynthesizeAsync(TtsRequest request, CancellationToken ct)
    {
        if (!IsConfigured) throw new ProviderNotConfiguredException("OpenAI TTS", MissingConfiguration);
        var client = _httpFactory.CreateClient(HttpClientName);
        var voice = string.IsNullOrWhiteSpace(request.VoiceId) ? _env.OpenAiTtsVoice : request.VoiceId!;
        var payload = new Dictionary<string, object?>
        {
            ["model"] = _env.OpenAiTtsModel,
            ["input"] = request.Text,
            ["voice"] = voice,
            ["response_format"] = "mp3",
            ["speed"] = Math.Clamp(request.Speed, 0.25, 4.0)
        };
        using var httpRequest = new HttpRequestMessage(HttpMethod.Post, $"{_env.OpenAiBaseUrl}/audio/speech");
        httpRequest.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _env.OpenAiApiKey);
        httpRequest.Content = HttpHelpers.JsonContent(payload);
        HttpResponseMessage response;
        try { response = await client.SendAsync(httpRequest, ct); }
        catch (HttpRequestException ex) { throw new ExternalServiceException($"OpenAI TTS: falha de rede — {ex.Message}", retryable: true, inner: ex); }
        catch (TaskCanceledException ex) when (!ct.IsCancellationRequested) { throw new ExternalServiceException("OpenAI TTS: tempo limite excedido.", retryable: true, inner: ex); }

        using (response)
        {
            if (!response.IsSuccessStatusCode)
            {
                var err = await response.Content.ReadAsStringAsync(ct);
                var retryable = (int)response.StatusCode >= 500 || (int)response.StatusCode == 429;
                throw new ExternalServiceException($"OpenAI TTS: HTTP {(int)response.StatusCode} — {TextAnalysis.Truncate(err, 300)}", retryable, (int)response.StatusCode);
            }
            var audio = await response.Content.ReadAsByteArrayAsync(ct);
            var cost = Math.Round(request.Text.Length / 1000m * _env.OpenAiTtsPricePer1KChars, 6);
            return new TtsResult
            {
                Audio = audio,
                MimeType = "audio/mpeg",
                FileExtension = "mp3",
                Provider = Name,
                Model = _env.OpenAiTtsModel,
                CostUsd = cost,
                License = "Voz sintetizada por IA (OpenAI TTS) — narração artificial, não é voz humana",
                VoiceIdUsed = voice
            };
        }
    }
}

/// <summary>TTS ElevenLabs (vozes sintéticas licenciadas pela plataforma).</summary>
public sealed class ElevenLabsTtsProvider : ITtsProvider
{
    private readonly IHttpClientFactory _httpFactory;
    private readonly ProviderEnvironment _env;

    public ElevenLabsTtsProvider(IHttpClientFactory httpFactory, ProviderEnvironment env)
    {
        _httpFactory = httpFactory;
        _env = env;
    }

    public string Name => "elevenlabs";
    public bool IsDemo => false;
    public bool IsConfigured => !string.IsNullOrWhiteSpace(_env.ElevenLabsApiKey);
    public IReadOnlyList<string> MissingConfiguration => IsConfigured ? [] : ["ELEVENLABS_API_KEY"];

    public async Task<TtsResult> SynthesizeAsync(TtsRequest request, CancellationToken ct)
    {
        if (!IsConfigured) throw new ProviderNotConfiguredException("ElevenLabs", MissingConfiguration);
        var client = _httpFactory.CreateClient(OpenAiTtsProvider.HttpClientName);
        var voice = string.IsNullOrWhiteSpace(request.VoiceId) ? _env.ElevenLabsVoiceId : request.VoiceId!;
        var payload = new Dictionary<string, object?>
        {
            ["text"] = request.Text,
            ["model_id"] = _env.ElevenLabsModel,
            ["language_code"] = request.Language,
            ["voice_settings"] = new { stability = 0.5, similarity_boost = 0.75, speed = Math.Clamp(request.Speed, 0.7, 1.2) }
        };
        using var httpRequest = new HttpRequestMessage(HttpMethod.Post, $"{_env.ElevenLabsBaseUrl}/v1/text-to-speech/{Uri.EscapeDataString(voice)}?output_format=mp3_44100_128");
        httpRequest.Headers.Add("xi-api-key", _env.ElevenLabsApiKey);
        httpRequest.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("audio/mpeg"));
        httpRequest.Content = HttpHelpers.JsonContent(payload);
        HttpResponseMessage response;
        try { response = await client.SendAsync(httpRequest, ct); }
        catch (HttpRequestException ex) { throw new ExternalServiceException($"ElevenLabs: falha de rede — {ex.Message}", retryable: true, inner: ex); }
        catch (TaskCanceledException ex) when (!ct.IsCancellationRequested) { throw new ExternalServiceException("ElevenLabs: tempo limite excedido.", retryable: true, inner: ex); }

        using (response)
        {
            if (!response.IsSuccessStatusCode)
            {
                var err = await response.Content.ReadAsStringAsync(ct);
                var retryable = (int)response.StatusCode >= 500 || (int)response.StatusCode == 429;
                throw new ExternalServiceException($"ElevenLabs: HTTP {(int)response.StatusCode} — {TextAnalysis.Truncate(err, 300)}", retryable, (int)response.StatusCode);
            }
            var audio = await response.Content.ReadAsByteArrayAsync(ct);
            var cost = Math.Round(request.Text.Length / 1000m * _env.ElevenLabsPricePer1KChars, 6);
            return new TtsResult
            {
                Audio = audio,
                MimeType = "audio/mpeg",
                FileExtension = "mp3",
                Provider = Name,
                Model = _env.ElevenLabsModel,
                CostUsd = cost,
                License = "Voz sintetizada por IA (ElevenLabs) — narração artificial, não é voz humana",
                VoiceIdUsed = voice
            };
        }
    }
}

/// <summary>
/// Voz SIMULADA do modo demonstração: gera um WAV de tons modulados (sem voz humana e sem chamadas externas),
/// com duração proporcional ao texto para exercitar toda a sincronização do pipeline.
/// </summary>
public sealed class DemoSpeechTtsProvider : ITtsProvider
{
    public string Name => "demo";
    public bool IsDemo => true;
    public bool IsConfigured => true;
    public IReadOnlyList<string> MissingConfiguration => [];

    public Task<TtsResult> SynthesizeAsync(TtsRequest request, CancellationToken ct)
    {
        var bytes = BuildSimulatedSpeechWav(request.Text, request.Speed <= 0 ? 1.0 : request.Speed);
        return Task.FromResult(new TtsResult
        {
            Audio = bytes,
            MimeType = "audio/wav",
            FileExtension = "wav",
            Provider = Name,
            Model = "tom-simulado",
            CostUsd = 0m,
            IsDemo = true,
            License = "SIMULADO (modo demonstração) — tom gerado proceduralmente, sem voz real",
            VoiceIdUsed = "demo-tone"
        });
    }

    public static byte[] BuildSimulatedSpeechWav(string text, double speed = 1.0)
    {
        const int sampleRate = 22050;
        var words = text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length;
        var seconds = Math.Clamp(words / 2.4 / Math.Max(0.5, speed) + 0.35, 0.8, 40.0);
        var samples = (int)(seconds * sampleRate);
        var data = new byte[samples * 2];
        var seed = 17;
        foreach (var ch in text) seed = unchecked(seed * 31 + ch);
        var random = new Random(Math.Abs(seed));
        var baseFreq = 150 + Math.Abs(seed % 60);
        double phase = 0;
        // "Sílabas" de ~0,22s com envelope suave, pausa entre palavras e leve variação de tom.
        var syllableSamples = (int)(0.22 * sampleRate);
        for (var i = 0; i < samples; i++)
        {
            var posInSyllable = i % syllableSamples;
            var syllableIndex = i / syllableSamples;
            var t = i / (double)sampleRate;
            var inWord = (syllableIndex % 5) != 4; // pausa curta a cada 5 sílabas
            double envelope = 0;
            if (inWord)
            {
                var p = posInSyllable / (double)syllableSamples;
                envelope = Math.Sin(Math.PI * p);
                envelope *= envelope;
            }
            var freq = baseFreq * (1.0 + 0.08 * Math.Sin(syllableIndex * 1.7 + random.NextDouble() * 0.2));
            phase += 2 * Math.PI * freq / sampleRate;
            var carrier = Math.Sin(phase) * 0.6 + Math.Sin(phase * 2.0) * 0.2 + Math.Sin(phase * 3.0) * 0.08;
            var breath = (random.NextDouble() * 2 - 1) * 0.04;
            var sample = (short)(Math.Clamp((carrier * envelope * 0.32 + breath * envelope), -1, 1) * short.MaxValue);
            data[i * 2] = (byte)(sample & 0xFF);
            data[i * 2 + 1] = (byte)((sample >> 8) & 0xFF);
            _ = t;
        }
        return WrapWav(data, sampleRate, 1, 16);
    }

    public static byte[] WrapWav(byte[] pcmData, int sampleRate, int channels, int bitsPerSample)
    {
        using var ms = new MemoryStream();
        using var w = new BinaryWriter(ms, Encoding.ASCII, leaveOpen: true);
        var byteRate = sampleRate * channels * bitsPerSample / 8;
        var blockAlign = channels * bitsPerSample / 8;
        w.Write(Encoding.ASCII.GetBytes("RIFF"));
        w.Write(36 + pcmData.Length);
        w.Write(Encoding.ASCII.GetBytes("WAVE"));
        w.Write(Encoding.ASCII.GetBytes("fmt "));
        w.Write(16);
        w.Write((short)1);
        w.Write((short)channels);
        w.Write(sampleRate);
        w.Write(byteRate);
        w.Write((short)blockAlign);
        w.Write((short)bitsPerSample);
        w.Write(Encoding.ASCII.GetBytes("data"));
        w.Write(pcmData.Length);
        w.Write(pcmData);
        w.Flush();
        return ms.ToArray();
    }
}

public sealed class TtsRouter : ITtsRouter
{
    private readonly IReadOnlyList<ITtsProvider> _providers;
    private readonly ProviderEnvironment _env;

    public TtsRouter(IEnumerable<ITtsProvider> providers, ProviderEnvironment env)
    {
        _providers = providers.ToList();
        _env = env;
    }

    public ITtsProvider Resolve(string? preferred)
    {
        if (!string.IsNullOrWhiteSpace(preferred) && preferred != "auto")
        {
            var named = Find(preferred) ?? throw new ProviderNotConfiguredException(preferred, [$"provedor de voz '{preferred}' não existe (use openai, elevenlabs, demo ou auto)"]);
            if (!named.IsConfigured) throw new ProviderNotConfiguredException($"TTS {named.Name}", named.MissingConfiguration);
            return named;
        }
        var global = _env.TtsProvider;
        var order = global != "auto" ? new[] { global } : new[] { "elevenlabs", "openai" };
        foreach (var name in order)
        {
            var p = Find(name);
            if (p is not null && p.IsConfigured) return p;
        }
        var missing = new List<string>();
        foreach (var name in order)
        {
            var p = Find(name);
            if (p is not null) missing.AddRange(p.MissingConfiguration);
        }
        throw new ProviderNotConfiguredException("TTS", missing.Distinct().ToList());
    }

    public IReadOnlyList<ProviderStatus> GetStatuses() =>
        _providers.Select(p => new ProviderStatus("tts", p.Name, p.IsConfigured, p.MissingConfiguration, p.IsDemo)).ToList();

    private ITtsProvider? Find(string name) => _providers.FirstOrDefault(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
}

// ============================ IMAGENS ============================

/// <summary>Geração de imagens via API de imagens da OpenAI (prompts originais, sem cópia de obras protegidas).</summary>
public sealed class OpenAiImageProvider : IImageProvider
{
    public const string HttpClientName = "image";
    private readonly IHttpClientFactory _httpFactory;
    private readonly ProviderEnvironment _env;

    public OpenAiImageProvider(IHttpClientFactory httpFactory, ProviderEnvironment env)
    {
        _httpFactory = httpFactory;
        _env = env;
    }

    public string Name => "openai";
    public bool IsDemo => false;
    public bool IsConfigured => !string.IsNullOrWhiteSpace(_env.OpenAiApiKey);
    public IReadOnlyList<string> MissingConfiguration => IsConfigured ? [] : ["OPENAI_API_KEY"];

    public async Task<ImageResult> GenerateAsync(ImageRequest request, CancellationToken ct)
    {
        if (!IsConfigured) throw new ProviderNotConfiguredException("OpenAI Images", MissingConfiguration);
        var client = _httpFactory.CreateClient(HttpClientName);
        var payload = new Dictionary<string, object?>
        {
            ["model"] = _env.OpenAiImageModel,
            ["prompt"] = request.Prompt,
            ["size"] = _env.OpenAiImageSize,
            ["n"] = 1
        };
        using var httpRequest = new HttpRequestMessage(HttpMethod.Post, $"{_env.OpenAiBaseUrl}/images/generations");
        httpRequest.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _env.OpenAiApiKey);
        httpRequest.Content = HttpHelpers.JsonContent(payload);
        HttpResponseMessage response;
        try { response = await client.SendAsync(httpRequest, ct); }
        catch (HttpRequestException ex) { throw new ExternalServiceException($"OpenAI Images: falha de rede — {ex.Message}", retryable: true, inner: ex); }
        catch (TaskCanceledException ex) when (!ct.IsCancellationRequested) { throw new ExternalServiceException("OpenAI Images: tempo limite excedido.", retryable: true, inner: ex); }

        using (response)
        {
            if (!response.IsSuccessStatusCode)
            {
                var err = await response.Content.ReadAsStringAsync(ct);
                var retryable = (int)response.StatusCode >= 500 || (int)response.StatusCode == 429;
                throw new ExternalServiceException($"OpenAI Images: HTTP {(int)response.StatusCode} — {TextAnalysis.Truncate(err, 300)}", retryable, (int)response.StatusCode);
            }
            var body = await response.Content.ReadAsStringAsync(ct);
            byte[] bytes;
            using (var doc = JsonDocument.Parse(body))
            {
                var item = doc.RootElement.GetProperty("data")[0];
                if (item.TryGetProperty("b64_json", out var b64) && b64.GetString() is { Length: > 0 } b64s)
                {
                    bytes = Convert.FromBase64String(b64s);
                }
                else if (item.TryGetProperty("url", out var urlProp) && urlProp.GetString() is { Length: > 0 } url)
                {
                    bytes = await client.GetByteArrayAsync(url, ct);
                }
                else throw new ExternalServiceException("OpenAI Images: resposta sem imagem.", retryable: true);
            }
            return new ImageResult
            {
                Bytes = bytes,
                MimeType = "image/png",
                FileExtension = "png",
                Width = request.Width,
                Height = request.Height,
                Provider = Name,
                Model = _env.OpenAiImageModel,
                CostUsd = _env.OpenAiImagePriceUsd,
                License = "Imagem original gerada por IA (OpenAI) conforme termos de uso da API"
            };
        }
    }
}

/// <summary>Geração de imagens via Stability AI (API oficial).</summary>
public sealed class StabilityImageProvider : IImageProvider
{
    private readonly IHttpClientFactory _httpFactory;
    private readonly ProviderEnvironment _env;

    public StabilityImageProvider(IHttpClientFactory httpFactory, ProviderEnvironment env)
    {
        _httpFactory = httpFactory;
        _env = env;
    }

    public string Name => "stability";
    public bool IsDemo => false;
    public bool IsConfigured => !string.IsNullOrWhiteSpace(_env.StabilityApiKey);
    public IReadOnlyList<string> MissingConfiguration => IsConfigured ? [] : ["STABILITY_API_KEY"];

    public async Task<ImageResult> GenerateAsync(ImageRequest request, CancellationToken ct)
    {
        if (!IsConfigured) throw new ProviderNotConfiguredException("Stability AI", MissingConfiguration);
        var client = _httpFactory.CreateClient(OpenAiImageProvider.HttpClientName);
        using var form = new MultipartFormDataContent
        {
            { new StringContent(request.Prompt), "prompt" },
            { new StringContent("9:16"), "aspect_ratio" },
            { new StringContent("png"), "output_format" }
        };
        using var httpRequest = new HttpRequestMessage(HttpMethod.Post, $"{_env.StabilityBaseUrl}/v1/{_env.StabilityModel}");
        httpRequest.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _env.StabilityApiKey);
        httpRequest.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("image/*"));
        httpRequest.Content = form;
        HttpResponseMessage response;
        try { response = await client.SendAsync(httpRequest, ct); }
        catch (HttpRequestException ex) { throw new ExternalServiceException($"Stability: falha de rede — {ex.Message}", retryable: true, inner: ex); }
        catch (TaskCanceledException ex) when (!ct.IsCancellationRequested) { throw new ExternalServiceException("Stability: tempo limite excedido.", retryable: true, inner: ex); }

        using (response)
        {
            if (!response.IsSuccessStatusCode)
            {
                var err = await response.Content.ReadAsStringAsync(ct);
                var retryable = (int)response.StatusCode >= 500 || (int)response.StatusCode == 429;
                throw new ExternalServiceException($"Stability: HTTP {(int)response.StatusCode} — {TextAnalysis.Truncate(err, 300)}", retryable, (int)response.StatusCode);
            }
            var bytes = await response.Content.ReadAsByteArrayAsync(ct);
            return new ImageResult
            {
                Bytes = bytes,
                MimeType = "image/png",
                FileExtension = "png",
                Width = request.Width,
                Height = request.Height,
                Provider = Name,
                Model = _env.StabilityModel,
                CostUsd = _env.StabilityImagePriceUsd,
                License = "Imagem original gerada por IA (Stability AI) conforme termos de uso da API"
            };
        }
    }
}

/// <summary>
/// Imagens procedurais SIMULADAS do modo demonstração (ImageSharp): gradientes, névoa, silhuetas e grão
/// determinísticos a partir do prompt. Nenhum conteúdo de terceiros e nenhuma chamada externa.
/// </summary>
public sealed class DemoImageProvider : IImageProvider
{
    public string Name => "demo";
    public bool IsDemo => true;
    public bool IsConfigured => true;
    public IReadOnlyList<string> MissingConfiguration => [];

    public Task<ImageResult> GenerateAsync(ImageRequest request, CancellationToken ct)
    {
        var width = Math.Clamp(request.Width <= 0 ? 1080 : request.Width, 64, 1440);
        var height = Math.Clamp(request.Height <= 0 ? 1920 : request.Height, 64, 2560);
        var bytes = RenderProcedural(request.Prompt, width, height);
        return Task.FromResult(new ImageResult
        {
            Bytes = bytes,
            MimeType = "image/png",
            FileExtension = "png",
            Width = width,
            Height = height,
            Provider = Name,
            Model = "procedural-demo",
            CostUsd = 0m,
            IsDemo = true,
            License = "SIMULADO (modo demonstração) — arte procedural gerada localmente, sem direitos de terceiros"
        });
    }

    public static byte[] RenderProcedural(string prompt, int width, int height)
    {
        var seed = 2166136261u;
        foreach (var ch in prompt ?? string.Empty) seed = unchecked((seed ^ ch) * 16777619u);
        var rng = new Random(unchecked((int)seed));

        // Paleta: azul-petróleo escuro, ardósia e verde (identidade NEXUS).
        var top = new[] { (R: 6, G: 18, B: 26), (R: 8, G: 22, B: 36), (R: 4, G: 20, B: 18), (R: 14, G: 16, B: 30) }[rng.Next(4)];
        var bottom = new[] { (R: 18, G: 62, B: 58), (R: 22, G: 70, B: 52), (R: 16, G: 48, B: 74), (R: 28, G: 58, B: 44) }[rng.Next(4)];
        var accent = (R: 64, G: 220, B: 150);

        // Parâmetros dos "objetos" procedurais.
        double horizon = height * (0.52 + rng.NextDouble() * 0.16);
        double lightX = width * (0.25 + rng.NextDouble() * 0.5);
        double lightY = height * (0.18 + rng.NextDouble() * 0.2);
        double lightRadius = width * (0.12 + rng.NextDouble() * 0.12);
        var towers = new List<(double Center, double Width, double Top, double Alpha)>();
        var towerCount = 4 + rng.Next(5);
        for (var i = 0; i < towerCount; i++)
            towers.Add((rng.NextDouble() * width, width * (0.04 + rng.NextDouble() * 0.09), horizon - height * (0.04 + rng.NextDouble() * 0.22), 0.35 + rng.NextDouble() * 0.4));

        using var bitmap = new SKBitmap(width, height, SKColorType.Rgba8888, SKAlphaType.Opaque);
        {
            for (var y = 0; y < height; y++)
            {
                var v = y / (double)(height - 1);
                for (var x = 0; x < width; x++)
                {
                    var u = x / (double)(width - 1);
                    // Gradiente vertical + vinheta.
                    double r = top.R + (bottom.R - top.R) * v;
                    double g = top.G + (bottom.G - top.G) * v;
                    double b = top.B + (bottom.B - top.B) * v;
                    var dx = (u - 0.5) * 2.0;
                    var dy = (v - 0.5) * 2.0;
                    var vignette = Math.Clamp(1.0 - 0.35 * (dx * dx + dy * dy), 0.45, 1.0);
                    r *= vignette; g *= vignette; b *= vignette;

                    // Brilho atmosférico (lua/neblina).
                    var lx = x - lightX; var ly = y - lightY;
                    var ld = Math.Sqrt(lx * lx + ly * ly) / lightRadius;
                    if (ld < 1.0)
                    {
                        var glow = (1.0 - ld) * (1.0 - ld) * 0.55;
                        r += 120 * glow; g += 190 * glow; b += 170 * glow;
                    }
                    var halo = Math.Exp(-ld * 0.55) * 0.16;
                    r += accent.R * halo; g += accent.G * halo; b += accent.B * halo;

                    // Silhuetas verticais (construções) abaixo do horizonte.
                    if (y >= horizon * 0.55)
                    {
                        double towerTop = height;
                        var towerAlpha = 0.0;
                        foreach (var t in towers)
                        {
                            if (Math.Abs(x - t.Center) <= t.Width / 2)
                            {
                                towerTop = Math.Min(towerTop, Math.Max(t.Top, horizon - height * 0.3));
                                towerAlpha = Math.Max(towerAlpha, t.Alpha);
                            }
                        }
                        if (y >= towerTop && towerAlpha > 0)
                        {
                            var shade = 6 + 10 * (y - towerTop) / Math.Max(1, height - towerTop);
                            r = r * (1 - towerAlpha) + shade * towerAlpha;
                            g = g * (1 - towerAlpha) + (shade + 12) * towerAlpha;
                            b = b * (1 - towerAlpha) + (shade + 10) * towerAlpha;
                        }
                    }

                    // Reflexo/linha do horizonte.
                    var hd = Math.Abs(y - horizon);
                    if (hd < 2.5)
                    {
                        var line = (1 - hd / 2.5) * 0.35;
                        r += accent.R * line; g += accent.G * line; b += accent.B * line;
                    }

                    // Faixas de neblina.
                    var fog = Math.Sin((v * 6.0 + u * 1.5) * Math.PI) * 0.5 + 0.5;
                    var fogBand = Math.Exp(-Math.Pow((v - 0.62) * 7.0, 2)) * fog * 0.15;
                    r += 60 * fogBand; g += 120 * fogBand; b += 110 * fogBand;

                    // Grão de filme determinístico.
                    var grain = (rng.NextDouble() - 0.5) * 10;
                    r += grain; g += grain; b += grain;

                    bitmap.SetPixel(x, y, new SKColor((byte)Math.Clamp(r, 0, 255), (byte)Math.Clamp(g, 0, 255), (byte)Math.Clamp(b, 0, 255), 255));
                }
            }
        }

        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }
}

public sealed class ImageRouter : IImageRouter
{
    private readonly IReadOnlyList<IImageProvider> _providers;
    private readonly ProviderEnvironment _env;

    public ImageRouter(IEnumerable<IImageProvider> providers, ProviderEnvironment env)
    {
        _providers = providers.ToList();
        _env = env;
    }

    public IImageProvider Resolve(string? preferred)
    {
        if (!string.IsNullOrWhiteSpace(preferred) && preferred != "auto")
        {
            var named = Find(preferred) ?? throw new ProviderNotConfiguredException(preferred, [$"provedor de imagens '{preferred}' não existe (use openai, stability, demo ou auto)"]);
            if (!named.IsConfigured) throw new ProviderNotConfiguredException($"Imagens {named.Name}", named.MissingConfiguration);
            return named;
        }
        var global = _env.ImageProvider;
        var order = global != "auto" ? new[] { global } : new[] { "openai", "stability" };
        foreach (var name in order)
        {
            var p = Find(name);
            if (p is not null && p.IsConfigured) return p;
        }
        var missing = new List<string>();
        foreach (var name in order) { var p = Find(name); if (p is not null) missing.AddRange(p.MissingConfiguration); }
        throw new ProviderNotConfiguredException("geração de imagens", missing.Distinct().ToList());
    }

    public IReadOnlyList<ProviderStatus> GetStatuses() =>
        _providers.Select(p => new ProviderStatus("image", p.Name, p.IsConfigured, p.MissingConfiguration, p.IsDemo)).ToList();

    private IImageProvider? Find(string name) => _providers.FirstOrDefault(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
}
