using System.Diagnostics;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Nexus.Api.Support;
using Nexus.Application.Abstractions;
using Nexus.Infrastructure.Media;
using Nexus.Infrastructure.Persistence;

namespace Nexus.Api.Controllers;

[ApiController]
[Route("api/health")]
[AllowAnonymous]
public sealed class HealthController : ControllerBase
{
    private readonly NexusDbContext _db;
    private readonly IStorageService _storage;
    private readonly FfmpegTools _ffmpeg;

    public HealthController(NexusDbContext db, IStorageService storage, FfmpegTools ffmpeg)
    {
        _db = db;
        _storage = storage;
        _ffmpeg = ffmpeg;
    }

    [HttpGet("live")]
    public IActionResult Live() => Ok(new { status = "ok", service = "nexus-api", time = DateTime.UtcNow });

    [HttpGet]
    public async Task<IActionResult> Get(CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        bool dbOk;
        string? dbError = null;
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(8));
            dbOk = await _db.Database.CanConnectAsync(cts.Token);
            if (dbOk)
            {
                // Consulta real (tabela admin_users) para confirmar banco migrado e pool saudável.
                _ = await _db.AdminUsers.AsNoTracking().AnyAsync(cts.Token);
            }
            else dbError = "Não foi possível conectar ao banco.";
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            dbOk = false;
            dbError = "Falha ao consultar o banco de dados.";
        }
        var dbMs = sw.ElapsedMilliseconds;

        var storageOk = false;
        try
        {
            _storage.EnsureDirectory("health");
            var probe = Path.Combine("health", $".probe-{Guid.NewGuid():N}");
            var absolute = _storage.GetAbsolutePath(probe);
            await System.IO.File.WriteAllTextAsync(absolute, "ok", ct);
            System.IO.File.Delete(absolute);
            storageOk = true;
        }
        catch { storageOk = false; }

        var (ffmpegOk, ffmpegVersion) = IntegrationCatalog.CheckFfmpeg(_ffmpeg.FfmpegPath);
        var healthy = dbOk && storageOk;
        var payload = new
        {
            status = healthy ? "healthy" : "degraded",
            service = "nexus-api",
            time = DateTime.UtcNow,
            version = typeof(HealthController).Assembly.GetName().Version?.ToString() ?? "1.0.0",
            components = new
            {
                database = new { ok = dbOk, latencyMs = dbMs, error = dbError },
                storage = new { ok = storageOk },
                ffmpeg = new { ok = ffmpegOk, version = ffmpegVersion }
            }
        };
        return healthy ? Ok(payload) : StatusCode(503, payload);
    }
}
