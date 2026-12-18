using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using Npgsql;
using Nexus.Domain;
using Nexus.Domain.Entities;
using Nexus.Infrastructure.Configuration;
using Nexus.Infrastructure.Media;
using Nexus.Infrastructure.Neon;
using Nexus.Infrastructure.Providers;
using Nexus.Infrastructure.Security;
using Nexus.Infrastructure.Workers;
using SkiaSharp;

namespace Nexus.UnitTests;

public class FfmpegArgBuilderTests
{
    [Theory]
    [InlineData(0, "0")]
    [InlineData(12.34567, "12.346")]
    [InlineData(-1.5, "-1.5")]
    [InlineData(1080, "1080")]
    public void Inv_uses_invariant_culture_and_at_most_three_decimals(double value, string expected)
        => Assert.Equal(expected, FfmpegArgBuilder.Inv(value));

    [Fact]
    public void Zoom_in_filter_is_generated_with_frame_progress()
    {
        var filter = FfmpegArgBuilder.BuildZoomPanFilter("zoom-in", 150, 1080, 1920, 30);
        Assert.Equal("[0:v]scale=1080:1920:force_original_aspect_ratio=increase,crop=1080:1920,zoompan=z='min(1.0+0.001*on,1.18)':x='iw/2-(iw/zoom/2)':y='ih/2-(ih/zoom/2)':d=150:s=1080x1920:fps=30,format=yuv420p,setsar=1[v]", filter);
    }

    [Fact]
    public void Unknown_or_null_movement_falls_back_to_zoom_in()
    {
        var fallback = FfmpegArgBuilder.BuildZoomPanFilter("inexistente", 100, 1080, 1920, 30);
        var nullMovement = FfmpegArgBuilder.BuildZoomPanFilter(null!, 100, 1080, 1920, 30);
        Assert.Equal(fallback, nullMovement);
        Assert.Contains("min(1.0+0.002*on,1.18)", fallback);
    }

    [Theory]
    [InlineData("zoom-out", "max(1.18-0.001*on,1.0)", "iw/2-(iw/zoom/2)", "ih/2-(ih/zoom/2)")]
    [InlineData("pan-left", "1.14", "(iw-iw/zoom)*(1-min(on/150,1))", "ih/2-(ih/zoom/2)")]
    [InlineData("pan-right", "1.14", "(iw-iw/zoom)*min(on/150,1)", "ih/2-(ih/zoom/2)")]
    [InlineData("pan-up", "1.14", "iw/2-(iw/zoom/2)", "(ih-ih/zoom)*(1-min(on/150,1))")]
    [InlineData("pan-down", "1.14", "iw/2-(iw/zoom/2)", "(ih-ih/zoom)*min(on/150,1)")]
    public void Movement_variants_have_expected_zoompan_expressions(string movement, string z, string x, string y)
    {
        var filter = FfmpegArgBuilder.BuildZoomPanFilter(movement, 150, 1080, 1920, 30);
        Assert.Contains($"zoompan=z='{z}':x='{x}':y='{y}':d=150:s=1080x1920:fps=30", filter);
    }

    [Fact]
    public void ZoomPan_respects_custom_labels_and_minimum_frames()
    {
        var filter = FfmpegArgBuilder.BuildZoomPanFilter("zoom-in", 0, 720, 1280, 25, "in", "out");
        Assert.StartsWith("[in]scale=720:1280:", filter);
        Assert.EndsWith("[out]", filter);
        Assert.Contains("d=1:s=720x1280:fps=25", filter);
    }

    [Fact]
    public void SceneVideoArgs_include_expected_inputs_filter_codec_and_frame_count()
    {
        var args = FfmpegArgBuilder.BuildSceneVideoArgs("cena.png", "cena.mp4", "pan-right", 5.0, 1080, 1920, 30);
        Assert.Equal("-y", args[0]);
        Assert.Equal(args[^1], "cena.mp4");
        var i = args.IndexOf("-i");
        Assert.Equal("cena.png", args[i + 1]);
        Assert.Equal(FfmpegArgBuilder.BuildZoomPanFilter("pan-right", 150, 1080, 1920, 30), args[args.IndexOf("-filter_complex") + 1]);
        Assert.Equal("150", args[args.IndexOf("-frames:v") + 1]);
        Assert.Equal("libx264", args[args.IndexOf("-c:v") + 1]);
        Assert.Equal("veryfast", args[args.IndexOf("-preset") + 1]);
        Assert.Equal("19", args[args.IndexOf("-crf") + 1]);
        Assert.Contains("-an", args);

        var customCrf = FfmpegArgBuilder.BuildSceneVideoArgs("a.png", "b.mp4", "zoom-in", 5.0, 1080, 1920, 30, crf: 23);
        Assert.Equal("23", customCrf[customCrf.IndexOf("-crf") + 1]);
    }

