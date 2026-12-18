using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Nexus.Application.Common;
using Nexus.Application.Services;
using Nexus.Domain;
using Nexus.Domain.Entities;
using Nexus.Infrastructure.Persistence;

namespace Nexus.IntegrationTests;

[Collection(IntegrationCollection.Name)]
public sealed class PublishingAnalyticsIntegrationTests
{
    private readonly NeonTestFixture _fx;
    public PublishingAnalyticsIntegrationTests(NeonTestFixture fx) => _fx = fx;

    private sealed record SyntheticGraph(Guid ChannelId, Guid ProductionId, Guid VideoId);

    private static Channel NewChannel(Guid id, string suffix) => new()
    {
        Id = id,
        Name = $"IT Channel {suffix}",
        Slug = $"it-channel-{suffix}",
        Description = "Canal sintético criado pelos testes de integração.",
        CategoryFocus = "Mystery,History",
        TargetDurationSeconds = 30,
        MinReliabilityScore = 55,
        AutoPublish = true,
        IsActive = true,
        CreatedAt = DateTime.UtcNow,
        UpdatedAt = DateTime.UtcNow
    };

    private static Production NewProduction(Guid id, Channel channel, string suffix, bool isDemo, ProductionStatus status) => new()
    {
        Id = id,
        ReferenceCode = $"PRD-IT-{suffix}",
        ChannelId = channel.Id,
        IsDemo = isDemo,
        Status = status,
        Progress = 0,
        MaxRetries = 2,
        CreatedAt = DateTime.UtcNow,
        UpdatedAt = DateTime.UtcNow
    };

    private static Video NewVideo(Guid id, Channel channel, Production production, string suffix, bool isDemo, VideoQualityStatus quality, string relativePath) => new()
    {
        Id = id,
        Code = $"VID-IT-{suffix}",
        ProductionId = production.Id,
        ChannelId = channel.Id,
        Category = ContentCategory.Mystery,
        Title = $"[DEMO] Vídeo sintético de integração {suffix}",
        Description = "Descrição sintética usada apenas nos testes de integração.",
        FileName = Path.GetFileName(relativePath),
        RelativePath = relativePath,
        FileSizeBytes = 42,
        DurationSeconds = 15,
        Width = 1080,
        Height = 1920,
        Fps = 30,
        Sha256 = new string('a', 64),
        QualityStatus = quality,
        QualityScore = 92,
        QualityReportJson = "{\"passed\":true}",
        IsDemo = isDemo,
        Version = 1,
        CreatedAt = DateTime.UtcNow
    };

    private async Task CleanupAsync(SyntheticGraph g)
    {
        try
        {
            using var scope = _fx.Factory!.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<NexusDbContext>();
            var videoIds = await db.Videos.Where(v => v.ProductionId == g.ProductionId || v.ChannelId == g.ChannelId).Select(v => v.Id).ToListAsync();
            var pubIds = await db.Publications.Where(p => videoIds.Contains(p.VideoId) || p.ChannelId == g.ChannelId).Select(p => p.Id).ToListAsync();
            await db.Metrics.Where(m => videoIds.Contains(m.VideoId) || (m.PublicationId != null && pubIds.Contains(m.PublicationId.Value))).ExecuteDeleteAsync();
            if (pubIds.Count > 0)
            {
                await db.PublicationAttempts.Where(a => pubIds.Contains(a.PublicationId)).ExecuteDeleteAsync();
                await db.Revenues.Where(r => r.PublicationId != null && pubIds.Contains(r.PublicationId.Value)).ExecuteDeleteAsync();
            }
            await db.Publications.Where(p => pubIds.Contains(p.Id)).ExecuteDeleteAsync();
            await db.Revenues.Where(r => (r.ChannelId != null && r.ChannelId == g.ChannelId) || (r.VideoId != null && videoIds.Contains(r.VideoId.Value))).ExecuteDeleteAsync();
            await db.Costs.Where(c => c.ProductionId == g.ProductionId).ExecuteDeleteAsync();
            await db.SystemLogs.Where(l => l.ProductionId == g.ProductionId).ExecuteDeleteAsync();
            await db.AgentExecutions.Where(e => e.ProductionId == g.ProductionId).ExecuteDeleteAsync();
            await db.Videos.Where(v => videoIds.Contains(v.Id)).ExecuteDeleteAsync();
            await db.Productions.Where(p => p.Id == g.ProductionId || p.ChannelId == g.ChannelId).ExecuteDeleteAsync();
            await db.Channels.Where(c => c.Id == g.ChannelId).ExecuteDeleteAsync();
        }
        catch
        {
            // Limpeza best-effort: registros sintéticos remanescentes ficam apenas na branch de testes.
        }
    }

