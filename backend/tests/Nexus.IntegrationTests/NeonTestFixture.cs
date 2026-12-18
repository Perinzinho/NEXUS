using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Nexus.Application.Abstractions;
using Nexus.Domain.Entities;
using Nexus.Infrastructure.Neon;
using Nexus.Infrastructure.Persistence;

namespace Nexus.IntegrationTests;

/// <summary>
/// Fixture dos testes de integração: sobe a API real (WebApplicationFactory) contra uma BRANCH NEON DEDICADA DE TESTES.
/// - Sem NEXUS_TEST_DATABASE_URL definido, os testes são IGNORADOS (skip), sem tocar em banco algum.
/// - Guarda de segurança: recusa executar se a URL de teste apontar para o mesmo endpoint do DATABASE_URL do .env.local.
/// - Workers ficam desligados (WORKERS_ENABLED=false); migrações e semeadura rodam na inicialização (SKIP_MIGRATIONS=false).
/// - Armazenamento local vai para uma pasta temporária descartável, nunca para o storage do projeto.
/// </summary>
public sealed class NeonTestFixture : IAsyncLifetime
{
    public const string PooledUrlEnvVar = "NEXUS_TEST_DATABASE_URL";
    public const string UnpooledUrlEnvVar = "NEXUS_TEST_DATABASE_URL_UNPOOLED";
    public const string RunPipelineEnvVar = "NEXUS_TEST_RUN_PIPELINE";

    // Credenciais exclusivas do banco de testes (não são usadas em nenhum ambiente real).
    public const string AdminEmail = "integration-admin@nexus.test";
    public const string AdminPassword = "Nexus#Integration#Test#2026";
    public const string TestJwtSecret = "nexus-integration-tests-jwt-secret-0123456789-ABCDEFGHIJKLMNOPQRSTUVWXYZ";
    public const string TestTokenKey = "nexus-integration-tests-token-encryption-key-0123456789-ABCDEF";

    private readonly Dictionary<string, string?> _originalEnv = new(StringComparer.Ordinal);
    private string? _storageRoot;

    public string? SkipReason { get; private set; }
    public string RepoRoot { get; private set; } = string.Empty;
    public string ApiContentRoot { get; private set; } = string.Empty;
    public string PooledUrl { get; private set; } = string.Empty;
    public string StorageRoot => _storageRoot ?? throw new InvalidOperationException("Fixture não inicializada.");
    public NexusApiFactory? Factory { get; private set; }
    public HttpClient Client { get; private set; } = null!;