    [Fact]
    public void SceneVideoArgs_rounds_frames_and_never_uses_zero()
    {
        var tiny = FfmpegArgBuilder.BuildSceneVideoArgs("a.png", "b.mp4", "zoom-in", 0.001, 1080, 1920, 30);
        Assert.Equal("1", tiny[tiny.IndexOf("-frames:v") + 1]);
        var fractional = FfmpegArgBuilder.BuildSceneVideoArgs("a.png", "b.mp4", "zoom-in", 2.56, 1080, 1920, 30);
        Assert.Equal("77", fractional[fractional.IndexOf("-frames:v") + 1]); // 76.8 -> 77
    }

    [Fact]
    public void SceneAudioArgs_pad_and_trim_to_scene_duration()
    {
        var args = FfmpegArgBuilder.BuildSceneAudioArgs("voz.wav", "normalizado.wav", 5.5);
        var af = args[args.IndexOf("-af") + 1];
        Assert.Equal("aresample=48000,aformat=sample_fmts=s16:channel_layouts=stereo,apad,atrim=0:5.5,asetpts=PTS-STARTPTS", af);
        Assert.Equal("pcm_s16le", args[args.IndexOf("-c:a") + 1]);
        Assert.Equal("48000", args[args.IndexOf("-ar") + 1]);
        Assert.Equal("2", args[args.IndexOf("-ac") + 1]);
        Assert.Equal("normalizado.wav", args[^1]);
    }

    [Fact]
    public void GeneratedMusicArgs_use_three_sines_fade_and_echo()
    {
        var args = FfmpegArgBuilder.BuildGeneratedMusicArgs("trilha.wav", 42.5);
        Assert.Equal("sine=f=110:d=42.5:r=48000", args[args.IndexOf("-i") + 1]);
        Assert.Contains("sine=f=164.81:d=42.5:r=48000", args);
        Assert.Contains("sine=f=220:d=42.5:r=48000", args);
        var fc = args[args.IndexOf("-filter_complex") + 1];
        Assert.Contains("afade=t=in:st=0:d=1.5,afade=t=out:st=40.5:d=2", fc);
        Assert.Contains("aecho=0.8:0.6:140:0.25", fc);
        Assert.Equal("trilha.wav", args[^1]);

        var shortTrack = FfmpegArgBuilder.BuildGeneratedMusicArgs("curta.wav", 1.2);
        Assert.Contains("afade=t=out:st=0:d=2", shortTrack[shortTrack.IndexOf("-filter_complex") + 1]);
    }

    [Fact]
    public void FinalArgs_without_music_or_subtitles_use_passthrough_chains()
    {
        var args = FfmpegArgBuilder.BuildFinalArgs("clips.txt", "vozes.txt", null, null, "final.mp4", 42.5, 0.12, 30, "medium", 20);
        Assert.Equal("final.mp4", args[^1]);
        var fc = args[args.IndexOf("-filter_complex") + 1];
        Assert.Equal("[0:v]setsar=1[v];[1:a]anull[a]", fc);
        var concatCount = args.Count(a => a == "concat");
        Assert.Equal(2, concatCount);
        Assert.DoesNotContain("trilha.wav", args);
        Assert.Equal("medium", args[args.IndexOf("-preset") + 1]);
        Assert.Equal("20", args[args.IndexOf("-crf") + 1]);
        Assert.Equal("42.5", args[args.IndexOf("-t") + 1]);
        Assert.Equal("+faststart", args[args.IndexOf("-movflags") + 1]);
        Assert.Equal("192k", args[args.IndexOf("-b:a") + 1]);
        Assert.Equal("aac", args[args.IndexOf("-c:a") + 1]);
        Assert.Contains("-profile:v", args);
        Assert.Contains("high", args);
    }

    [Fact]
    public void FinalArgs_with_music_and_subtitles_mix_and_burn()
    {
        var args = FfmpegArgBuilder.BuildFinalArgs("clips.txt", "vozes.txt", "trilha.wav", "legendas.ass", "final.mp4", 60, 0.12, 30, "veryfast", 21);
        var fc = args[args.IndexOf("-filter_complex") + 1];
        Assert.Contains("[0:v]subtitles=filename=legendas.ass:original_size=1080x1920,setsar=1[v]", fc);
        Assert.Contains("[1:a]volume=1.0[voice];[2:a]volume=0.12[mus];[voice][mus]amix=inputs=2:duration=first:normalize=0[a]", fc);
        var musicIndex = args.IndexOf("trilha.wav");
        Assert.True(musicIndex > args.IndexOf("vozes.txt"));
        Assert.Equal("-i", args[musicIndex - 1]);
        Assert.Equal("vozes.txt", args[musicIndex - 2]);
    }

