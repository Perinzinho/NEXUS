using System.Diagnostics;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Nexus.Infrastructure.Persistence;

namespace Nexus.Api.Controllers;

/// <summary>Endpoint de saúde raiz usado pelo Render (GET /health).
/// Não expõe credenciais, connection strings nem detalhes internos do sistema.</summary>
[ApiController]
[Route("health")]
[AllowAnonymous]
public sealed class RootHealthController : ControllerBase
{
    private readonly IServiceProvider _services;

    public RootHealthController(IServiceProvider services) => _services = services;

    [HttpGet]
    public async Task<IActionResult> Get(CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        bool dbOk = false;
        string? dbError = null;

        try
        {
            var db = _services.GetService<NexusDbContext>();
            if (db is not null)
            {
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                cts.CancelAfter(TimeSpan.FromSeconds(8));
                dbOk = await db.Database.CanConnectAsync(cts.Token);
                if (!dbOk) dbError = "Não foi possível conectar ao banco.";
            }
            else
            {
                dbError = "Banco de dados não configurado.";
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            dbOk = false;
            dbError = "Falha ao consultar o banco de dados.";
        }

        var healthy = dbOk;
        var payload = new
        {
            status = healthy ? "healthy" : "degraded",
            service = "nexus-api",
            time = DateTime.UtcNow,
            components = new
            {
                database = new { ok = dbOk, latencyMs = sw.ElapsedMilliseconds, error = dbError }
            }
        };
        return healthy ? Ok(payload) : StatusCode(503, payload);
    }
}
