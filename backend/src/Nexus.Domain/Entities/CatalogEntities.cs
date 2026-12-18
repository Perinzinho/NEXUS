namespace Nexus.Domain.Entities;

public class Channel
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = string.Empty;
    public string Slug { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public string Language { get; set; } = "pt-BR";
    /// <summary>Categorias editoriais do canal (lista CSV de ContentCategory).</summary>
    public string CategoryFocus { get; set; } = "Mystery,History,AbandonedPlace,Legend,Unexplained,Curiosities";
    /// <summary>Identidade visual usada em todos os prompts de imagem do canal.</summary>
    public string VisualStylePrompt { get; set; } = "Cinematográfico, misterioso, atmosfera de suspense, iluminação dramática, composição profissional, alto contraste, névoa sutil, paleta fria com detalhes em verde, formato vertical 9:16";
    public int TargetDurationSeconds { get; set; } = 45;
    public int MinReliabilityScore { get; set; } = 55;
    public bool AutoPublish { get; set; }
    public bool IsActive { get; set; } = true;
    public string? VoiceProvider { get; set; }
    public string? VoiceId { get; set; }
    public double VoiceSpeed { get; set; } = 1.0;
    public double MusicVolume { get; set; } = 0.12;
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;

    public ICollection<Production> Productions { get; set; } = new List<Production>();
    public ICollection<Script> Scripts { get; set; } = new List<Script>();
    public ICollection<Publication> Publications { get; set; } = new List<Publication>();
    public ICollection<PlatformAccount> Accounts { get; set; } = new List<PlatformAccount>();
    public ICollection<Schedule> Schedules { get; set; } = new List<Schedule>();
    public ICollection<Revenue> Revenues { get; set; } = new List<Revenue>();
}

public class Agent
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = string.Empty;
    public AgentType Type { get; set; }
    public string Description { get; set; } = string.Empty;
    /// <summary>Provedor preferido: "auto", "openai", "anthropic", "ollama", "tavily", "brave", "wikipedia", "elevenlabs", "azure", "demo"...</summary>
    public string Provider { get; set; } = "auto";
    public string Model { get; set; } = string.Empty;
    public bool IsEnabled { get; set; } = true;
    public int MaxRetries { get; set; } = 2;
    public int TimeoutSeconds { get; set; } = 120;
    public double Temperature { get; set; } = 0.7;
    public string? SystemPrompt { get; set; }
    public DateTime? LastRunAt { get; set; }
    public string ConfigJson { get; set; } = "{}";
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;

    public ICollection<AgentExecution> Executions { get; set; } = new List<AgentExecution>();
}

public class AgentExecution
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid AgentId { get; set; }
    public Guid? ProductionId { get; set; }
    public AgentExecutionStatus Status { get; set; } = AgentExecutionStatus.Running;
    public string InputSummary { get; set; } = string.Empty;
    public string OutputSummary { get; set; } = string.Empty;
    public string? ErrorMessage { get; set; }
    public long TokensIn { get; set; }
    public long TokensOut { get; set; }
    public decimal CostUsd { get; set; }
    public int Attempt { get; set; } = 1;
    public DateTime StartedAt { get; set; } = DateTime.UtcNow;
    public DateTime? FinishedAt { get; set; }
    public long DurationMs { get; set; }

    public Agent? Agent { get; set; }
    public Production? Production { get; set; }
}

public class PlatformAccount
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid ChannelId { get; set; }
    public Platform Platform { get; set; }
    public string DisplayName { get; set; } = string.Empty;
    public string? ExternalAccountId { get; set; }
    public AccountStatus Status { get; set; } = AccountStatus.Disconnected;
    public string? AccessTokenEncrypted { get; set; }
    public string? RefreshTokenEncrypted { get; set; }
    public DateTime? TokenExpiresAt { get; set; }
    public string? Scopes { get; set; }
    public string? MetadataJson { get; set; }
    public DateTime? ConnectedAt { get; set; }
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;

    public Channel? Channel { get; set; }
    public ICollection<Publication> Publications { get; set; } = new List<Publication>();
}

public class OAuthState
{
    public string State { get; set; } = string.Empty;
    public Platform Platform { get; set; }
    public Guid ChannelId { get; set; }
    public string? CodeVerifier { get; set; }
    public string? ReturnUrl { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime ExpiresAt { get; set; }
    public bool IsConsumed { get; set; }
}

public class Schedule
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public ScheduleKind Kind { get; set; } = ScheduleKind.Production;
    public Guid ChannelId { get; set; }
    public Guid? ProductionId { get; set; }
    public Guid? PublicationId { get; set; }
    public string Name { get; set; } = string.Empty;
    public ScheduleRecurrence Recurrence { get; set; } = ScheduleRecurrence.Daily;
    /// <summary>Horário local em minutos desde 00:00 (ex.: 540 = 09:00).</summary>
    public int TimeOfDayMinutes { get; set; } = 540;
    /// <summary>Dia da semana para recorrência semanal (0 = domingo).</summary>
    public int? DayOfWeek { get; set; }
    public string TimeZone { get; set; } = "America/Sao_Paulo";
    public bool IsDemo { get; set; }
    public bool IsActive { get; set; } = true;
    public DateTime? NextRunAt { get; set; }
    public DateTime? LastRunAt { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;

    public Channel? Channel { get; set; }
}

public class AdminUser
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = string.Empty;
    public string Email { get; set; } = string.Empty;
    public string PasswordHash { get; set; } = string.Empty;
    public string Role { get; set; } = "Admin";
    public bool IsActive { get; set; } = true;
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? LastLoginAt { get; set; }
}

public class AppSetting
{
    public string Key { get; set; } = string.Empty;
    public string Value { get; set; } = string.Empty;
    public string? Description { get; set; }
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
}

public class SystemLog
{
    public long Id { get; set; }
    public DateTime Timestamp { get; set; } = DateTime.UtcNow;
    public string Level { get; set; } = "Information";
    public string Category { get; set; } = "System";
    public string Message { get; set; } = string.Empty;
    public string? DetailsJson { get; set; }
    public Guid? ProductionId { get; set; }
    public Guid? AgentExecutionId { get; set; }
    public string? CorrelationId { get; set; }
}

public class Recommendation
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid? ChannelId { get; set; }
    public string Title { get; set; } = string.Empty;
    public string Body { get; set; } = string.Empty;
    /// <summary>Base factual da recomendação (métricas que a sustentam).</summary>
    public string Basis { get; set; } = string.Empty;
    /// <summary>"Rule" (heurística sobre métricas reais) ou "Analyst" (LLM).</summary>
    public string Source { get; set; } = "Rule";
    public bool IsDismissed { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}