    [Theory]
    [InlineData(2.5, "1")]
    [InlineData(-1.0, "0")]
    [InlineData(0.5, "0.5")]
    public void FinalArgs_clamp_music_volume_between_zero_and_one(double volume, string expected)
    {
        var args = FfmpegArgBuilder.BuildFinalArgs("c.txt", "v.txt", "m.wav", null, "o.mp4", 30, volume, 30, "medium", 20);
        Assert.Contains($"[2:a]volume={expected}[mus]", args[args.IndexOf("-filter_complex") + 1]);
    }
}

public class NeonConnectionStringFactoryTests
{
    private const string SampleUrl = "postgresql://alice:s3cr%40t@ep-test-pooler.us-east-2.aws.neon.tech/neondb?sslmode=require&channel_binding=require";

    [Fact]
    public void FromUrl_builds_ssl_required_connection_with_expected_fields()
    {
        var cs = NeonConnectionStringFactory.FromUrl(SampleUrl, pooled: true, applicationName: "nexus-api");
        var builder = new NpgsqlConnectionStringBuilder(cs);

        Assert.Equal("ep-test-pooler.us-east-2.aws.neon.tech", builder.Host);
        Assert.Equal(5432, builder.Port);
        Assert.Equal("neondb", builder.Database);
        Assert.Equal("alice", builder.Username);
        Assert.Equal("s3cr@t", builder.Password); // URL-decoded
        Assert.Equal(SslMode.Require, builder.SslMode);
        Assert.Equal(ChannelBinding.Require, builder.ChannelBinding);
        Assert.Equal("nexus-api", builder.ApplicationName);
        Assert.Equal(20, builder.MaxPoolSize);
        Assert.True(builder.Pooling);
        Assert.Equal(15, builder.Timeout);
        Assert.Equal(60, builder.CommandTimeout);
        Assert.Equal(0, builder.MaxAutoPrepare);
    }

    [Fact]
    public void Direct_connection_uses_smaller_default_pool_and_custom_port_database()
    {
        var url = "postgres://user:pass@ep-direct.us-east-2.aws.neon.tech:6543/custom_db";
        var builder = new NpgsqlConnectionStringBuilder(NeonConnectionStringFactory.FromUrl(url, pooled: false, applicationName: "nexus-migrations"));
        Assert.Equal(6543, builder.Port);
        Assert.Equal("custom_db", builder.Database);
        Assert.Equal(5, builder.MaxPoolSize);
        Assert.Equal(SslMode.Require, builder.SslMode);
        Assert.Equal(ChannelBinding.Require, builder.ChannelBinding);
        Assert.Equal("nexus-migrations", builder.ApplicationName);
    }

    [Fact]
    public void Max_pool_size_can_come_from_argument_or_query_and_is_clamped()
    {
        var fromArg = new NpgsqlConnectionStringBuilder(NeonConnectionStringFactory.FromUrl(SampleUrl, pooled: true, maxPoolSize: 50));
        Assert.Equal(50, fromArg.MaxPoolSize);

        var fromQuery = new NpgsqlConnectionStringBuilder(NeonConnectionStringFactory.FromUrl(SampleUrl + "&max_pool_size=12", pooled: true));
        Assert.Equal(12, fromQuery.MaxPoolSize);

        var clampedLow = new NpgsqlConnectionStringBuilder(NeonConnectionStringFactory.FromUrl(SampleUrl, pooled: true, maxPoolSize: 0));
        Assert.Equal(20, clampedLow.MaxPoolSize); // 0 cai no default pooled

        var clampedHigh = new NpgsqlConnectionStringBuilder(NeonConnectionStringFactory.FromUrl(SampleUrl, pooled: true, maxPoolSize: 999));
        Assert.Equal(200, clampedHigh.MaxPoolSize);
    }

    [Theory]
    [InlineData("sslmode=disable")]
    [InlineData("sslmode=DISABLE&channel_binding=require")]
    [InlineData("sslmode=disable&foo=bar")]
    public void Ssl_disable_is_rejected(string query)
    {
        var url = $"postgresql://user:pass@ep-test.neon.tech/neondb?{query}";
        var ex = Assert.Throws<InvalidOperationException>(() => NeonConnectionStringFactory.FromUrl(url, pooled: true));
        Assert.Contains("SSL", ex.Message);
    }