    private string CreatePlaceholderVideoFile(string suffix)
    {
        var rel = $"videos/it/{suffix}.mp4";
        var absolute = Path.Combine(_fx.StorageRoot, "videos", "it", suffix + ".mp4");
        Directory.CreateDirectory(Path.GetDirectoryName(absolute)!);
        File.WriteAllBytes(absolute, [0x00, 0x00, 0x00, 0x18, 0x66, 0x74, 0x79, 0x70]);
        return rel;
    }

    [TestDbFact]
    public async Task Prepare_publications_is_idempotent_creates_three_demo_targets_and_blocks_reproved_video()
    {
        var suffix = Guid.NewGuid().ToString("N")[..8];
        var graph = new SyntheticGraph(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var relativePath = CreatePlaceholderVideoFile(suffix);
        try
        {
            using var scope = _fx.Factory!.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<NexusDbContext>();
            var publishing = scope.ServiceProvider.GetRequiredService<PublishingService>();

            var channel = NewChannel(graph.ChannelId, suffix);
            var production = NewProduction(graph.ProductionId, channel, suffix, isDemo: true, ProductionStatus.ReadyToPublish);
            var video = NewVideo(graph.VideoId, channel, production, suffix, isDemo: true, VideoQualityStatus.Passed, relativePath);
            db.Channels.Add(channel);
            db.Productions.Add(production);
            db.Videos.Add(video);
            await db.SaveChangesAsync();

            var plan1 = await publishing.PreparePublicationsAsync(production, channel, video, CancellationToken.None);
            Assert.Equal(3, plan1.PublicationIds.Count);
            Assert.Contains("Modo demonstração", plan1.Message, StringComparison.OrdinalIgnoreCase);

            // Segunda chamada é idempotente: não duplica registros nem muda os IDs.
            var plan2 = await publishing.PreparePublicationsAsync(production, channel, video, CancellationToken.None);
            Assert.Equal(plan1.PublicationIds.OrderBy(x => x), plan2.PublicationIds.OrderBy(x => x));

            var pubs = await db.Publications.Where(p => p.VideoId == video.Id).ToListAsync();
            Assert.Equal(3, pubs.Count);
            Assert.Equal(
                new[] { Platform.YouTubeShorts, Platform.InstagramReels, Platform.TikTok },
                pubs.Select(p => p.Platform).OrderBy(p => p).ToArray());
            Assert.Equal(3, pubs.Select(p => p.IdempotencyKey).Distinct().Count());
            Assert.All(pubs, p =>
            {
                Assert.True(p.IsDemo);
                Assert.Null(p.PlatformAccountId);
                Assert.Equal(PublicationStatus.Pending, p.Status);
                Assert.Equal(PublishingService.BuildIdempotencyKey(video.Id, p.Platform, null), p.IdempotencyKey);
                Assert.EndsWith(":demo", p.IdempotencyKey);
                Assert.Equal(p.VideoId, video.Id);
                Assert.Equal(p.ChannelId, channel.Id);
            });

            // AutoPublish desligado: não prepara nada; bypass explícito reaproveita as mesmas publicações.
            channel.AutoPublish = false;
            await db.SaveChangesAsync();
            var blocked = await publishing.PreparePublicationsAsync(production, channel, video, CancellationToken.None);
            Assert.Empty(blocked.PublicationIds);
            Assert.Contains("Publicação automática desativada", blocked.Message, StringComparison.OrdinalIgnoreCase);
            var bypass = await publishing.PreparePublicationsAsync(production, channel, video, CancellationToken.None, bypassAutoPublish: true);
            Assert.Equal(plan1.PublicationIds.OrderBy(x => x), bypass.PublicationIds.OrderBy(x => x));

            // Vídeo reprovado no QC nunca gera publicação.
            video.QualityStatus = VideoQualityStatus.Failed;
            await db.SaveChangesAsync();
            await Assert.ThrowsAsync<ContentPolicyException>(() => publishing.PreparePublicationsAsync(production, channel, video, CancellationToken.None));
            await Assert.ThrowsAsync<ContentPolicyException>(() => publishing.PreparePublicationsAsync(production, channel, video, CancellationToken.None, bypassAutoPublish: true));

            // Produção real sem contas conectadas não inventa destinos.
            var realGraph = new SyntheticGraph(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
            try
            {
                var realChannel = NewChannel(realGraph.ChannelId, suffix + "r");
                var realProduction = NewProduction(realGraph.ProductionId, realChannel, suffix + "r", isDemo: false, ProductionStatus.ReadyToPublish);
                var realVideo = NewVideo(realGraph.VideoId, realChannel, realProduction, suffix + "r", isDemo: false, VideoQualityStatus.Passed, relativePath);
                db.Channels.Add(realChannel);
                db.Productions.Add(realProduction);
                db.Videos.Add(realVideo);
                await db.SaveChangesAsync();

                var noAccounts = await publishing.PreparePublicationsAsync(realProduction, realChannel, realVideo, CancellationToken.None);
                Assert.Empty(noAccounts.PublicationIds);
                Assert.Contains("Nenhuma conta de plataforma conectada", noAccounts.Message, StringComparison.OrdinalIgnoreCase);
                Assert.Equal(0, await db.Publications.CountAsync(p => p.VideoId == realVideo.Id));
            }
            finally
            {
                await CleanupAsync(realGraph);
            }
        }
        finally
        {
            await CleanupAsync(graph);
        }
    }

    [TestDbFact]
    public async Task PublishAll_publishes_demo_publications_without_external_calls_and_analytics_ignores_demo()
    {
        var suffix = Guid.NewGuid().ToString("N")[..8];
        var graph = new SyntheticGraph(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var relativePath = CreatePlaceholderVideoFile(suffix);
        try
        {
            using (var scope = _fx.Factory!.Services.CreateScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<NexusDbContext>();
                var publishing = scope.ServiceProvider.GetRequiredService<PublishingService>();

                var channel = NewChannel(graph.ChannelId, suffix);
                var production = NewProduction(graph.ProductionId, channel, suffix, isDemo: true, ProductionStatus.ReadyToPublish);
                var video = NewVideo(graph.VideoId, channel, production, suffix, isDemo: true, VideoQualityStatus.Passed, relativePath);
                db.Channels.Add(channel);
                db.Productions.Add(production);
                db.Videos.Add(video);
                await db.SaveChangesAsync();

                var plan = await publishing.PreparePublicationsAsync(production, channel, video, CancellationToken.None);
                Assert.Equal(3, plan.PublicationIds.Count);

                var result = await publishing.PublishAllForProductionAsync(production, video, channel, CancellationToken.None);
                Assert.True(result.AllPublished, $"Publicação demo deveria concluir: {result.Message}");
                Assert.True(result.AnyPublished);

                // O pipeline chama RefreshProductionPublishingStateAsync após publicar; aqui reproduzimos esse passo.
                await publishing.RefreshProductionPublishingStateAsync(production.Id, CancellationToken.None);

                db.ChangeTracker.Clear();
                var pubs = await db.Publications.AsNoTracking().Where(p => p.VideoId == video.Id).ToListAsync();
                Assert.Equal(3, pubs.Count);
                Assert.All(pubs, p =>
                {
                    Assert.True(p.IsDemo);
                    Assert.Equal(PublicationStatus.Published, p.Status);
                    Assert.Equal(1, p.Attempts);
                    Assert.NotNull(p.PublishedAt);
                    Assert.Null(p.NextRetryAt);
                    Assert.StartsWith("demo-", p.ExternalId);
                    Assert.StartsWith("https://demo.nexus.local/", p.ExternalUrl);
                });
                Assert.Contains(pubs, p => p.Platform == Platform.YouTubeShorts && p.ExternalUrl!.Contains("/youtube-shorts/"));
                Assert.Contains(pubs, p => p.Platform == Platform.InstagramReels && p.ExternalUrl!.Contains("/instagram-reels/"));
                Assert.Contains(pubs, p => p.Platform == Platform.TikTok && p.ExternalUrl!.Contains("/tiktok/"));

                var pubIds = pubs.Select(p => p.Id).ToList();
                var attempts = await db.PublicationAttempts.AsNoTracking().Where(a => pubIds.Contains(a.PublicationId)).ToListAsync();
                Assert.Equal(3, attempts.Count);
                Assert.All(attempts, a =>
                {
                    Assert.Equal(1, a.Attempt);
                    Assert.Equal("Published", a.Status);
                    Assert.Equal(200, a.HttpStatus);
                    Assert.StartsWith("[DEMO]", a.RequestSummary);
                    Assert.Contains("[DEMO]", a.RequestSummary); // RequestSummary inclui o marcador [DEMO]
                });

                var refreshedProduction = await db.Productions.AsNoTracking().FirstAsync(p => p.Id == production.Id);
                Assert.Equal(ProductionStatus.Published, refreshedProduction.Status);

                // Nenhum custo real pode ter sido gerado pela publicação demo.
                var realCosts = await db.Costs.AsNoTracking().CountAsync(c => c.ProductionId == production.Id && !c.IsDemo);
                Assert.Equal(0, realCosts);
            }

            // Analytics via API: publicações [DEMO] não entram em nenhum indicador.
            using var client = await _fx.CreateAuthenticatedClientAsync();
            using (var overview = await client.GetAsync($"/api/analytics/overview?channelId={graph.ChannelId}&days=30"))
            {
                Assert.Equal(HttpStatusCode.OK, overview.StatusCode);
                using var doc = await NeonTestFixture.ReadJsonAsync(overview);
                var root = doc.RootElement;
                Assert.False(root.GetProperty("hasData").GetBoolean());
                Assert.Equal(3, root.GetProperty("demoPublications").GetInt32());
                Assert.Equal(0, root.GetProperty("realPublications").GetInt32());
                Assert.Equal(0, root.GetProperty("publicationsWithMetrics").GetInt32());
                Assert.Equal(0, root.GetProperty("metricsSnapshots").GetInt32());
                Assert.Equal(0, root.GetProperty("byPlatform").GetArrayLength());
                Assert.Equal(0, root.GetProperty("byCategory").GetArrayLength());
                Assert.Equal(0, root.GetProperty("topVideos").GetArrayLength());
                Assert.Equal(0, root.GetProperty("series").GetArrayLength());
                var totals = root.GetProperty("totals");
                Assert.Equal(0, totals.GetProperty("views").GetInt64());
                Assert.Equal(0, totals.GetProperty("likes").GetInt64());
                Assert.Equal(0, totals.GetProperty("engagementRate").GetDouble());
                Assert.Contains("métricas reais", root.GetProperty("note").GetString() ?? string.Empty, StringComparison.OrdinalIgnoreCase);
            }

            using (var videos = await client.GetAsync($"/api/videos?channelId={graph.ChannelId}"))
            {
                Assert.Equal(HttpStatusCode.OK, videos.StatusCode);
                using var doc = await NeonTestFixture.ReadJsonAsync(videos);
                var item = Assert.Single(doc.RootElement.GetProperty("items").EnumerateArray());
                Assert.True(item.GetProperty("isDemo").GetBoolean());
                Assert.Equal("Passed", item.GetProperty("qualityStatus").GetString());
                Assert.Equal(3, item.GetProperty("publicationsTotal").GetInt32());
                Assert.Equal(3, item.GetProperty("publicationsPublished").GetInt32());
                Assert.False(item.GetProperty("metrics").GetProperty("available").GetBoolean());
                Assert.Equal(0, item.GetProperty("metrics").GetProperty("views").GetInt64());
                Assert.Equal($"/api/videos/{graph.VideoId}/stream", item.GetProperty("streamUrl").GetString());
            }

            using (var publications = await client.GetAsync($"/api/publications?channelId={graph.ChannelId}&pageSize=50"))
            {
                Assert.Equal(HttpStatusCode.OK, publications.StatusCode);
                using var doc = await NeonTestFixture.ReadJsonAsync(publications);
                var items = doc.RootElement.GetProperty("items").EnumerateArray().ToList();
                Assert.Equal(3, items.Count);
                Assert.All(items, i =>
                {
                    Assert.True(i.GetProperty("isDemo").GetBoolean());
                    Assert.Equal("Published", i.GetProperty("status").GetString());
                    Assert.StartsWith("https://demo.nexus.local/", i.GetProperty("externalUrl").GetString());
                    Assert.Equal(1, i.GetProperty("attemptsCount").GetInt32());
                    Assert.Equal(JsonValueKind.Null, i.GetProperty("latestMetrics").ValueKind);
                });
            }
        }
        finally
        {
            await CleanupAsync(graph);
        }
    }

    [TestDbFact]
    public async Task Analytics_overview_counts_only_real_publication_metrics()
    {
        var suffix = Guid.NewGuid().ToString("N")[..8];
        var graph = new SyntheticGraph(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var relativePath = CreatePlaceholderVideoFile(suffix);
        var now = DateTime.UtcNow;
        try
        {
            using (var scope = _fx.Factory!.Services.CreateScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<NexusDbContext>();
                var channel = NewChannel(graph.ChannelId, suffix);
                var production = NewProduction(graph.ProductionId, channel, suffix, isDemo: false, ProductionStatus.Published);
                var realVideo = NewVideo(graph.VideoId, channel, production, suffix, isDemo: false, VideoQualityStatus.Passed, relativePath);
                db.Channels.Add(channel);
                db.Productions.Add(production);
                db.Videos.Add(realVideo);
                await db.SaveChangesAsync();

                var realPub = new Publication
                {
                    VideoId = realVideo.Id,
                    ChannelId = channel.Id,
                    Platform = Platform.YouTubeShorts,
                    Status = PublicationStatus.Published,
                    Title = realVideo.Title,
                    Description = realVideo.Description,
                    IdempotencyKey = PublishingService.BuildIdempotencyKey(realVideo.Id, Platform.YouTubeShorts, null),
                    IsDemo = false,
                    Attempts = 1,
                    MaxAttempts = 5,
                    PublishedAt = now.AddDays(-3),
                    ExternalId = $"yt-it-{suffix}",
                    ExternalUrl = $"https://www.youtube.com/shorts/it-{suffix}",
                    CreatedAt = now.AddDays(-3),
                    UpdatedAt = now.AddDays(-3)
                };
                db.Publications.Add(realPub);
                await db.SaveChangesAsync();

                // Duas coletas reais da mesma publicação: o overview usa apenas a mais recente.
                db.Metrics.Add(new Metric
                {
                    VideoId = realVideo.Id, PublicationId = realPub.Id, Platform = Platform.YouTubeShorts, CapturedAt = now.AddDays(-2),
                    Views = 500, Likes = 40, Comments = 10, Shares = 5, FollowersGained = 3
                });
                db.Metrics.Add(new Metric
                {
                    VideoId = realVideo.Id, PublicationId = realPub.Id, Platform = Platform.YouTubeShorts, CapturedAt = now.AddHours(-1),
                    Views = 1000, Likes = 100, Comments = 20, Shares = 10, Saves = 25, RetentionRate = 55.5, FollowersGained = 7
                });

                // Publicação [DEMO] com "métrica" fabricada nunca pode contaminar os indicadores reais.
                // O modelo é 1 vídeo por produção (relação 1:1), então o vídeo demo usa uma produção própria.
                var demoProduction = NewProduction(Guid.NewGuid(), channel, suffix + "d", isDemo: true, ProductionStatus.Published);
                var demoVideo = NewVideo(Guid.NewGuid(), channel, demoProduction, suffix + "d", isDemo: true, VideoQualityStatus.Passed, relativePath);
                db.Productions.Add(demoProduction);
                db.Videos.Add(demoVideo);
                await db.SaveChangesAsync();
                var demoPub = new Publication
                {
                    VideoId = demoVideo.Id,
                    ChannelId = channel.Id,
                    Platform = Platform.TikTok,
                    Status = PublicationStatus.Published,
                    Title = demoVideo.Title,
                    Description = demoVideo.Description,
                    IdempotencyKey = PublishingService.BuildIdempotencyKey(demoVideo.Id, Platform.TikTok, null),
                    IsDemo = true,
                    Attempts = 1,
                    MaxAttempts = 5,
                    PublishedAt = now.AddHours(-2),
                    ExternalId = $"demo-tiktok-{suffix}",
                    ExternalUrl = $"https://demo.nexus.local/tiktok/{suffix}",
                    CreatedAt = now.AddHours(-2),
                    UpdatedAt = now.AddHours(-2)
                };
                db.Publications.Add(demoPub);
                await db.SaveChangesAsync();
                db.Metrics.Add(new Metric
                {
                    VideoId = demoVideo.Id, PublicationId = demoPub.Id, Platform = Platform.TikTok, CapturedAt = now.AddMinutes(-30),
                    Views = 999999, Likes = 999999, Comments = 1, Shares = 1
                });
                await db.SaveChangesAsync();
            }

            using var client = await _fx.CreateAuthenticatedClientAsync();
            using var overview = await client.GetAsync($"/api/analytics/overview?channelId={graph.ChannelId}&days=30");
            var raw = await overview.Content.ReadAsStringAsync();
            Assert.True(overview.StatusCode == HttpStatusCode.OK, $"Overview retornou {(int)overview.StatusCode}: {raw}");
            using var doc = JsonDocument.Parse(raw);
            var root = doc.RootElement;

            Assert.True(root.GetProperty("hasData").GetBoolean(), $"Overview inesperado para o canal sintético: {raw}");
            Assert.Equal(1, root.GetProperty("realPublications").GetInt32());
            Assert.Equal(1, root.GetProperty("demoPublications").GetInt32());
            Assert.Equal(1, root.GetProperty("publicationsWithMetrics").GetInt32());
            Assert.Equal(2, root.GetProperty("metricsSnapshots").GetInt32());

            var totals = root.GetProperty("totals");
            Assert.Equal(1000, totals.GetProperty("views").GetInt64());
            Assert.Equal(100, totals.GetProperty("likes").GetInt64());
            Assert.Equal(20, totals.GetProperty("comments").GetInt64());
            Assert.Equal(10, totals.GetProperty("shares").GetInt64());
            Assert.Equal(7, totals.GetProperty("followersGained").GetInt64());
            Assert.Equal(13.0, totals.GetProperty("engagementRate").GetDouble(), 3);
            Assert.Equal(1000.0, totals.GetProperty("avgViewsPerPublication").GetDouble(), 3);

            var byPlatform = root.GetProperty("byPlatform").EnumerateArray().ToList();
            var platform = Assert.Single(byPlatform);
            Assert.Equal("YouTubeShorts", platform.GetProperty("platform").GetString());
            Assert.Equal(1000, platform.GetProperty("views").GetInt64());
            Assert.Equal(13.0, platform.GetProperty("engagementRate").GetDouble(), 3);

            var top = Assert.Single(root.GetProperty("topVideos").EnumerateArray());
            Assert.Equal(graph.VideoId, top.GetProperty("videoId").GetGuid());
            Assert.Equal(1000, top.GetProperty("views").GetInt64());

            var series = root.GetProperty("series").EnumerateArray().ToList();
            Assert.Equal(2, series.Count);
            Assert.Equal(500, series[0].GetProperty("views").GetInt64());
            Assert.Equal(1000, series[1].GetProperty("views").GetInt64());
        }
        finally
        {
            await CleanupAsync(graph);
        }
    }
}