    public async Task InitializeAsync()
    {
        var pooled = Environment.GetEnvironmentVariable(PooledUrlEnvVar)?.Trim();
        var unpooled = Environment.GetEnvironmentVariable(UnpooledUrlEnvVar)?.Trim();
        if (string.IsNullOrWhiteSpace(pooled))
        {
            SkipReason = $"Defina {PooledUrlEnvVar} (e {UnpooledUrlEnvVar}) com a URL de uma branch Neon dedicada de testes para executar os testes de integração.";
            return;
        }
        if (string.IsNullOrWhiteSpace(unpooled)) unpooled = pooled;

        if (!NeonConnectionStringFactory.IsNeonHost(pooled) || !NeonConnectionStringFactory.IsNeonHost(unpooled))
            throw new InvalidOperationException("Os testes de integração exigem uma branch Neon (hosts *.neon.tech); outro banco não é permitido.");

        RepoRoot = FindRepoRoot();
        ApiContentRoot = Path.Combine(RepoRoot, "backend", "src", "Nexus.Api");
        PooledUrl = pooled;

        EnsureDedicatedBranch(pooled);

        _storageRoot = Path.Combine(Path.GetTempPath(), "nexus-integration-storage-" + Guid.NewGuid().ToString("N"));

        // Variáveis definidas ANTES de criar o host: o Program lê JWT_SECRET/DATABASE_URL antes do Build e o
        // EnvFileLoader não sobrescreve variáveis já presentes no processo (logo o .env.local não vaza para os testes).
        SetEnv("DATABASE_URL", pooled);
        SetEnv("DATABASE_URL_UNPOOLED", unpooled);
        SetEnv("JWT_SECRET", TestJwtSecret);
        SetEnv("TOKEN_ENCRYPTION_KEY", TestTokenKey);
        SetEnv("ADMIN_EMAIL", AdminEmail);
        SetEnv("ADMIN_PASSWORD", AdminPassword);
        SetEnv("ADMIN_NAME", "Administrador de Integração");
        SetEnv("WORKERS_ENABLED", "false");
        SetEnv("SKIP_MIGRATIONS", "false");
        SetEnv("STORAGE_ROOT", _storageRoot);
        SetEnv("FRONTEND_URL", "http://localhost:5173");
        SetEnv("ASPNETCORE_ENVIRONMENT", "Development");
        // Garante que nenhum teste use provedores reais herdados do .env.local por acidente.
        SetEnv("LLM_PROVIDER", "auto");
        SetEnv("TTS_PROVIDER", "auto");
        SetEnv("IMAGE_PROVIDER", "auto");
        SetEnv("SEARCH_PROVIDER", "auto");

        Factory = new NexusApiFactory(ApiContentRoot);
        Client = Factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, HandleCookies = false });

        // Aquece o host (executa migração + semeadura idempotentes na branch de testes).
        using var response = await Client.GetAsync("/api/health/live");
        response.EnsureSuccessStatusCode();

        // Administrador exclusivo dos testes, com senha conhecida apenas neste processo.
        await EnsureTestAdminAsync();
    }

    public Task DisposeAsync()
    {
        try { Client?.Dispose(); } catch { /* ignorado */ }
        try { Factory?.Dispose(); } catch { /* ignorado */ }

        foreach (var (key, value) in _originalEnv)
        {
            try { Environment.SetEnvironmentVariable(key, value); } catch { /* ignorado */ }
        }
        _originalEnv.Clear();

        if (_storageRoot is not null)
        {
            try { if (Directory.Exists(_storageRoot)) Directory.Delete(_storageRoot, recursive: true); } catch { /* ignorado */ }
        }
        return Task.CompletedTask;
    }

    public HttpClient NewClient() =>
        Factory!.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, HandleCookies = false });

    public async Task<HttpClient> CreateAuthenticatedClientAsync()
    {
        var client = NewClient();
        using var response = await client.PostAsJsonAsync("/api/auth/login", new { email = AdminEmail, password = AdminPassword });
        response.EnsureSuccessStatusCode();
        var body = await response.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(body);
        var token = doc.RootElement.GetProperty("token").GetString();
        if (string.IsNullOrWhiteSpace(token)) throw new InvalidOperationException("Login de teste não retornou token.");
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client;
    }

    public static async Task<JsonDocument> ReadJsonAsync(HttpResponseMessage response)
    {
        var raw = await response.Content.ReadAsStringAsync();
        return JsonDocument.Parse(raw);
    }

    private async Task EnsureTestAdminAsync()
    {
        using var scope = Factory!.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<NexusDbContext>();
        var hasher = scope.ServiceProvider.GetRequiredService<IPasswordHasher>();
        var existing = await db.AdminUsers.FirstOrDefaultAsync(u => u.Email == AdminEmail);
        if (existing is null)
        {
            db.AdminUsers.Add(new AdminUser
            {
                Name = "Administrador de Integração",
                Email = AdminEmail,
                PasswordHash = hasher.Hash(AdminPassword),
                Role = "Admin",
                IsActive = true,
                CreatedAt = DateTime.UtcNow
            });
        }
        else
        {
            existing.PasswordHash = hasher.Hash(AdminPassword);
            existing.IsActive = true;
            existing.Role = "Admin";
        }
        await db.SaveChangesAsync();
    }

    private void SetEnv(string key, string value)
    {
        if (!_originalEnv.ContainsKey(key)) _originalEnv[key] = Environment.GetEnvironmentVariable(key);
        Environment.SetEnvironmentVariable(key, value);
    }

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "backend", "src", "Nexus.Api", "Nexus.Api.csproj"))) return dir.FullName;
            dir = dir.Parent;
        }
        throw new InvalidOperationException("Raiz do repositório NEXUS não encontrada a partir de " + AppContext.BaseDirectory);
    }

    /// <summary>Recusa executar testes contra o mesmo endpoint Neon configurado em .env.local para desenvolvimento.</summary>
    private static void EnsureDedicatedBranch(string testUrl)
    {
        try
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir is not null)
            {
                var envLocal = Path.Combine(dir.FullName, ".env.local");
                if (File.Exists(envLocal))
                {
                    var liveLine = File.ReadAllLines(envLocal)
                        .Select(l => l.Trim())
                        .FirstOrDefault(l => l.StartsWith("DATABASE_URL=", StringComparison.Ordinal));
                    if (liveLine is not null)
                    {
                        var liveUrl = liveLine["DATABASE_URL=".Length..].Trim().Trim('"', '\'');
                        if (NormalizeEndpoint(liveUrl) == NormalizeEndpoint(testUrl))
                            throw new InvalidOperationException(
                                $"{PooledUrlEnvVar} aponta para o mesmo endpoint do DATABASE_URL de desenvolvimento (.env.local). " +
                                "Use uma branch Neon dedicada de testes — os testes nunca devem rodar contra o banco de desenvolvimento.");
                    }
                    break;
                }
                dir = dir.Parent;
            }
        }
        catch (InvalidOperationException) { throw; }
        catch { /* se não for possível ler .env.local, segue apenas com o gate por variável de ambiente */ }
    }

    private static string? NormalizeEndpoint(string url)
    {
        if (!Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri)) return null;
        var labels = uri.Host.Split('.').ToList();
        if (labels.Count > 0 && labels[0].EndsWith("-pooler", StringComparison.OrdinalIgnoreCase))
            labels[0] = labels[0][..^"-pooler".Length];
        return string.Join('.', labels).ToLowerInvariant();
    }
}