    [Fact]
    public void Lower_ssl_modes_are_not_silently_downgraded()
    {
        // allow/prefer são mapeados para o enum, mas o Neon exige SSL; o valor nunca vira Disable.
        var prefer = new NpgsqlConnectionStringBuilder(NeonConnectionStringFactory.FromUrl("postgresql://u:p@h.neon.tech/db?sslmode=prefer", pooled: true));
        Assert.Equal(SslMode.Prefer, prefer.SslMode);
        var allow = new NpgsqlConnectionStringBuilder(NeonConnectionStringFactory.FromUrl("postgresql://u:p@h.neon.tech/db?sslmode=allow", pooled: true));
        Assert.Equal(SslMode.Allow, allow.SslMode);
        var verifyFull = new NpgsqlConnectionStringBuilder(NeonConnectionStringFactory.FromUrl("postgresql://u:p@h.neon.tech/db?sslmode=verify-full", pooled: true));
        Assert.Equal(SslMode.VerifyFull, verifyFull.SslMode);
    }

    [Theory]
    [InlineData("disable", ChannelBinding.Disable)]
    [InlineData("prefer", ChannelBinding.Prefer)]
    [InlineData("require", ChannelBinding.Require)]
    [InlineData("qualquer", ChannelBinding.Require)]
    public void Channel_binding_is_mapped(string raw, ChannelBinding expected)
    {
        var url = $"postgresql://u:p@h.neon.tech/db?channel_binding={raw}";
        var parsed = new NpgsqlConnectionStringBuilder(NeonConnectionStringFactory.FromUrl(url, pooled: true));
        Assert.Equal(expected, parsed.ChannelBinding);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Empty_url_throws(string? url)
        => Assert.Throws<InvalidOperationException>(() => NeonConnectionStringFactory.FromUrl(url, pooled: true));

    [Theory]
    [InlineData("sqlite:///tmp/nexus.db")]
    [InlineData("mysql://user:pass@localhost/db")]
    [InlineData("Server=localhost;Database=nexus;User Id=sa;Password=x")]
    [InlineData("http://example.com/db")]
    public void Non_postgres_urls_are_rejected(string url)
        => Assert.Throws<InvalidOperationException>(() => NeonConnectionStringFactory.FromUrl(url, pooled: true));

    [Theory]
    [InlineData("postgresql://user@ep-test.neon.tech/neondb")] // sem senha
    [InlineData("postgresql://:pass@ep-test.neon.tech/neondb")] // sem usuário
    [InlineData("postgresql://user:pass@ep-test.neon.tech/")] // sem banco
    [InlineData("postgresql://user:pass@ep-test.neon.tech")] // sem path
    public void Missing_credentials_or_database_are_rejected(string url)
        => Assert.Throws<InvalidOperationException>(() => NeonConnectionStringFactory.FromUrl(url, pooled: true));

    [Theory]
    [InlineData("postgresql://u:p@ep-x-pooler.us-east-2.aws.neon.tech/neondb", true)]
    [InlineData("postgres://u:p@ep-x.us-east-2.aws.neon.tech/neondb", true)]
    [InlineData("postgresql://u:p@neon.tech/db", true)]
    [InlineData("postgresql://u:p@ep-x.neon.build/db", true)]
    [InlineData("postgresql://u:p@localhost/neondb", false)]
    [InlineData("postgresql://u:p@ep-x.aws.neon.tech.evil.com/db", false)]
    [InlineData("postgresql://u:p@notneon.tech/db", false)]
    [InlineData(null, false)]
    [InlineData("", false)]
    [InlineData("invalida", false)]
    public void IsNeonHost_detects_neon_hosts(string? url, bool expected)
        => Assert.Equal(expected, NeonConnectionStringFactory.IsNeonHost(url));

    [Fact]
    public void DescribeTarget_never_exposes_credentials()
    {
        var description = NeonConnectionStringFactory.DescribeTarget(SampleUrl);
        Assert.Equal("ep-test-pooler.us-east-2.aws.neon.tech:5432/neondb", description);
        Assert.DoesNotContain("alice", description);
        Assert.DoesNotContain("s3cr", description);
        Assert.Equal("não configurado", NeonConnectionStringFactory.DescribeTarget(null));
        Assert.Equal("URL inválida", NeonConnectionStringFactory.DescribeTarget("sqlite:///tmp/x.db"));
    }
}

public class SecurityHelpersTests
{
    private const string Key = "unit-test-key-material-with-32+-chars";
    private const string OtherKey = "another-unit-test-key-material-32chars";

    [Fact]
    public void AesGcm_roundtrip_preserves_unicode_and_empty_values()
    {
        var protector = new AesGcmCredentialProtector(Key);
        foreach (var plain in new[] { "token-de-acesso", "ação, coração e emoção 🔐", "", "x" })
        {
            var protectedValue = protector.Protect(plain);
            Assert.NotEqual(plain, protectedValue);
            Assert.Equal(plain, protector.Unprotect(protectedValue));
        }
    }

