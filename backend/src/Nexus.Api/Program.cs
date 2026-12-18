using System.Text;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Mvc;
using Microsoft.IdentityModel.Tokens;
using Nexus.Api.Support;
using Nexus.Infrastructure;
using Nexus.Infrastructure.Configuration;
using Nexus.Infrastructure.Persistence;

// Carrega .env / .env.local (raiz do repositório ou diretório da API) sem sobrescrever variáveis já definidas no ambiente.
var envCandidates = BuildEnvCandidates(Directory.GetCurrentDirectory(), AppContext.BaseDirectory);
EnvFileLoader.LoadIfExists(envCandidates.Where(p => p.EndsWith(".env", StringComparison.OrdinalIgnoreCase)).ToArray());
EnvFileLoader.LoadIfExists(envCandidates.Where(p => p.EndsWith(".env.local", StringComparison.OrdinalIgnoreCase)).ToArray());

var builder = WebApplication.CreateBuilder(args);

// ---------- Serviços do NEXUS (Neon PostgreSQL, provedores, pipeline, workers) ----------
builder.Services.AddNexusInfrastructure(builder.Configuration, builder.Environment.ContentRootPath);

// ---------- JSON: enums como texto (strings legíveis no frontend) ----------
builder.Services.AddControllers().AddJsonOptions(options =>
{
    options.JsonSerializerOptions.Converters.Add(new JsonStringEnumConverter());
});
builder.Services.Configure<ApiBehaviorOptions>(options =>
{
    options.InvalidModelStateResponseFactory = context =>
    {
        var errors = context.ModelState
            .Where(kv => kv.Value?.Errors.Count > 0)
            .ToDictionary(kv => kv.Key, kv => kv.Value!.Errors.Select(e => string.IsNullOrWhiteSpace(e.ErrorMessage) ? "Valor inválido." : e.ErrorMessage).ToArray());
        var problem = new ValidationProblemDetails(errors)
        {
            Status = StatusCodes.Status400BadRequest,
            Title = "Dados inválidos",
            Detail = "Um ou mais campos da requisição estão inválidos."
        };
        return new BadRequestObjectResult(problem);
    };
});

// ---------- Autenticação JWT do administrador ----------
var jwtSecret = builder.Configuration["JWT_SECRET"];
if (string.IsNullOrWhiteSpace(jwtSecret) || jwtSecret.Length < 32)
{
    if (builder.Environment.IsDevelopment())
    {
        // Em desenvolvimento, sem JWT_SECRET, usa chave efêmera (sessões expiram ao reiniciar). Nunca é usada em produção.
        jwtSecret = Convert.ToBase64String(System.Security.Cryptography.RandomNumberGenerator.GetBytes(48));
        Console.WriteLine("[NEXUS] Aviso: JWT_SECRET não definido; usando chave efêmera de desenvolvimento. Defina JWT_SECRET no .env.local.");
    }
    else
    {
        throw new InvalidOperationException("Defina JWT_SECRET com pelo menos 32 caracteres antes de iniciar o NEXUS em produção.");
    }
}

builder.Services.AddSingleton(new JwtSigningKey(jwtSecret));
builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
    .AddJwtBearer(options =>
    {
        options.TokenValidationParameters = new TokenValidationParameters
        {
            ValidateIssuer = true,
            ValidIssuer = JwtTokenService.Issuer,
            ValidateAudience = true,
            ValidAudience = JwtTokenService.Audience,
            ValidateIssuerSigningKey = true,
            IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwtSecret)),
            ValidateLifetime = true,
            ClockSkew = TimeSpan.FromMinutes(1)
        };
    });
builder.Services.AddAuthorization();

// ---------- CORS para o dashboard React ----------
var frontendOrigins = (builder.Configuration["FRONTEND_URL"] ?? "http://localhost:5173")
    .Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
    .Select(o => o.TrimEnd('/'))
    .Distinct(StringComparer.OrdinalIgnoreCase)
    .ToList();
builder.Services.AddCors(options =>
{
    options.AddPolicy("frontend", policy =>
    {
        if (builder.Environment.IsDevelopment())
        {
            policy.SetIsOriginAllowed(origin => frontendOrigins.Contains(origin, StringComparer.OrdinalIgnoreCase)
                || Uri.TryCreate(origin, UriKind.Absolute, out var uri) && uri.Host is "localhost" or "127.0.0.1");
        }
        else
        {
            policy.WithOrigins(frontendOrigins.ToArray());
        }
        policy.AllowAnyHeader().AllowAnyMethod().WithExposedHeaders("Content-Range", "Accept-Ranges", "Content-Length");
    });
});

// ---------- OpenAPI / Swagger (desenvolvimento) ----------
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen();

var app = builder.Build();

// ---------- Migração (conexão direta) + semeadura idempotente ----------
using (var scope = app.Services.CreateScope())
{
    var startupLogger = scope.ServiceProvider.GetRequiredService<ILoggerFactory>().CreateLogger("Nexus.Startup");
    try
    {
        await DatabaseBootstrapper.MigrateAndSeedAsync(scope.ServiceProvider, builder.Configuration, startupLogger);
    }
    catch (Exception ex)
    {
        startupLogger.LogCritical(ex, "Falha ao preparar o banco de dados Neon na inicialização.");
        throw;
    }
}

app.UseMiddleware<ExceptionHandlingMiddleware>();

if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI();
}

app.UseCors("frontend");
app.UseAuthentication();
app.UseAuthorization();
app.MapControllers();

app.Run();

static IEnumerable<string> BuildEnvCandidates(string currentDirectory, string baseDirectory)
{
    var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    foreach (var start in new[] { currentDirectory, baseDirectory })
    {
        var dir = new DirectoryInfo(start);
        for (var depth = 0; depth < 7 && dir is not null; depth++, dir = dir.Parent)
        {
            foreach (var name in new[] { ".env", ".env.local" })
            {
                var candidate = Path.Combine(dir.FullName, name);
                if (seen.Add(candidate) && File.Exists(candidate)) yield return candidate;
            }
        }
    }
}

public partial class Program;
