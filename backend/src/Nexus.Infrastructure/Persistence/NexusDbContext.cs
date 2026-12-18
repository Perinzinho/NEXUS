using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using Nexus.Application.Abstractions;
using Nexus.Domain.Entities;
using Nexus.Infrastructure.Neon;

namespace Nexus.Infrastructure.Persistence;

public class NexusDbContext : DbContext, INexusDbContext
{
    public NexusDbContext(DbContextOptions<NexusDbContext> options) : base(options) { }

    public DbSet<Channel> Channels => Set<Channel>();
    public DbSet<Topic> Topics => Set<Topic>();
    public DbSet<Research> Researches => Set<Research>();
    public DbSet<Source> Sources => Set<Source>();
    public DbSet<Script> Scripts => Set<Script>();
    public DbSet<ScriptVersion> ScriptVersions => Set<ScriptVersion>();
    public DbSet<Scene> Scenes => Set<Scene>();
    public DbSet<Asset> Assets => Set<Asset>();
    public DbSet<Production> Productions => Set<Production>();
    public DbSet<Video> Videos => Set<Video>();
    public DbSet<Publication> Publications => Set<Publication>();
    public DbSet<PublicationAttempt> PublicationAttempts => Set<PublicationAttempt>();
    public DbSet<Metric> Metrics => Set<Metric>();
    public DbSet<Agent> Agents => Set<Agent>();
    public DbSet<AgentExecution> AgentExecutions => Set<AgentExecution>();
    public DbSet<Cost> Costs => Set<Cost>();
    public DbSet<Revenue> Revenues => Set<Revenue>();
    public DbSet<Schedule> Schedules => Set<Schedule>();
    public DbSet<SystemLog> SystemLogs => Set<SystemLog>();
    public DbSet<AdminUser> AdminUsers => Set<AdminUser>();
    public DbSet<AppSetting> AppSettings => Set<AppSetting>();
    public DbSet<PlatformAccount> PlatformAccounts => Set<PlatformAccount>();
    public DbSet<OAuthState> OAuthStates => Set<OAuthState>();
    public DbSet<Recommendation> Recommendations => Set<Recommendation>();

    // ---------- NEXUS Video Engine ----------
    public DbSet<VideoProvider> VideoProviders => Set<VideoProvider>();
    public DbSet<ProviderModel> ProviderModels => Set<ProviderModel>();
    public DbSet<ProviderConfiguration> ProviderConfigurations => Set<ProviderConfiguration>();
    public DbSet<VideoProduction> VideoProductions => Set<VideoProduction>();
    public DbSet<VideoScene> VideoScenes => Set<VideoScene>();
    public DbSet<VideoGenerationTask> VideoGenerationTasks => Set<VideoGenerationTask>();
    public DbSet<VideoGenerationAttempt> VideoGenerationAttempts => Set<VideoGenerationAttempt>();
    public DbSet<GeneratedAsset> GeneratedAssets => Set<GeneratedAsset>();
    public DbSet<VideoStoryboard> VideoStoryboards => Set<VideoStoryboard>();
    public DbSet<VideoTemplate> VideoTemplates => Set<VideoTemplate>();
    public DbSet<VideoQualityReport> VideoQualityReports => Set<VideoQualityReport>();
    public DbSet<ProviderCost> ProviderCosts => Set<ProviderCost>();
    public DbSet<ProductionBudget> ProductionBudgets => Set<ProductionBudget>();
    public DbSet<PublicationScheduleSettings> PublicationScheduleSettings => Set<PublicationScheduleSettings>();

    public void ClearChangeTracker() => ChangeTracker.Clear();