    [Fact]
    public void AesGcm_uses_random_nonce_so_each_protection_is_unique()
    {
        var protector = new AesGcmCredentialProtector(Key);
        var a = protector.Protect("mesmo-segredo");
        var b = protector.Protect("mesmo-segredo");
        Assert.NotEqual(a, b);
        Assert.Equal("mesmo-segredo", protector.Unprotect(a));
        Assert.Equal("mesmo-segredo", protector.Unprotect(b));
        Assert.Equal(1, Convert.FromBase64String(a)[0]); // versão do formato
    }

    [Fact]
    public void AesGcm_tampered_ciphertext_or_wrong_key_fails()
    {
        var protector = new AesGcmCredentialProtector(Key);
        var encrypted = protector.Protect("segredo");
        var tampered = Convert.FromBase64String(encrypted);
        tampered[^1] ^= 0xFF;
        Assert.ThrowsAny<CryptographicException>(() => protector.Unprotect(Convert.ToBase64String(tampered)));

        var wrongKey = new AesGcmCredentialProtector(OtherKey);
        Assert.ThrowsAny<CryptographicException>(() => wrongKey.Unprotect(encrypted));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("não-base64!!!")]
    [InlineData("AAAA")]
    public void AesGcm_invalid_payloads_throw(string payload)
    {
        var protector = new AesGcmCredentialProtector(Key);
        Assert.ThrowsAny<Exception>(() => protector.Unprotect(payload));
    }

    [Theory]
    [InlineData("")]
    [InlineData("curta")]
    [InlineData("123456789012345")]
    public void AesGcm_requires_key_with_at_least_16_chars(string shortKey)
        => Assert.Throws<InvalidOperationException>(() => new AesGcmCredentialProtector(shortKey));

    [Fact]
    public void AesGcm_requires_non_null_plaintext()
        => Assert.Throws<ArgumentNullException>(() => new AesGcmCredentialProtector(Key).Protect(null!));

    [Fact]
    public void Pbkdf2_hash_has_documented_format_and_verifies()
    {
        var hasher = new Pbkdf2PasswordHasher();
        var hash = hasher.Hash("SenhaForte#2026");
        var parts = hash.Split('$');
        Assert.Equal(4, parts.Length);
        Assert.Equal("pbkdf2-sha256", parts[0]);
        Assert.Equal("210000", parts[1]);
        Assert.True(Convert.FromBase64String(parts[2]).Length >= 16);
        Assert.True(Convert.FromBase64String(parts[3]).Length >= 32);

        Assert.True(hasher.Verify("SenhaForte#2026", hash));
        Assert.False(hasher.Verify("senhaforte#2026", hash));
        Assert.False(hasher.Verify("SenhaForte#2026 ", hash));
        Assert.False(hasher.Verify("", hash));
        Assert.False(hasher.Verify("SenhaForte#2026", ""));
    }

    [Fact]
    public void Pbkdf2_salts_are_random_so_equal_passwords_hash_differently()
    {
        var hasher = new Pbkdf2PasswordHasher();
        var h1 = hasher.Hash("mesma-senha");
        var h2 = hasher.Hash("mesma-senha");
        Assert.NotEqual(h1, h2);
        Assert.True(hasher.Verify("mesma-senha", h1));
        Assert.True(hasher.Verify("mesma-senha", h2));
    }

    [Fact]
    public void Pbkdf2_hash_rejects_empty_password()
        => Assert.Throws<ArgumentException>(() => new Pbkdf2PasswordHasher().Hash(string.Empty));

