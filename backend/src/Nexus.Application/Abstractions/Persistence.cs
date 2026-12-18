using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Nexus.Domain.Entities;

namespace Nexus.Application.Abstractions;

/// <summary>Contrato de persistência usado pela camada Application. Implementado pelo DbContext (PostgreSQL/Neon).</summary>
public interface INexusDbContext
{
    DbSet<Channel> Channels { get; }
    DbSet<Topic> Topics { get; }
    DbSet<Research> Researches { get; }
    DbSet<Source> Sources { get; }
    DbSet<Script> Scripts { get; }
    DbSet<ScriptVersion> ScriptVersions { get; }
    DbSet<Scene> Scenes { get; }
    DbSet<Asset> Assets { get; }
    DbSet<Production> Productions { get; }
    DbSet<Video> Videos { get; }
    DbSet<Publication> Publications { get; }
    DbSet<PublicationAttempt> PublicationAttempts { get; }
    DbSet<Metric> Metrics { get; }
    DbSet<Agent> Agents { get; }
    DbSet<AgentExecution> AgentExecutions { get; }
    DbSet<Cost> Costs { get; }
    DbSet<Revenue> Revenues { get; }
    DbSet<Schedule> Schedules { get; }
    DbSet<SystemLog> SystemLogs { get; }
    DbSet<AdminUser> AdminUsers { get; }
    DbSet<AppSetting> AppSettings { get; }
    DbSet<PlatformAccount> PlatformAccounts { get; }
    DbSet<OAuthState> OAuthStates { get; }
    DbSet<Recommendation> Recommendations { get; }

    // ---------- NEXUS Video Engine ----------
    DbSet<VideoProvider> VideoProviders { get; }
    DbSet<ProviderModel> ProviderModels { get; }
    DbSet<ProviderConfiguration> ProviderConfigurations { get; }
    DbSet<VideoProduction> VideoProductions { get; }
    DbSet<VideoScene> VideoScenes { get; }
    DbSet<VideoGenerationTask> VideoGenerationTasks { get; }
    DbSet<VideoGenerationAttempt> VideoGenerationAttempts { get; }
    DbSet<GeneratedAsset> GeneratedAssets { get; }
    DbSet<VideoStoryboard> VideoStoryboards { get; }
    DbSet<VideoTemplate> VideoTemplates { get; }
    DbSet<VideoQualityReport> VideoQualityReports { get; }
    DbSet<ProviderCost> ProviderCosts { get; }
    DbSet<ProductionBudget> ProductionBudgets { get; }
    DbSet<PublicationScheduleSettings> PublicationScheduleSettings { get; }
    DatabaseFacade Database { get; }
    Task<int> SaveChangesAsync(CancellationToken cancellationToken = default);
    void ClearChangeTracker();
}

public interface IClock
{
    DateTime UtcNow { get; }
}

public sealed class SystemClock : IClock
{
    public DateTime UtcNow => DateTime.UtcNow;
}
