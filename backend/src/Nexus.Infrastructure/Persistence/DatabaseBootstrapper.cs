using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Nexus.Application.Abstractions;
using Nexus.Infrastructure.Neon;
using Nexus.Infrastructure.Providers;
using System.Data;

namespace Nexus.Infrastructure.Persistence;

/// <summary>
/// Migração e semeadura na inicialização: migrações usam a conexão DIRETA (DATABASE_URL_UNPOOLED),
/// enquanto o tráfego da aplicação usa a conexão POOLED (DATABASE_URL).
/// Render: DATABASE_URL / DATABASE_URL_UNPOOLED também podem vir de ConnectionStrings__DefaultConnection.
/// </summary>
public static class DatabaseBootstrapper
{
    public static async Task MigrateAndSeedAsync(IServiceProvider services, IConfiguration config, ILogger logger, CancellationToken ct = default)
    {
        if (config.GetValue("SKIP_MIGRATIONS", false))
        {
            logger.LogInformation("Migração automática ignorada (SKIP_MIGRATIONS=true).");
            return;
        }

        var migrationUrl = config["DATABASE_URL_UNPOOLED"] ?? config["DATABASE_URL"] ?? config["ConnectionStrings:DefaultConnection"];
        if (string.IsNullOrWhiteSpace(migrationUrl))
        {
            var envUrl = Environment.GetEnvironmentVariable("DATABASE_URL_UNPOOLED")
                ?? Environment.GetEnvironmentVariable("DATABASE_URL")
                ?? Environment.GetEnvironmentVariable("ConnectionStrings__DefaultConnection");
            if (!string.IsNullOrWhiteSpace(envUrl)) migrationUrl = envUrl;
        }
        if (string.IsNullOrWhiteSpace(migrationUrl))
            throw new InvalidOperationException("DATABASE_URL_UNPOOLED/DATABASE_URL/ConnectionStrings__DefaultConnection não configurada: impossível migrar o banco Neon.");

        // Migração: conexão direta (sem pooler), com nome de aplicação próprio.
        // Aviso: se DATABASE_URL_UNPOOLED não estiver definida e DATABASE_URL for uma URL pooled (-pooler),
        // DDL pode falhar ou travar. Prefira a URL direta do Neon para migrações.
        var migrationConnection = NeonConnectionStringFactory.FromUrl(migrationUrl, pooled: false, applicationName: "nexus-migrations");
        var migrationOptions = new DbContextOptionsBuilder<NexusDbContext>()
            .UseNpgsql(migrationConnection, npgsql => npgsql.CommandTimeout(180))
            .Options;

        // Travamento por advisory lock (escopo da sessão) para evitar que múltiplas instâncias
        // executem migrações simultaneamente no Render. Liberado automaticamente ao fechar a conexão.
        await using (var migrationDb = new NexusDbContext(migrationOptions))
        {
            var conn = migrationDb.Database.GetDbConnection();
            await conn.OpenAsync(ct);
            using (var lockCmd = conn.CreateCommand())
            {
                lockCmd.CommandText = "SELECT pg_advisory_lock(hashtext('nexus-api-migrations'))";
                await lockCmd.ExecuteNonQueryAsync(ct);
            }
            try
            {
                logger.LogInformation("Aplicando migrações em {Target}...", NeonConnectionStringFactory.DescribeTarget(migrationConnection));
                await migrationDb.Database.MigrateAsync(ct);
            }
            finally
            {
                using (var unlockCmd = conn.CreateCommand())
                {
                    unlockCmd.CommandText = "SELECT pg_advisory_unlock(hashtext('nexus-api-migrations'))";
                    try { await unlockCmd.ExecuteNonQueryAsync(ct); } catch { /* ignore: libera ao fechar a sessão */ }
                }
            }
        }

        // Semeadura: usa o contexto da aplicação (pooled) e é idempotente.
        using var scope = services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<NexusDbContext>();
        var env = scope.ServiceProvider.GetRequiredService<ProviderEnvironment>();
        var hasher = scope.ServiceProvider.GetRequiredService<IPasswordHasher>();
        var clock = scope.ServiceProvider.GetRequiredService<IClock>();
        await DatabaseSeeder.SeedAsync(db, env, hasher, clock, logger, ct);
    }
}