    [Theory]
    [InlineData("texto-simples")]
    [InlineData("pbkdf2-sha256$210000$invalido!$tambem!")]
    [InlineData("pbkdf2-sha256$100$c2FsdA==$a2V5")] // iterações abaixo do mínimo
    [InlineData("pbkdf2-sha256$abc$c2FsdA==$a2V5")]
    [InlineData("bcrypt$210000$c2FsdA==$a2V5")]
    [InlineData("pbkdf2-sha256$210000$c2FsdA==$a2V5$extra")]
    public void Pbkdf2_verify_returns_false_for_malformed_hashes(string hash)
        => Assert.False(new Pbkdf2PasswordHasher().Verify("qualquer", hash));
}

public class EnvFileLoaderTests
{
    [Fact]
    public void LoadFile_parses_comments_export_quotes_and_ignores_invalid_lines()
    {
        var id = Guid.NewGuid().ToString("N");
        var k1 = $"NEXUS_TEST_{id}_A";
        var k2 = $"NEXUS_TEST_{id}_B";
        var k3 = $"NEXUS_TEST_{id}_C";
        var k4 = $"NEXUS_TEST_{id}_D";
        var path = Path.Combine(Path.GetTempPath(), $"nexus-env-{id}.env");
        try
        {
            File.WriteAllText(path, string.Join("\n",
                "# comentário",
                "",
                $"   {k1}=valor simples   ",
                $"export {k2}=\"valor com espaços\"",
                $"{k3}='valor com aspas simples'",
                "linha_sem_igual",
                "=sem_chave",
                $"export {k4}=export_duplo",
                "# comment trailing"), new UTF8Encoding(false));

            var loaded = EnvFileLoader.LoadFile(path);
            Assert.Equal(4, loaded);
            Assert.Equal("valor simples", Environment.GetEnvironmentVariable(k1));
            Assert.Equal("valor com espaços", Environment.GetEnvironmentVariable(k2));
            Assert.Equal("valor com aspas simples", Environment.GetEnvironmentVariable(k3));
            Assert.Equal("export_duplo", Environment.GetEnvironmentVariable(k4));
        }
        finally
        {
            foreach (var key in new[] { k1, k2, k3, k4 }) Environment.SetEnvironmentVariable(key, null);
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Fact]
    public void LoadFile_does_not_override_existing_environment_variables()
    {
        var key = $"NEXUS_TEST_{Guid.NewGuid():N}";
        var path = Path.Combine(Path.GetTempPath(), $"nexus-env-{Guid.NewGuid():N}.env");
        try
        {
            Environment.SetEnvironmentVariable(key, "original");
            File.WriteAllText(path, $"{key}=sobrescrito\n", new UTF8Encoding(false));
            var loaded = EnvFileLoader.LoadFile(path);
            Assert.Equal(0, loaded);
            Assert.Equal("original", Environment.GetEnvironmentVariable(key));
        }
        finally
        {
            Environment.SetEnvironmentVariable(key, null);
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Fact]
    public void LoadIfExists_ignores_missing_and_blank_paths_and_reads_all_existing_files()
    {
        var id = Guid.NewGuid().ToString("N");
        var k1 = $"NEXUS_TEST_{id}_1";
        var k2 = $"NEXUS_TEST_{id}_2";
        var p1 = Path.Combine(Path.GetTempPath(), $"nexus-env-{id}-1.env");
        var p2 = Path.Combine(Path.GetTempPath(), $"nexus-env-{id}-2.env");
        var missing = Path.Combine(Path.GetTempPath(), $"nexus-env-{id}-missing.env");
        try
        {
            File.WriteAllText(p1, $"{k1}=um\n", new UTF8Encoding(false));
            File.WriteAllText(p2, $"{k2}=dois\n", new UTF8Encoding(false));
            var loaded = EnvFileLoader.LoadIfExists(p1, missing, "", p2);
            Assert.Equal(2, loaded);
            Assert.Equal("um", Environment.GetEnvironmentVariable(k1));
            Assert.Equal("dois", Environment.GetEnvironmentVariable(k2));
            Assert.Equal(0, EnvFileLoader.LoadIfExists(missing));
            Assert.Equal(0, EnvFileLoader.LoadIfExists());
        }
        finally
        {
            Environment.SetEnvironmentVariable(k1, null);
            Environment.SetEnvironmentVariable(k2, null);
            foreach (var p in new[] { p1, p2 }) if (File.Exists(p)) File.Delete(p);
        }
    }
}

public class ScheduleCalculatorTests
{
    private static readonly DateTime Reference = new(2026, 12, 18, 8, 0, 0, DateTimeKind.Utc); // sexta-feira

    private static Schedule UtcSchedule(ScheduleRecurrence recurrence, int minutes = 540, int? dayOfWeek = null, bool active = true)
        => new() { Recurrence = recurrence, TimeOfDayMinutes = minutes, DayOfWeek = dayOfWeek, TimeZone = "UTC", IsActive = active };

    [Fact]
    public void Inactive_schedule_has_no_next_occurrence()
        => Assert.Null(ScheduleCalculator.NextOccurrence(UtcSchedule(ScheduleRecurrence.Daily, active: false), Reference));

    [Fact]
    public void Daily_returns_today_when_time_is_still_ahead()
    {
        var next = ScheduleCalculator.NextOccurrence(UtcSchedule(ScheduleRecurrence.Daily, 540), Reference);
        Assert.Equal(new DateTime(2026, 12, 18, 9, 0, 0, DateTimeKind.Utc), next);
    }

    [Fact]
    public void Daily_rolls_to_next_day_when_time_has_passed_or_is_exactly_now()
    {
        var after = ScheduleCalculator.NextOccurrence(UtcSchedule(ScheduleRecurrence.Daily, 540), new DateTime(2026, 12, 18, 9, 0, 1, DateTimeKind.Utc));
        Assert.Equal(new DateTime(2026, 12, 19, 9, 0, 0, DateTimeKind.Utc), after);
        var exact = ScheduleCalculator.NextOccurrence(UtcSchedule(ScheduleRecurrence.Daily, 540), new DateTime(2026, 12, 18, 9, 0, 0, DateTimeKind.Utc));
        Assert.Equal(new DateTime(2026, 12, 19, 9, 0, 0, DateTimeKind.Utc), exact);
    }

    [Fact]
    public void Once_returns_today_if_ahead_otherwise_null()
    {
        var today = ScheduleCalculator.NextOccurrence(UtcSchedule(ScheduleRecurrence.Once, 600), Reference);
        Assert.Equal(new DateTime(2026, 12, 18, 10, 0, 0, DateTimeKind.Utc), today);
        Assert.Null(ScheduleCalculator.NextOccurrence(UtcSchedule(ScheduleRecurrence.Once, 420), Reference));
    }

    [Fact]
    public void Weekly_finds_next_matching_weekday()
    {
        // 2026-12-18 é sexta (5). Próxima segunda (1) = 2026-12-21.
        var next = ScheduleCalculator.NextOccurrence(UtcSchedule(ScheduleRecurrence.Weekly, 540, dayOfWeek: 1), Reference);
        Assert.Equal(new DateTime(2026, 12, 21, 9, 0, 0, DateTimeKind.Utc), next);
        Assert.Equal(DayOfWeek.Monday, next!.Value.DayOfWeek);
    }

    [Fact]
    public void Weekly_without_day_behaves_like_daily_and_same_day_future_time_is_used()
    {
        var noDay = ScheduleCalculator.NextOccurrence(UtcSchedule(ScheduleRecurrence.Weekly, 540), Reference);
        Assert.Equal(new DateTime(2026, 12, 18, 9, 0, 0, DateTimeKind.Utc), noDay);

        // sexta-feira (5), horário ainda à frente
        var friday = ScheduleCalculator.NextOccurrence(UtcSchedule(ScheduleRecurrence.Weekly, 600, dayOfWeek: 5), Reference);
        Assert.Equal(new DateTime(2026, 12, 18, 10, 0, 0, DateTimeKind.Utc), friday);

        // sexta-feira (5), horário já passou -> próxima sexta
        var nextFriday = ScheduleCalculator.NextOccurrence(UtcSchedule(ScheduleRecurrence.Weekly, 420, dayOfWeek: 5), Reference);
        Assert.Equal(new DateTime(2026, 12, 25, 7, 0, 0, DateTimeKind.Utc), nextFriday);
    }

    [Fact]
    public void Invalid_timezone_falls_back_to_utc_and_minutes_are_clamped()
    {
        var schedule = new Schedule { Recurrence = ScheduleRecurrence.Daily, TimeOfDayMinutes = 9999, TimeZone = "Fuso/QueNaoExiste", IsActive = true };
        var next = ScheduleCalculator.NextOccurrence(schedule, Reference);
        Assert.Equal(new DateTime(2026, 12, 18, 23, 59, 0, DateTimeKind.Utc), next);
    }

    [Fact]
    public void AfterUtc_allows_resuming_from_a_specific_reference_instant()
    {
        var after = new DateTime(2026, 12, 20, 12, 0, 0, DateTimeKind.Utc);
        var next = ScheduleCalculator.NextOccurrence(UtcSchedule(ScheduleRecurrence.Daily, 540), Reference, after);
        Assert.Equal(new DateTime(2026, 12, 21, 9, 0, 0, DateTimeKind.Utc), next);
    }
}

public class DemoMediaHelpersTests
{
    [Fact]
    public void WrapWav_writes_riff_header_and_pcm_payload()
    {
        var pcm = Enumerable.Range(0, 64).Select(i => (byte)i).ToArray();
        var wav = DemoSpeechTtsProvider.WrapWav(pcm, 48000, 2, 16);

        Assert.Equal(44 + pcm.Length, wav.Length);
        Assert.Equal("RIFF", Encoding.ASCII.GetString(wav, 0, 4));
        Assert.Equal(36 + pcm.Length, BinaryPrimitives.ReadInt32LittleEndian(wav.AsSpan(4, 4)));
        Assert.Equal("WAVE", Encoding.ASCII.GetString(wav, 8, 4));
        Assert.Equal("fmt ", Encoding.ASCII.GetString(wav, 12, 4));
        Assert.Equal(16, BinaryPrimitives.ReadInt32LittleEndian(wav.AsSpan(16, 4)));
        Assert.Equal(1, BinaryPrimitives.ReadInt16LittleEndian(wav.AsSpan(20, 2))); // PCM
        Assert.Equal(2, BinaryPrimitives.ReadInt16LittleEndian(wav.AsSpan(22, 2))); // canais
        Assert.Equal(48000, BinaryPrimitives.ReadInt32LittleEndian(wav.AsSpan(24, 4)));
        Assert.Equal(48000 * 2 * 2, BinaryPrimitives.ReadInt32LittleEndian(wav.AsSpan(28, 4))); // byte rate
        Assert.Equal(4, BinaryPrimitives.ReadInt16LittleEndian(wav.AsSpan(32, 2))); // block align
        Assert.Equal(16, BinaryPrimitives.ReadInt16LittleEndian(wav.AsSpan(34, 2))); // bits
        Assert.Equal("data", Encoding.ASCII.GetString(wav, 36, 4));
        Assert.Equal(pcm.Length, BinaryPrimitives.ReadInt32LittleEndian(wav.AsSpan(40, 4)));
        Assert.Equal(pcm, wav[44..]);
    }

    [Fact]
    public void SimulatedSpeech_is_deterministic_valid_wav_with_expected_sample_rate()
    {
        var a = DemoSpeechTtsProvider.BuildSimulatedSpeechWav("uma duas três quatro cinco", 1.0);
        var b = DemoSpeechTtsProvider.BuildSimulatedSpeechWav("uma duas três quatro cinco", 1.0);
        Assert.Equal(a, b);
        Assert.Equal("RIFF", Encoding.ASCII.GetString(a, 0, 4));
        Assert.Equal("WAVE", Encoding.ASCII.GetString(a, 8, 4));
        Assert.Equal(22050, BinaryPrimitives.ReadInt32LittleEndian(a.AsSpan(24, 4)));
        Assert.Equal(1, BinaryPrimitives.ReadInt16LittleEndian(a.AsSpan(22, 2)));
        Assert.Equal(16, BinaryPrimitives.ReadInt16LittleEndian(a.AsSpan(34, 2)));
        Assert.Equal(a.Length - 44, BinaryPrimitives.ReadInt32LittleEndian(a.AsSpan(40, 4)));
        Assert.True(a.Length > 44);
    }

    [Fact]
    public void SimulatedSpeech_clamps_duration_between_0_8_and_40_seconds_and_varies_with_text()
    {
        var empty = DemoSpeechTtsProvider.BuildSimulatedSpeechWav("", 1.0);
        var expectedMinSamples = (int)(0.8 * 22050);
        Assert.Equal(44 + expectedMinSamples * 2, empty.Length);

        var manyWords = string.Join(" ", Enumerable.Repeat("palavra", 500));
        var max = DemoSpeechTtsProvider.BuildSimulatedSpeechWav(manyWords, 1.0);
        Assert.Equal(44 + 40 * 22050 * 2, max.Length);

        var shortText = DemoSpeechTtsProvider.BuildSimulatedSpeechWav("uma duas", 1.0);
        var faster = DemoSpeechTtsProvider.BuildSimulatedSpeechWav("uma duas três quatro cinco seis sete oito", 1.5);
        var slower = DemoSpeechTtsProvider.BuildSimulatedSpeechWav("uma duas três quatro cinco seis sete oito", 0.5);
        Assert.True(faster.Length < slower.Length);
        Assert.NotEqual(empty, shortText);
    }

    [Fact]
    public void ProceduralImage_renders_valid_png_with_requested_dimensions_and_is_deterministic()
    {
        var png1 = DemoImageProvider.RenderProcedural("farol antigo ilha abandonada", 180, 320);
        var png2 = DemoImageProvider.RenderProcedural("farol antigo ilha abandonada", 180, 320);
        var other = DemoImageProvider.RenderProcedural("biblioteca sem janelas", 180, 320);

        byte[] signature = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];
        Assert.Equal(signature, png1[..8]);
        Assert.Equal(png1, png2);
        Assert.NotEqual(png1, other);

        using var bitmap = SKBitmap.Decode(png1);
        Assert.NotNull(bitmap);
        Assert.Equal(180, bitmap.Width);
        Assert.Equal(320, bitmap.Height);
    }

    [Fact]
    public async Task DemoImageProvider_generate_clamps_dimensions_and_reports_zero_cost()
    {
        var provider = new DemoImageProvider();
        var result = await provider.GenerateAsync(new Nexus.Application.Abstractions.ImageRequest { Prompt = "teste", Width = 10, Height = 99999 }, CancellationToken.None);
        Assert.True(result.IsDemo);
        Assert.Equal(0m, result.CostUsd);
        Assert.Equal("image/png", result.MimeType);
        Assert.Equal("png", result.FileExtension);
        Assert.Equal(64, result.Width);
        Assert.Equal(2560, result.Height);
        Assert.Contains("SIMULADO", result.License);
    }
}
