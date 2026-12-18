namespace Nexus.Domain.Entities;

public class Production
{
    public Guid Id { get; set; } = Guid.NewGuid();
    /// <summary>Código legível único da produção (ex.: PRD-20261218-A1B2).</summary>
    public string ReferenceCode { get; set; } = string.Empty;
    public Guid ChannelId { get; set; }
    public Guid? TopicId { get; set; }
    public Guid? ResearchId { get; set; }
    public Guid? ScriptId { get; set; }
    public ProductionStatus Status { get; set; } = ProductionStatus.Pending;
    public ProductionStatus? PreviousStatus { get; set; }
    public int Progress { get; set; }
    public int RetryCount { get; set; }
    public int MaxRetries { get; set; } = 2;
    /// <summary>Chave de idempotência (ex.: schedule:{id}:{data}) para evitar produções duplicadas.</summary>
    public string? IdempotencyKey { get; set; }
    public bool IsDemo { get; set; }
    /// <summary>Tema/direção opcional informado pelo operador para orientar a pesquisa.</summary>
    public string? TopicHint { get; set; }
    /// <summary>Categoria sugerida pelo operador (quando nula, o sistema escolhe).</summary>
    public ContentCategory? CategoryHint { get; set; }
    /// <summary>Quantidade de correções automáticas já aplicadas pelo controle de qualidade.</summary>
    public int RemediationCount { get; set; }
    public string? ErrorMessage { get; set; }
    public string? FailedStep { get; set; }
    public bool CancelRequested { get; set; }
    /// <summary>Quando definido, o worker só inicia a produção a partir desse instante.</summary>
    public DateTime? ScheduledAt { get; set; }
    public DateTime? StartedAt { get; set; }
    public DateTime? CompletedAt { get; set; }
    public DateTime? LastHeartbeatAt { get; set; }
    public DateTime? NextAttemptAt { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;

    public Channel? Channel { get; set; }
    public Topic? Topic { get; set; }
    public Research? Research { get; set; }
    public Script? Script { get; set; }
    public Video? Video { get; set; }
    public ICollection<Asset> Assets { get; set; } = new List<Asset>();
    public ICollection<AgentExecution> Executions { get; set; } = new List<AgentExecution>();
    public ICollection<Cost> Costs { get; set; } = new List<Cost>();
    public ICollection<SystemLog> Logs { get; set; } = new List<SystemLog>();
}

public class Video
{
    public Guid Id { get; set; } = Guid.NewGuid();
    /// <summary>Identificador interno único do vídeo (ex.: VID-20261218-9F3C).</summary>
    public string Code { get; set; } = string.Empty;
    public Guid ProductionId { get; set; }
    public Guid ChannelId { get; set; }
    public Guid? TopicId { get; set; }
    public ContentCategory Category { get; set; }
    public string Title { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public string FileName { get; set; } = string.Empty;
    /// <summary>Caminho relativo ao Storage:RootPath.</summary>
    public string RelativePath { get; set; } = string.Empty;
    public long FileSizeBytes { get; set; }
    public double DurationSeconds { get; set; }
    public int Width { get; set; }
    public int Height { get; set; }
    public double Fps { get; set; }
    public string Sha256 { get; set; } = string.Empty;
    public VideoQualityStatus QualityStatus { get; set; } = VideoQualityStatus.Pending;
    public int QualityScore { get; set; }
    /// <summary>Relatório de QC em JSON (lista de verificações com aprovado/reprovado e detalhes).</summary>
    public string QualityReportJson { get; set; } = "{}";
    public bool IsDemo { get; set; }
    public int Version { get; set; } = 1;
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    public Production? Production { get; set; }
    public Channel? Channel { get; set; }
    public Topic? Topic { get; set; }
    public ICollection<Publication> Publications { get; set; } = new List<Publication>();
    public ICollection<Metric> Metrics { get; set; } = new List<Metric>();
}

public class Publication
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid VideoId { get; set; }
    public Guid ChannelId { get; set; }
    public Guid? PlatformAccountId { get; set; }
    public Platform Platform { get; set; }
    public PublicationStatus Status { get; set; } = PublicationStatus.Pending;
    public DateTime? ScheduledAt { get; set; }
    public DateTime? PublishedAt { get; set; }
    public string? ExternalId { get; set; }
    public string? ExternalUrl { get; set; }
    public string Title { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public string? ErrorMessage { get; set; }
    public int Attempts { get; set; }
    public int MaxAttempts { get; set; } = 5;
    public DateTime? NextRetryAt { get; set; }
    /// <summary>Chave de idempotência: um vídeo só é publicado uma vez por conta em cada plataforma.</summary>
    public string IdempotencyKey { get; set; } = string.Empty;
    public bool IsDemo { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;

    public Video? Video { get; set; }
    public Channel? Channel { get; set; }
    public PlatformAccount? PlatformAccount { get; set; }
    public ICollection<PublicationAttempt> AttemptsHistory { get; set; } = new List<PublicationAttempt>();
    public ICollection<Metric> Metrics { get; set; } = new List<Metric>();
}

public class PublicationAttempt
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid PublicationId { get; set; }
    public int Attempt { get; set; }
    public string Status { get; set; } = string.Empty;
    public int? HttpStatus { get; set; }
    public string RequestSummary { get; set; } = string.Empty;
    public string ResponseSummary { get; set; } = string.Empty;
    public string? Error { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    public Publication? Publication { get; set; }
}

public class Metric
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid VideoId { get; set; }
    public Guid? PublicationId { get; set; }
    public Platform Platform { get; set; }
    public DateTime CapturedAt { get; set; } = DateTime.UtcNow;
    public long Views { get; set; }
    public long Likes { get; set; }
    public long Comments { get; set; }
    public long Shares { get; set; }
    public long? Saves { get; set; }
    /// <summary>Retenção média em percentual (0-100), quando a API da plataforma disponibiliza.</summary>
    public double? RetentionRate { get; set; }
    public long? FollowersGained { get; set; }
    public string RawJson { get; set; } = "{}";

    public Video? Video { get; set; }
    public Publication? Publication { get; set; }
}
