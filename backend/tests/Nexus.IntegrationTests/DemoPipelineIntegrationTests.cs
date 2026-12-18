using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Nexus.Application.Services;
using Nexus.Domain;
using Nexus.Infrastructure.Media;
using Nexus.Infrastructure.Persistence;
using Xunit.Abstractions;

namespace Nexus.IntegrationTests;

/// <summary>
/// Teste pesado (opt-in por NEXUS_TEST_RUN_PIPELINE=true): executa o pipeline COMPLETO de demonstração
/// (pesquisa → roteiro → storyboard → TTS → imagens procedurais → renderização FFmpeg → QC → publicação demo)
/// contra a branch Neon de testes, sem gasto real e sem chamadas a APIs externas de IA.
/// Requer FFmpeg/FFprobe disponíveis (FFMPEG_PATH/FFPROBE_PATH ou PATH).
/// </summary>
[Collection(IntegrationCollection.Name)]
public sealed class DemoPipelineIntegrationTests
{
    private readonly NeonTestFixture _fx;
    private readonly ITestOutputHelper _output;

    public DemoPipelineIntegrationTests(NeonTestFixture fx, ITestOutputHelper output)
    {
        _fx = fx;
        _output = output;
    }

    [TestDbPipelineFact]
    public async Task Full_demo_pipeline_runs_end_to_end_through_api_and_publishes_demo_versions()
    {
        using var client = await _fx.CreateAuthenticatedClientAsync();
        var key = "it-pipeline-" + Guid.NewGuid().ToString("N");
        Guid? productionId = null;
        try
        {
            using (var created = await client.PostAsJsonAsync("/api/productions", new { isDemo = true, topicHint = "Teste de integração do pipeline completo", idempotencyKey = key }))
            {
                var raw = await created.Content.ReadAsStringAsync();
                Assert.True(created.StatusCode == HttpStatusCode.Created, $"Esperava 201 ao enfileirar demo, veio {(int)created.StatusCode}: {raw}");
                using var doc = JsonDocument.Parse(raw);
                productionId = doc.RootElement.GetProperty("production").GetProperty("id").GetGuid();
            }

            var id = productionId.Value;
            var sw = Stopwatch.StartNew();
            using (var scope = _fx.Factory!.Services.CreateScope())
            {
                var ffmpeg = scope.ServiceProvider.GetRequiredService<FfmpegTools>();
                Assert.True(File.Exists(ffmpeg.FfmpegPath), $"FFmpeg não encontrado em '{ffmpeg.FfmpegPath}'. Defina FFMPEG_PATH/FFPROBE_PATH ou instale o FFmpeg no PATH.");

                var pipeline = scope.ServiceProvider.GetRequiredService<ProductionPipeline>();
                var result = await pipeline.RunAsync(id, CancellationToken.None);
                sw.Stop();
                _output.WriteLine($"Pipeline demo concluído em {sw.Elapsed.TotalSeconds:0.0}s: outcome={result.Outcome}, status={result.Status}, mensagem={result.Message}");

                Assert.True(result.Outcome == ProductionRunOutcome.Finished, $"Pipeline demo não concluiu: {result.Outcome} / {result.Status} — {result.Message}");
                Assert.Equal(ProductionStatus.Published, result.Status);

                var db = scope.ServiceProvider.GetRequiredService<NexusDbContext>();
                var production = await db.Productions.AsNoTracking().FirstAsync(p => p.Id == id);
                Assert.True(production.IsDemo);
                Assert.Equal(ProductionStatus.Published, production.Status);
                Assert.Equal(100, production.Progress);
                Assert.Null(production.ErrorMessage);
                Assert.Null(production.FailedStep);
                Assert.NotNull(production.ScriptId);
                Assert.NotNull(production.ResearchId);

                var video = await db.Videos.AsNoTracking().FirstOrDefaultAsync(v => v.ProductionId == id);
                Assert.NotNull(video);
                Assert.True(video!.IsDemo);
                Assert.Equal(VideoQualityStatus.Passed, video.QualityStatus);
                Assert.True(video.QualityScore > 0);
                Assert.True(video.DurationSeconds >= 3, $"Duração do vídeo demo: {video.DurationSeconds}s");
                var absoluteVideo = Path.Combine(_fx.StorageRoot, video.RelativePath);
                Assert.True(File.Exists(absoluteVideo), $"Arquivo de vídeo não encontrado: {video.RelativePath}");
                var fileSize = new FileInfo(absoluteVideo).Length;
                Assert.True(fileSize > 10_000, $"Arquivo de vídeo muito pequeno ({fileSize} bytes).");

                var script = await db.Scripts.AsNoTracking().FirstOrDefaultAsync(s => s.Id == production.ScriptId);
                Assert.NotNull(script);
                Assert.True(script!.IsDemo);
                Assert.False(string.IsNullOrWhiteSpace(script.Narration));

                var pubs = await db.Publications.AsNoTracking().Where(p => p.VideoId == video.Id).ToListAsync();
                Assert.Equal(3, pubs.Count);
                Assert.All(pubs, p =>
                {
                    Assert.True(p.IsDemo);
                    Assert.Equal(PublicationStatus.Published, p.Status);
                    Assert.Equal(1, p.Attempts);
                    Assert.StartsWith("https://demo.nexus.local/", p.ExternalUrl);
                    Assert.NotNull(p.PublishedAt);
                });
                var pubIds = pubs.Select(p => p.Id).ToList();
                Assert.Equal(3, await db.PublicationAttempts.AsNoTracking().CountAsync(a => pubIds.Contains(a.PublicationId) && a.Status == "Published"));
                Assert.True(await db.SystemLogs.AsNoTracking().CountAsync(l => l.ProductionId == id) >= 5);

                var costs = await db.Costs.AsNoTracking().Where(c => c.ProductionId == id).ToListAsync();
                Assert.All(costs, c => Assert.True(c.IsDemo));
                _output.WriteLine($"Vídeo demo: {video.Code}, {video.DurationSeconds:0.0}s, {fileSize / 1024.0 / 1024.0:0.00} MB, QC {video.QualityScore}/100; custos registrados: {costs.Count} (todos demo).");
            }

            // Conferência pela API autenticada (mesmos dados que o dashboard consome).
            using (var get = await client.GetAsync($"/api/productions/{id}"))
            {
                Assert.Equal(HttpStatusCode.OK, get.StatusCode);
                using var doc = await NeonTestFixture.ReadJsonAsync(get);
                var prod = doc.RootElement.GetProperty("production");
                Assert.Equal("Published", prod.GetProperty("status").GetString());
                Assert.Equal(100, prod.GetProperty("progress").GetInt32());
                Assert.True(prod.GetProperty("isDemo").GetBoolean());
                Assert.Equal(JsonValueKind.Null, prod.GetProperty("errorMessage").ValueKind);
                var video = doc.RootElement.GetProperty("video");
                Assert.NotEqual(JsonValueKind.Null, video.ValueKind);
                Assert.Equal("Passed", video.GetProperty("qualityStatus").GetString());
                var script = doc.RootElement.GetProperty("script");
                Assert.NotEqual(JsonValueKind.Null, script.ValueKind);
                Assert.True(script.GetProperty("isDemo").GetBoolean());
            }

            using (var pubs = await client.GetAsync($"/api/publications?productionId={id}&pageSize=50"))
            {
                Assert.Equal(HttpStatusCode.OK, pubs.StatusCode);
                using var doc = await NeonTestFixture.ReadJsonAsync(pubs);
                var items = doc.RootElement.GetProperty("items").EnumerateArray().ToList();
                Assert.Equal(3, items.Count);
                Assert.All(items, i =>
                {
                    Assert.Equal("Published", i.GetProperty("status").GetString());
                    Assert.True(i.GetProperty("isDemo").GetBoolean());
                    Assert.StartsWith("https://demo.nexus.local/", i.GetProperty("externalUrl").GetString());
                });
            }
        }
        finally
        {
            // A produção demo concluída é mantida na branch de testes como evidência da execução (não é cancelável após Published).
            _ = productionId;
        }
    }
}
