using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Nexus.Api.Support;

namespace Nexus.Api.Controllers;

/// <summary>Status público de configuração (apenas NOMES de variáveis ausentes, nunca valores).</summary>
[ApiController]
[Route("api/config")]
[AllowAnonymous]
public sealed class ConfigController : ControllerBase
{
    private readonly IServiceProvider _services;
    private readonly IConfiguration _config;
    private readonly IHostEnvironment _env;

    public ConfigController(IServiceProvider services, IConfiguration config, IHostEnvironment env)
    {
        _services = services;
        _config = config;
        _env = env;
    }

    [HttpGet("status")]
    public IActionResult Status()
    {
        var status = IntegrationCatalog.Build(_services, _config);
        return Ok(new { environment = _env.EnvironmentName, status });
    }
}