public sealed class NexusApiFactory : WebApplicationFactory<Program>
{
    private readonly string _contentRoot;
    public NexusApiFactory(string contentRoot) => _contentRoot = contentRoot;

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseContentRoot(_contentRoot);
        builder.UseEnvironment("Development");
        builder.ConfigureLogging(logging => logging.SetMinimumLevel(LogLevel.Warning));
    }
}

[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class IntegrationCollection : ICollectionFixture<NeonTestFixture>
{
    public const string Name = "integration-neon";
}

/// <summary>Fact que só roda quando NEXUS_TEST_DATABASE_URL está definido; caso contrário aparece como ignorado (skip).</summary>
public sealed class TestDbFactAttribute : FactAttribute
{
    public TestDbFactAttribute()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(NeonTestFixture.PooledUrlEnvVar)))
            Skip = $"Defina {NeonTestFixture.PooledUrlEnvVar} (branch Neon dedicada de testes) para executar.";
    }
}

/// <summary>Theory que só roda quando NEXUS_TEST_DATABASE_URL está definido.</summary>
public sealed class TestDbTheoryAttribute : TheoryAttribute
{
    public TestDbTheoryAttribute()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(NeonTestFixture.PooledUrlEnvVar)))
            Skip = $"Defina {NeonTestFixture.PooledUrlEnvVar} (branch Neon dedicada de testes) para executar.";
    }
}

/// <summary>Teste pesado do pipeline completo de demonstração (FFmpeg real): exige NEXUS_TEST_RUN_PIPELINE=true.</summary>
public sealed class TestDbPipelineFactAttribute : FactAttribute
{
    public TestDbPipelineFactAttribute()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(NeonTestFixture.PooledUrlEnvVar)))
            Skip = $"Defina {NeonTestFixture.PooledUrlEnvVar} (branch Neon dedicada de testes) para executar.";
        else if (!string.Equals(Environment.GetEnvironmentVariable(NeonTestFixture.RunPipelineEnvVar), "true", StringComparison.OrdinalIgnoreCase))
            Skip = $"Teste pesado (FFmpeg real): defina {NeonTestFixture.RunPipelineEnvVar}=true para executar.";
    }
}