    protected override void OnModelCreating(ModelBuilder b)
    {
        base.OnModelCreating(b);

        // -------------------- Canais e agentes --------------------
        b.Entity<Channel>(e =>
        {
            e.ToTable("channels");
            e.HasKey(x => x.Id);
            e.Property(x => x.Name).HasMaxLength(160).IsRequired();
            e.Property(x => x.Slug).HasMaxLength(120).IsRequired();
            e.Property(x => x.Description).HasMaxLength(2000);
            e.Property(x => x.Language).HasMaxLength(16).IsRequired();
            e.Property(x => x.CategoryFocus).HasMaxLength(400).IsRequired();
            e.Property(x => x.VisualStylePrompt).HasMaxLength(2000).IsRequired();
            e.Property(x => x.VoiceProvider).HasMaxLength(64);
            e.Property(x => x.VoiceId).HasMaxLength(160);
            e.HasIndex(x => x.Slug).IsUnique();
            e.HasIndex(x => x.IsActive);
        });

        b.Entity<Agent>(e =>
        {
            e.ToTable("agents");
            e.HasKey(x => x.Id);
            e.Property(x => x.Name).HasMaxLength(120).IsRequired();
            e.Property(x => x.Description).HasMaxLength(1500);
            e.Property(x => x.Provider).HasMaxLength(64).IsRequired();
            e.Property(x => x.Model).HasMaxLength(160);
            e.Property(x => x.SystemPrompt).HasMaxLength(8000);
            e.Property(x => x.ConfigJson).HasColumnType("jsonb").IsRequired();
            e.HasIndex(x => x.Type).IsUnique();
        });

        b.Entity<AgentExecution>(e =>
        {
            e.ToTable("agent_executions");
            e.HasKey(x => x.Id);
            e.Property(x => x.InputSummary).HasMaxLength(1200);
            e.Property(x => x.OutputSummary).HasMaxLength(2500);
            e.Property(x => x.ErrorMessage).HasMaxLength(2500);
            e.Property(x => x.CostUsd).HasPrecision(14, 6);
            e.HasOne(x => x.Agent).WithMany(a => a.Executions).HasForeignKey(x => x.AgentId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(x => x.Production).WithMany(p => p.Executions).HasForeignKey(x => x.ProductionId).OnDelete(DeleteBehavior.SetNull);
            e.HasIndex(x => x.StartedAt);
            e.HasIndex(x => new { x.AgentId, x.Status });
            e.HasIndex(x => x.ProductionId);
        });

        // -------------------- Conteúdo --------------------
        b.Entity<Topic>(e =>
        {
            e.ToTable("topics");
            e.HasKey(x => x.Id);
            e.Property(x => x.Title).HasMaxLength(200).IsRequired();
            e.Property(x => x.NormalizedTitle).HasMaxLength(220).IsRequired();
            e.Property(x => x.Summary).HasMaxLength(4000);
            e.Property(x => x.KeywordsJson).HasColumnType("jsonb").IsRequired();
            e.HasOne(x => x.Channel).WithMany().HasForeignKey(x => x.ChannelId).OnDelete(DeleteBehavior.SetNull);
            e.HasOne(x => x.Research).WithOne(r => r.Topic).HasForeignKey<Research>(r => r.TopicId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(x => x.NormalizedTitle);
            e.HasIndex(x => new { x.Status, x.CreatedAt });
            e.HasIndex(x => x.Category);
            e.ToTable(t => t.HasCheckConstraint("ck_topics_scores", "editorial_score BETWEEN 0 AND 100 AND narrative_potential BETWEEN 0 AND 100"));
        });

        b.Entity<Research>(e =>
        {
            e.ToTable("researches");
            e.HasKey(x => x.Id);
            e.Property(x => x.Summary).HasMaxLength(4000);
            e.Property(x => x.ClaimsJson).HasColumnType("jsonb").IsRequired();
            e.Property(x => x.SearchProvider).HasMaxLength(64);
            e.Property(x => x.SynthesisProvider).HasMaxLength(120);
            e.Property(x => x.Query).HasMaxLength(500);
            e.HasOne(x => x.Topic).WithOne(t => t.Research).HasForeignKey<Research>(x => x.TopicId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(x => x.CreatedAt);
            e.ToTable(t => t.HasCheckConstraint("ck_researches_reliability", "reliability_score BETWEEN 0 AND 100"));
        });

        b.Entity<Source>(e =>
        {
            e.ToTable("sources");
            e.HasKey(x => x.Id);
            e.Property(x => x.Title).HasMaxLength(320).IsRequired();
            e.Property(x => x.Url).HasMaxLength(1200).IsRequired();
            e.Property(x => x.Publisher).HasMaxLength(200);
            e.Property(x => x.Notes).HasMaxLength(1500);
            e.HasOne(x => x.Research).WithMany(r => r.Sources).HasForeignKey(x => x.ResearchId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(x => x.ResearchId);
            e.HasIndex(x => x.Url);
        });

        b.Entity<Script>(e =>
        {
            e.ToTable("scripts");
            e.HasKey(x => x.Id);
            e.Property(x => x.Title).HasMaxLength(220).IsRequired();
            e.Property(x => x.Hook).HasMaxLength(1200);
            e.Property(x => x.Narration).IsRequired();
            e.Property(x => x.Description).HasMaxLength(2500);
            e.Property(x => x.HashtagsJson).HasColumnType("jsonb").IsRequired();
            e.Property(x => x.KeywordsJson).HasColumnType("jsonb").IsRequired();
            e.Property(x => x.LlmProvider).HasMaxLength(80);
            e.Property(x => x.Model).HasMaxLength(160);
            e.HasOne(x => x.Topic).WithMany(t => t.Scripts).HasForeignKey(x => x.TopicId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne(x => x.Research).WithMany().HasForeignKey(x => x.ResearchId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne(x => x.Channel).WithMany(c => c.Scripts).HasForeignKey(x => x.ChannelId).OnDelete(DeleteBehavior.Restrict);
            e.HasIndex(x => x.ChannelId);
            e.HasIndex(x => x.CreatedAt);
        });

        b.Entity<ScriptVersion>(e =>
        {
            e.ToTable("script_versions");
            e.HasKey(x => x.Id);
            e.Property(x => x.Title).HasMaxLength(220).IsRequired();
            e.Property(x => x.Hook).HasMaxLength(1200);
            e.Property(x => x.Narration).IsRequired();
            e.Property(x => x.Description).HasMaxLength(2500);
            e.Property(x => x.ChangeNote).HasMaxLength(500);
            e.Property(x => x.Author).HasMaxLength(120);
            e.HasOne(x => x.Script).WithMany(s => s.Versions).HasForeignKey(x => x.ScriptId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(x => new { x.ScriptId, x.Version }).IsUnique();
        });

        b.Entity<Scene>(e =>
        {
            e.ToTable("scenes");
            e.HasKey(x => x.Id);
            e.Property(x => x.NarrationExcerpt).IsRequired();
            e.Property(x => x.VisualDescription).HasMaxLength(1200);
            e.Property(x => x.ImagePrompt).HasMaxLength(2500);
            e.Property(x => x.CameraMovement).HasMaxLength(32);
            e.Property(x => x.Transition).HasMaxLength(32);
            e.Property(x => x.EffectsJson).HasColumnType("jsonb").IsRequired();
            e.HasOne(x => x.Script).WithMany(s => s.Scenes).HasForeignKey(x => x.ScriptId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(x => x.ImageAsset).WithMany().HasForeignKey(x => x.ImageAssetId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne(x => x.NarrationAsset).WithMany().HasForeignKey(x => x.NarrationAssetId).OnDelete(DeleteBehavior.Restrict);
            e.HasIndex(x => new { x.ScriptId, x.Number }).IsUnique();
        });

        b.Entity<Asset>(e =>
        {
            e.ToTable("assets");
            e.HasKey(x => x.Id);
            e.Property(x => x.FileName).HasMaxLength(260).IsRequired();
            e.Property(x => x.RelativePath).HasMaxLength(600).IsRequired();
            e.Property(x => x.MimeType).HasMaxLength(120);
            e.Property(x => x.Provider).HasMaxLength(80);
            e.Property(x => x.License).HasMaxLength(300);
            e.Property(x => x.CopyrightNote).HasMaxLength(600);
            e.Property(x => x.Sha256).HasMaxLength(64);
            e.HasOne(x => x.Production).WithMany(p => p.Assets).HasForeignKey(x => x.ProductionId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(x => x.ProductionId);
            e.HasIndex(x => x.Kind);
        });

        // -------------------- Produção --------------------
        b.Entity<Production>(e =>
        {
            e.ToTable("productions");
            e.HasKey(x => x.Id);
            e.Property(x => x.ReferenceCode).HasMaxLength(40).IsRequired();
            e.Property(x => x.IdempotencyKey).HasMaxLength(200);
            e.Property(x => x.TopicHint).HasMaxLength(300);
            e.Property(x => x.ErrorMessage).HasMaxLength(2500);
            e.Property(x => x.FailedStep).HasMaxLength(60);
            e.HasOne(x => x.Channel).WithMany(c => c.Productions).HasForeignKey(x => x.ChannelId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne(x => x.Topic).WithMany().HasForeignKey(x => x.TopicId).OnDelete(DeleteBehavior.SetNull);
            e.HasOne(x => x.Research).WithMany().HasForeignKey(x => x.ResearchId).OnDelete(DeleteBehavior.SetNull);
            e.HasOne(x => x.Script).WithMany().HasForeignKey(x => x.ScriptId).OnDelete(DeleteBehavior.SetNull);
            e.HasOne(x => x.Video).WithOne(v => v.Production).HasForeignKey<Video>(v => v.ProductionId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(x => x.ReferenceCode).IsUnique();
            e.HasIndex(x => x.IdempotencyKey).IsUnique().HasFilter("idempotency_key IS NOT NULL");
            e.HasIndex(x => new { x.Status, x.ScheduledAt });
            e.HasIndex(x => x.CreatedAt);
            e.ToTable(t => t.HasCheckConstraint("ck_productions_progress", "progress BETWEEN 0 AND 100"));
        });

        b.Entity<Video>(e =>
        {
            e.ToTable("videos");
            e.HasKey(x => x.Id);
            e.Property(x => x.Code).HasMaxLength(40).IsRequired();
            e.Property(x => x.Title).HasMaxLength(220).IsRequired();
            e.Property(x => x.Description).HasMaxLength(2500);
            e.Property(x => x.FileName).HasMaxLength(260);
            e.Property(x => x.RelativePath).HasMaxLength(600).IsRequired();
            e.Property(x => x.Sha256).HasMaxLength(64);
            e.Property(x => x.QualityReportJson).HasColumnType("jsonb").IsRequired();
            e.HasOne(x => x.Production).WithOne(p => p.Video).HasForeignKey<Video>(x => x.ProductionId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(x => x.Channel).WithMany().HasForeignKey(x => x.ChannelId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne(x => x.Topic).WithMany().HasForeignKey(x => x.TopicId).OnDelete(DeleteBehavior.SetNull);
            e.HasIndex(x => x.Code).IsUnique();
            e.HasIndex(x => x.ProductionId).IsUnique();
            e.HasIndex(x => new { x.ChannelId, x.CreatedAt });
            e.ToTable(t => t.HasCheckConstraint("ck_videos_quality_score", "quality_score BETWEEN 0 AND 100"));
        });

        b.Entity<Publication>(e =>
        {
            e.ToTable("publications");
            e.HasKey(x => x.Id);
            e.Property(x => x.Title).HasMaxLength(220).IsRequired();
            e.Property(x => x.Description).HasMaxLength(2500);
            e.Property(x => x.ExternalId).HasMaxLength(300);
            e.Property(x => x.ExternalUrl).HasMaxLength(800);
            e.Property(x => x.ErrorMessage).HasMaxLength(1500);
            e.Property(x => x.IdempotencyKey).HasMaxLength(240).IsRequired();
            e.HasOne(x => x.Video).WithMany(v => v.Publications).HasForeignKey(x => x.VideoId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(x => x.Channel).WithMany(c => c.Publications).HasForeignKey(x => x.ChannelId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne(x => x.PlatformAccount).WithMany(a => a.Publications).HasForeignKey(x => x.PlatformAccountId).OnDelete(DeleteBehavior.SetNull);
            e.HasIndex(x => x.IdempotencyKey).IsUnique();
            e.HasIndex(x => new { x.Status, x.NextRetryAt });
            e.HasIndex(x => new { x.ChannelId, x.Platform });
            e.ToTable(t => t.HasCheckConstraint("ck_publications_attempts", "attempts >= 0 AND max_attempts >= 1"));
        });

        b.Entity<PublicationAttempt>(e =>
        {
            e.ToTable("publication_attempts");
            e.HasKey(x => x.Id);
            e.Property(x => x.Status).HasMaxLength(40).IsRequired();
            e.Property(x => x.RequestSummary).HasMaxLength(1200);
            e.Property(x => x.ResponseSummary).HasMaxLength(2000);
            e.Property(x => x.Error).HasMaxLength(2000);
            e.HasOne(x => x.Publication).WithMany(p => p.AttemptsHistory).HasForeignKey(x => x.PublicationId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(x => new { x.PublicationId, x.Attempt }).IsUnique();
        });

        b.Entity<Metric>(e =>
        {
            e.ToTable("metrics");
            e.HasKey(x => x.Id);
            e.Property(x => x.RawJson).HasColumnType("jsonb").IsRequired();
            e.HasOne(x => x.Video).WithMany(v => v.Metrics).HasForeignKey(x => x.VideoId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(x => x.Publication).WithMany(p => p.Metrics).HasForeignKey(x => x.PublicationId).OnDelete(DeleteBehavior.SetNull);
            e.HasIndex(x => new { x.VideoId, x.CapturedAt });
            e.HasIndex(x => new { x.Platform, x.CapturedAt });
        });

        // -------------------- Financeiro --------------------
        b.Entity<Cost>(e =>
        {
            e.ToTable("costs");
            e.HasKey(x => x.Id);
            e.Property(x => x.Category).HasConversion<string>().HasMaxLength(32);
            e.Property(x => x.Provider).HasMaxLength(80);
            e.Property(x => x.Model).HasMaxLength(160);
            e.Property(x => x.Description).HasMaxLength(600);
            e.Property(x => x.Unit).HasMaxLength(40);
            e.Property(x => x.Quantity).HasPrecision(16, 4);
            e.Property(x => x.UnitCostUsd).HasPrecision(16, 8);
            e.Property(x => x.AmountUsd).HasPrecision(14, 6);
            e.HasOne(x => x.Production).WithMany(p => p.Costs).HasForeignKey(x => x.ProductionId).OnDelete(DeleteBehavior.SetNull);
            e.HasOne(x => x.AgentExecution).WithMany().HasForeignKey(x => x.AgentExecutionId).OnDelete(DeleteBehavior.SetNull);
            e.HasOne<Channel>().WithMany().HasForeignKey(x => x.ChannelId).OnDelete(DeleteBehavior.SetNull);
            e.HasIndex(x => x.CreatedAt);
            e.HasIndex(x => new { x.Category, x.CreatedAt });
            e.ToTable(t => t.HasCheckConstraint("ck_costs_amount", "amount_usd >= 0"));
        });

        b.Entity<Revenue>(e =>
        {
            e.ToTable("revenues");
            e.HasKey(x => x.Id);
            e.Property(x => x.Source).HasConversion<string>().HasMaxLength(32);
            e.Property(x => x.Description).HasMaxLength(600);
            e.Property(x => x.Amount).HasPrecision(14, 2);
            e.Property(x => x.Currency).HasMaxLength(8);
            e.HasOne(x => x.Channel).WithMany(c => c.Revenues).HasForeignKey(x => x.ChannelId).OnDelete(DeleteBehavior.SetNull);
            e.HasOne(x => x.Publication).WithMany().HasForeignKey(x => x.PublicationId).OnDelete(DeleteBehavior.SetNull);
            e.HasOne(x => x.Video).WithMany().HasForeignKey(x => x.VideoId).OnDelete(DeleteBehavior.SetNull);
            e.HasIndex(x => x.ReceivedAt);
            e.ToTable(t => t.HasCheckConstraint("ck_revenues_amount", "amount >= 0"));
        });

        // -------------------- Contas, agenda, sistema --------------------
        b.Entity<PlatformAccount>(e =>
        {
            e.ToTable("platform_accounts");
            e.HasKey(x => x.Id);
            e.Property(x => x.DisplayName).HasMaxLength(200);
            e.Property(x => x.ExternalAccountId).HasMaxLength(200);
            e.Property(x => x.AccessTokenEncrypted).HasMaxLength(4000);
            e.Property(x => x.RefreshTokenEncrypted).HasMaxLength(4000);
            e.Property(x => x.Scopes).HasMaxLength(1000);
            e.Property(x => x.MetadataJson).HasColumnType("jsonb");
            e.HasOne(x => x.Channel).WithMany(c => c.Accounts).HasForeignKey(x => x.ChannelId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(x => new { x.ChannelId, x.Platform });
        });

        b.Entity<OAuthState>(e =>
        {
            e.ToTable("oauth_states");
            e.HasKey(x => x.State);
            e.Property(x => x.State).HasMaxLength(128);
            e.Property(x => x.CodeVerifier).HasMaxLength(256);
            e.Property(x => x.ReturnUrl).HasMaxLength(600);
            e.HasIndex(x => x.ExpiresAt);
        });

        b.Entity<Schedule>(e =>
        {
            e.ToTable("schedules");
            e.HasKey(x => x.Id);
            e.Property(x => x.Name).HasMaxLength(200).IsRequired();
            e.Property(x => x.TimeZone).HasMaxLength(80).IsRequired();
            e.HasOne(x => x.Channel).WithMany(c => c.Schedules).HasForeignKey(x => x.ChannelId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(x => new { x.IsActive, x.NextRunAt });
            e.ToTable(t => t.HasCheckConstraint("ck_schedules_time", "time_of_day_minutes BETWEEN 0 AND 1439"));
        });

        b.Entity<AdminUser>(e =>
        {
            e.ToTable("admin_users");
            e.HasKey(x => x.Id);
            e.Property(x => x.Name).HasMaxLength(160).IsRequired();
            e.Property(x => x.Email).HasMaxLength(260).IsRequired();
            e.Property(x => x.PasswordHash).HasMaxLength(400).IsRequired();
            e.Property(x => x.Role).HasMaxLength(40).IsRequired();
            e.HasIndex(x => x.Email).IsUnique();
        });

        b.Entity<AppSetting>(e =>
        {
            e.ToTable("app_settings");
            e.HasKey(x => x.Key);
            e.Property(x => x.Key).HasMaxLength(120);
            e.Property(x => x.Value).HasMaxLength(2000);
            e.Property(x => x.Description).HasMaxLength(500);
        });

        b.Entity<SystemLog>(e =>
        {
            e.ToTable("system_logs");
            e.HasKey(x => x.Id);
            e.Property(x => x.Level).HasMaxLength(24).IsRequired();
            e.Property(x => x.Category).HasMaxLength(60).IsRequired();
            e.Property(x => x.Message).HasMaxLength(2000).IsRequired();
            e.Property(x => x.DetailsJson).HasColumnType("jsonb");
            e.Property(x => x.CorrelationId).HasMaxLength(80);
            e.HasIndex(x => x.Timestamp);
            e.HasIndex(x => new { x.Level, x.Timestamp });
            e.HasIndex(x => x.ProductionId);
        });

        b.Entity<Recommendation>(e =>
        {
            e.ToTable("recommendations");
            e.HasKey(x => x.Id);
            e.Property(x => x.Title).HasMaxLength(220).IsRequired();
            e.Property(x => x.Body).HasMaxLength(2000).IsRequired();
            e.Property(x => x.Basis).HasMaxLength(800);
            e.Property(x => x.Source).HasMaxLength(40).IsRequired();
            e.HasIndex(x => x.CreatedAt);
        });

        // ---------- NEXUS Video Engine ----------
        b.Entity<VideoProvider>(e =>
        {
            e.ToTable("video_providers");
            e.HasKey(x => x.Id);
            e.Property(x => x.Name).HasMaxLength(120).IsRequired();
            e.Property(x => x.Kind).HasConversion<string>().HasMaxLength(32).IsRequired();
            e.Property(x => x.GenerationType).HasMaxLength(32).IsRequired();
            e.HasIndex(x => x.Kind);
            e.HasIndex(x => x.IsEnabled);
        });

        b.Entity<ProviderModel>(e =>
        {
            e.ToTable("provider_models");
            e.HasKey(x => x.Id);
            e.Property(x => x.ModelId).HasMaxLength(120).IsRequired();
            e.Property(x => x.DisplayName).HasMaxLength(160);
            e.Property(x => x.PriceUnit).HasMaxLength(32);
            e.Property(x => x.SupportedAspectRatiosJson).HasColumnType("jsonb").IsRequired();
            e.Property(x => x.CapabilitiesJson).HasColumnType("jsonb").IsRequired();
            e.HasOne(x => x.VideoProvider).WithMany(p => p.Models).HasForeignKey(x => x.VideoProviderId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(x => new { x.VideoProviderId, x.ModelId }).IsUnique();
        });

        b.Entity<ProviderConfiguration>(e =>
        {
            e.ToTable("provider_configurations");
            e.HasKey(x => x.Id);
            e.Property(x => x.ConfigKey).HasMaxLength(120).IsRequired();
            e.Property(x => x.EncryptedValue).HasMaxLength(4000);
            e.HasOne(x => x.VideoProvider).WithMany(p => p.Configurations).HasForeignKey(x => x.VideoProviderId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(x => new { x.VideoProviderId, x.ConfigKey }).IsUnique();
        });

        b.Entity<VideoProduction>(e =>
        {
            e.ToTable("video_productions");
            e.HasKey(x => x.Id);
            e.Property(x => x.ReferenceCode).HasMaxLength(40).IsRequired();
            e.Property(x => x.TopicHint).HasMaxLength(300);
            e.Property(x => x.ErrorMessage).HasMaxLength(2500);
            e.Property(x => x.FailedStep).HasMaxLength(60);
            e.Property(x => x.Mode).HasConversion<string>().HasMaxLength(32).IsRequired();
            e.Property(x => x.VisualStyle).HasConversion<string>().HasMaxLength(32).IsRequired();
            e.Property(x => x.Status).HasConversion<string>().HasMaxLength(32).IsRequired();
            e.Property(x => x.TotalCostUsd).HasPrecision(14, 6);
            e.HasOne(x => x.Production).WithOne().HasForeignKey<VideoProduction>(x => x.ProductionId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(x => x.ReferenceCode).IsUnique();
            e.HasIndex(x => x.ProductionId).IsUnique();
            e.HasIndex(x => x.Status);
        });

        b.Entity<VideoScene>(e =>
        {
            e.ToTable("video_scenes");
            e.HasKey(x => x.Id);
            e.Property(x => x.NarrationExcerpt).IsRequired();
            e.Property(x => x.VisualDescription).HasMaxLength(1200);
            e.Property(x => x.ImagePrompt).HasMaxLength(2500);
            e.Property(x => x.VideoPrompt).HasMaxLength(2500);
            e.Property(x => x.CameraMovement).HasMaxLength(32);
            e.Property(x => x.Transition).HasMaxLength(32);
            e.Property(x => x.EffectsJson).HasColumnType("jsonb").IsRequired();
            e.Property(x => x.RecommendedProvider).HasMaxLength(120);
            e.Property(x => x.UsedProvider).HasMaxLength(120);
            e.Property(x => x.UsedModel).HasMaxLength(160);
            e.Property(x => x.ResultFileRelativePath).HasMaxLength(600);
            e.Property(x => x.LastError).HasMaxLength(2000);
            e.Property(x => x.CostUsd).HasPrecision(14, 6);
            e.Property(x => x.Status).HasConversion<string>().HasMaxLength(32).IsRequired();
            e.Property(x => x.VisualStyle).HasConversion<string>().HasMaxLength(32).IsRequired();
            e.HasOne(x => x.VideoProduction).WithMany(p => p.Scenes).HasForeignKey(x => x.VideoProductionId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(x => new { x.VideoProductionId, x.Number }).IsUnique();
            e.HasIndex(x => x.Status);
        });

        b.Entity<VideoGenerationTask>(e =>
        {
            e.ToTable("video_generation_tasks");
            e.HasKey(x => x.Id);
            e.Property(x => x.ProviderName).HasMaxLength(120).IsRequired();
            e.Property(x => x.ModelId).HasMaxLength(160);
            e.Property(x => x.TaskType).HasMaxLength(64).IsRequired();
            e.Property(x => x.RequestJson).HasColumnType("jsonb").IsRequired();
            e.Property(x => x.ExternalTaskId).HasMaxLength(200);
            e.Property(x => x.ErrorMessage).HasMaxLength(2000);
            e.Property(x => x.ResultFileRelativePath).HasMaxLength(600);
            e.Property(x => x.ResultUrl).HasMaxLength(800);
            e.Property(x => x.CostUsd).HasPrecision(14, 6);
            e.Property(x => x.Status).HasConversion<string>().HasMaxLength(32).IsRequired();
            e.Property(x => x.FallbackFromProvider).HasMaxLength(120);
            e.HasOne(x => x.VideoProduction).WithMany(p => p.Tasks).HasForeignKey(x => x.VideoProductionId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(x => x.VideoScene).WithMany(s => s.Tasks).HasForeignKey(x => x.VideoSceneId).OnDelete(DeleteBehavior.SetNull);
            e.HasIndex(x => x.Status);
            e.HasIndex(x => x.NextRetryAt);
            e.HasIndex(x => x.ExternalTaskId);
        });

        b.Entity<VideoGenerationAttempt>(e =>
        {
            e.ToTable("video_generation_attempts");
            e.HasKey(x => x.Id);
            e.Property(x => x.ProviderName).HasMaxLength(120).IsRequired();
            e.Property(x => x.ModelId).HasMaxLength(160);
            e.Property(x => x.ErrorMessage).HasMaxLength(2000);
            e.Property(x => x.ResultFileRelativePath).HasMaxLength(600);
            e.Property(x => x.ResponseSummary).HasMaxLength(2000).IsRequired();
            e.Property(x => x.CostUsd).HasPrecision(14, 6);
            e.Property(x => x.Status).HasConversion<string>().HasMaxLength(32).IsRequired();
            e.HasOne(x => x.VideoGenerationTask).WithMany(t => t.Attempts).HasForeignKey(x => x.VideoGenerationTaskId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(x => new { x.VideoGenerationTaskId, x.AttemptNumber }).IsUnique();
        });

        b.Entity<GeneratedAsset>(e =>
        {
            e.ToTable("generated_assets");
            e.HasKey(x => x.Id);
            e.Property(x => x.FileName).HasMaxLength(260).IsRequired();
            e.Property(x => x.RelativePath).HasMaxLength(600).IsRequired();
            e.Property(x => x.MimeType).HasMaxLength(120);
            e.Property(x => x.Provider).HasMaxLength(80);
            e.Property(x => x.Model).HasMaxLength(160);
            e.Property(x => x.License).HasMaxLength(300);
            e.Property(x => x.CopyrightNote).HasMaxLength(600);
            e.Property(x => x.Sha256).HasMaxLength(64);
            e.Property(x => x.Kind).HasConversion<string>().HasMaxLength(32).IsRequired();
            e.HasOne(x => x.VideoProduction).WithMany(p => p.Assets).HasForeignKey(x => x.VideoProductionId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(x => x.VideoScene).WithMany().HasForeignKey(x => x.VideoSceneId).OnDelete(DeleteBehavior.SetNull);
            e.HasIndex(x => x.VideoProductionId);
            e.HasIndex(x => x.Kind);
        });

        b.Entity<VideoStoryboard>(e =>
        {
            e.ToTable("video_storyboards");
            e.HasKey(x => x.Id);
            e.Property(x => x.Title).HasMaxLength(220).IsRequired();
            e.Property(x => x.Description).HasMaxLength(2000);
            e.Property(x => x.NotesJson).HasColumnType("jsonb").IsRequired();
            e.Property(x => x.VisualStyle).HasConversion<string>().HasMaxLength(32).IsRequired();
            e.HasOne(x => x.VideoProduction).WithOne(p => p.Storyboard).HasForeignKey<VideoStoryboard>(x => x.VideoProductionId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(x => x.VideoProductionId).IsUnique();
        });

        b.Entity<VideoTemplate>(e =>
        {
            e.ToTable("video_templates");
            e.HasKey(x => x.Id);
            e.Property(x => x.Name).HasMaxLength(120).IsRequired();
            e.Property(x => x.Description).HasMaxLength(1000);
            e.Property(x => x.ConfigJson).HasColumnType("jsonb").IsRequired();
            e.Property(x => x.VisualStyle).HasConversion<string>().HasMaxLength(32).IsRequired();
            e.HasIndex(x => x.IsDefault);
            e.HasIndex(x => x.IsEnabled);
        });

        b.Entity<VideoQualityReport>(e =>
        {
            e.ToTable("video_quality_reports");
            e.HasKey(x => x.Id);
            e.Property(x => x.Summary).HasMaxLength(1000);
            e.Property(x => x.DetailsJson).HasColumnType("jsonb").IsRequired();
            e.Property(x => x.RemediationStep).HasMaxLength(60);
            e.Property(x => x.MinScore).HasPrecision(3, 0);
            e.HasOne(x => x.VideoProduction).WithMany(p => p.QualityReports).HasForeignKey(x => x.VideoProductionId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(x => x.VideoScene).WithMany().HasForeignKey(x => x.VideoSceneId).OnDelete(DeleteBehavior.SetNull);
            e.HasIndex(x => x.VideoProductionId);
            e.HasIndex(x => x.Passed);
        });

        b.Entity<ProviderCost>(e =>
        {
            e.ToTable("provider_costs");
            e.HasKey(x => x.Id);
            e.Property(x => x.Provider).HasMaxLength(80).IsRequired();
            e.Property(x => x.Model).HasMaxLength(160);
            e.Property(x => x.Category).HasMaxLength(32).IsRequired();
            e.Property(x => x.Description).HasMaxLength(600);
            e.Property(x => x.Unit).HasMaxLength(40);
            e.Property(x => x.Quantity).HasPrecision(16, 4);
            e.Property(x => x.UnitCostUsd).HasPrecision(16, 8);
            e.Property(x => x.AmountUsd).HasPrecision(14, 6);
            e.HasOne(x => x.VideoProduction).WithMany(p => p.Costs).HasForeignKey(x => x.VideoProductionId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(x => x.VideoProductionId);
            e.HasIndex(x => x.Provider);
            e.HasIndex(x => x.CreatedAt);
        });

        b.Entity<ProductionBudget>(e =>
        {
            e.ToTable("production_budgets");
            e.HasKey(x => x.Id);
            e.Property(x => x.Name).HasMaxLength(120).IsRequired();
            e.Property(x => x.DailyLimitUsd).HasPrecision(14, 6);
            e.Property(x => x.MonthlyLimitUsd).HasPrecision(14, 6);
            e.Property(x => x.PerVideoLimitUsd).HasPrecision(14, 6);
            e.Property(x => x.PerProviderLimitUsd).HasPrecision(14, 6);
            e.HasIndex(x => x.IsDefault);
        });

        // Nomes de colunas em snake_case para todo o modelo.
        foreach (var entityType in b.Model.GetEntityTypes())
        {
            foreach (var property in entityType.GetProperties())
            {
                var columnName = property.GetColumnName();
                if (columnName == property.Name)
                    property.SetColumnName(ToSnakeCase(property.Name));
            }
        }
    }

    public static string ToSnakeCase(string name)
    {
        if (string.IsNullOrEmpty(name)) return name;
        var sb = new StringBuilder(name.Length + 8);
        for (var i = 0; i < name.Length; i++)
        {
            var c = name[i];
            if (char.IsUpper(c))
            {
                if (i > 0 && (char.IsLower(name[i - 1]) || (i + 1 < name.Length && char.IsLower(name[i + 1]))))
                    sb.Append('_');
                sb.Append(char.ToLowerInvariant(c));
            }
            else sb.Append(c);
        }
        return sb.ToString();
    }
}

/// <summary>Fábrica usada pelo `dotnet ef` (design-time) com a URL direta do Neon (DATABASE_URL_UNPOOLED).</summary>
public sealed class DesignTimeDbContextFactory : IDesignTimeDbContextFactory<NexusDbContext>
{
    public NexusDbContext CreateDbContext(string[] args)
    {
        var directUrl = Environment.GetEnvironmentVariable("DATABASE_URL_UNPOOLED")
                        ?? Environment.GetEnvironmentVariable("DATABASE_URL")
                        ?? throw new InvalidOperationException("Defina DATABASE_URL_UNPOOLED (URL direta do Neon) para gerar/aplicar migrações.");
        var connectionString = NeonConnectionStringFactory.FromUrl(directUrl, pooled: false, applicationName: "nexus-migrations");
        var options = new DbContextOptionsBuilder<NexusDbContext>()
            .UseNpgsql(connectionString, npgsql => npgsql.MigrationsAssembly(typeof(NexusDbContext).Assembly.GetName().Name))
            .Options;
        return new NexusDbContext(options);
    }
}
