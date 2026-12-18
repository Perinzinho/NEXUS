using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Nexus.Application.Abstractions;
using Nexus.Application.Services;
using Nexus.Domain;
using Nexus.Domain.Entities;
using Nexus.Infrastructure.Providers;

namespace Nexus.Infrastructure.Persistence;

/// <summary>Semeadura idempotente: configurações padrão, agentes, administrador inicial (via env) e canal padrão.</summary>
public static class DatabaseSeeder
{
    public const string DefaultChannelSlug = "nexus-misterios";

    public static async Task SeedAsync(NexusDbContext db, ProviderEnvironment env, IPasswordHasher hasher, IClock clock, ILogger logger, CancellationToken ct = default)
    {
        var now = clock.UtcNow;

        // Configurações padrão (não sobrescreve valores existentes).
        var existingKeys = await db.AppSettings.Select(s => s.Key).ToListAsync(ct);
        foreach (var (key, def) in SettingDefaults.All)
        {
            if (existingKeys.Contains(key)) continue;
            db.AppSettings.Add(new AppSetting { Key = key, Value = def.Value, Description = def.Description, UpdatedAt = now });
        }

        // Agentes padrão.
        var existingAgents = await db.Agents.Select(a => a.Type).ToListAsync(ct);
        foreach (var item in DefaultAgents.Items)
        {
            if (existingAgents.Contains(item.Type)) continue;
            db.Agents.Add(new Agent
            {
                Type = item.Type,
                Name = item.Name,
                Description = item.Description,
                TimeoutSeconds = item.TimeoutSeconds,
                Temperature = item.Temperature,
                IsEnabled = true,
                MaxRetries = 2,
                Provider = item.Type switch
                {
                    AgentType.Voice => "auto",
                    AgentType.Publisher => "auto",
                    AgentType.Analytics => "platform-apis",
                    AgentType.Video or AgentType.QualityControl => "nexus",
                    _ => "auto"
                },
                CreatedAt = now,
                UpdatedAt = now
            });
        }

        // Administrador inicial: criado apenas se ADMIN_EMAIL e ADMIN_PASSWORD estiverem definidos e ainda não houver administrador.
        var adminEmail = env.BootstrapAdminEmail?.ToLowerInvariant();
        var adminPassword = env.BootstrapAdminPassword;
        if (!string.IsNullOrWhiteSpace(adminEmail) && !string.IsNullOrWhiteSpace(adminPassword))
        {
            var exists = await db.AdminUsers.AnyAsync(u => u.Email == adminEmail, ct);
            if (!exists)
            {
                db.AdminUsers.Add(new AdminUser
                {
                    Name = env.BootstrapAdminName ?? "Administrador",
                    Email = adminEmail,
                    PasswordHash = hasher.Hash(adminPassword),
                    Role = "Admin",
                    IsActive = true,
                    CreatedAt = now
                });
                logger.LogInformation("Administrador inicial criado para {Email}.", adminEmail);
            }
        }

        // Canal padrão.
        if (!await db.Channels.AnyAsync(ct))
        {
            var channel = new Channel
            {
                Name = "NEXUS Mistérios",
                Slug = DefaultChannelSlug,
                Description = "Canal principal de mistérios, história, lugares abandonados, lendas e curiosidades. Conteúdo documental em português brasileiro.",
                CategoryFocus = "Mystery,History,AbandonedPlace,Legend,Unexplained,Curiosities",
                TargetDurationSeconds = 45,
                MinReliabilityScore = 55,
                AutoPublish = env.GetBool("DEFAULT_CHANNEL_AUTOPUBLISH", true),
                IsActive = true,
                VoiceSpeed = 1.0,
                MusicVolume = 0.12,
                CreatedAt = now,
                UpdatedAt = now
            };
            db.Channels.Add(channel);
            db.Schedules.Add(new Schedule
            {
                Kind = ScheduleKind.Production,
                ChannelId = channel.Id,
                Name = "Produção diária matinal (revisar antes de ativar)",
                Recurrence = ScheduleRecurrence.Daily,
                TimeOfDayMinutes = 9 * 60,
                TimeZone = "America/Sao_Paulo",
                IsDemo = true,
                IsActive = false,
                NextRunAt = null,
                CreatedAt = now,
                UpdatedAt = now
            });
        }

        await db.SaveChangesAsync(ct);
    }
}
