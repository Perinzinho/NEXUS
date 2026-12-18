namespace Nexus.Domain.Entities;

/// <summary>Provedor de geração audiovisual cadastrado no sistema.</summary>
public class VideoProvider
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = string.Empty;
    public VideoProviderKind Kind { get; set; }
    /// <summary>Tipo de geração que o provedor suporta (ex.: "video", "image", "motion", "programmatic").</summary>
    public string GenerationType { get; set; } = string.Empty;
    public bool IsEnabled { get; set; } = true;
    public int Priority { get; set; } = 100; // menor = maior prioridade
    public int MaxRetries { get; set; } = 2;
    public int TimeoutSeconds { get; set; } = 300;
    public bool IsDemo { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;

    public ICollection<ProviderModel> Models { get; set; } = new List<ProviderModel>();
    public ICollection<ProviderConfiguration> Configurations { get; set; } = new List<ProviderConfiguration>();
    public ICollection<ProviderCost> Costs { get; set; } = new List<ProviderCost>();
}

/// <summary>Modelo disponível em um provedor (ex.: "kling-v1.5", "veo-2", "hera-motion-1").</summary>
public class ProviderModel
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid VideoProviderId { get; set; }
    public string ModelId { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
    public bool IsEnabled { get; set; } = true;
    public decimal? PriceUsdPerUnit { get; set; }
    public string PriceUnit { get; set; } = "unit"; // ex.: "second", "image", "video", "1k_tokens"
    public int? MaxDurationSeconds { get; set; }
    public int? MaxWidth { get; set; }
    public int? MaxHeight { get; set; }
    public string? SupportedAspectRatiosJson { get; set; } // "9:16,16:9,1:1"
    public string? CapabilitiesJson { get; set; } // capacidades específicas do modelo
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    public VideoProvider? VideoProvider { get; set; }
}

/// <summary>Configuração de credenciais de um provedor (armazenada criptografada).</summary>
public class ProviderConfiguration
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid VideoProviderId { get; set; }
    public string ConfigKey { get; set; } = string.Empty; // ex.: "api_key", "access_token", "refresh_token"
    public string? EncryptedValue { get; set; }
    public bool IsActive { get; set; } = true;
    public DateTime? ExpiresAt { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;

    public VideoProvider? VideoProvider { get; set; }
}

/// <summary>Produção de vídeo do NEXUS Video Engine (relacionada à Production existente).</summary>
public class VideoProduction
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid ProductionId { get; set; } // referência à Production do pipeline existente
    public string ReferenceCode { get; set; } = string.Empty;
    public VideoGenerationMode Mode { get; set; } = VideoGenerationMode.Automatic;
    public VisualStyle VisualStyle { get; set; } = VisualStyle.Cinematic;
    public string? TopicHint { get; set; }
    public int TargetDurationSeconds { get; set; } = 60;
    public int Width { get; set; } = 1080;
    public int Height { get; set; } = 1920;
    public int Fps { get; set; } = 30;
    public VideoGenerationStatus Status { get; set; } = VideoGenerationStatus.Pending;
    public string? ErrorMessage { get; set; }
    public string? FailedStep { get; set; }
    public int RemediationCount { get; set; }
    public int MaxRetries { get; set; } = 2;
    public decimal TotalCostUsd { get; set; }
    public bool IsDemo { get; set; }
    public DateTime? ScheduledAt { get; set; }
    public DateTime? StartedAt { get; set; }
    public DateTime? CompletedAt { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;

    public Production? Production { get; set; }
    public VideoStoryboard? Storyboard { get; set; }
    public ICollection<VideoScene> Scenes { get; set; } = new List<VideoScene>();
    public ICollection<VideoGenerationTask> Tasks { get; set; } = new List<VideoGenerationTask>();
    public ICollection<GeneratedAsset> Assets { get; set; } = new List<GeneratedAsset>();
    public ICollection<VideoQualityReport> QualityReports { get; set; } = new List<VideoQualityReport>();
    public ICollection<ProviderCost> Costs { get; set; } = new List<ProviderCost>();
}

/// <summary>Cena de vídeo dentro de uma produção.</summary>
public class VideoScene
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid VideoProductionId { get; set; }
    public int Number { get; set; }
    public string NarrationExcerpt { get; set; } = string.Empty;
    public string VisualDescription { get; set; } = string.Empty;
    public string ImagePrompt { get; set; } = string.Empty;
    public string? VideoPrompt { get; set; } // prompt para geração de vídeo (Kling, Veo)
    public double EstimatedDurationSeconds { get; set; }
    public double StartSeconds { get; set; }
    public double EndSeconds { get; set; }
    public string CameraMovement { get; set; } = string.Empty;
    public string Transition { get; set; } = "fade";
    public string EffectsJson { get; set; } = "[]";
    public VisualStyle VisualStyle { get; set; }
    public string? RecommendedProvider { get; set; } // provedor recomendado pelo Model Router
    public string? UsedProvider { get; set; } // provedor realmente utilizado
    public string? UsedModel { get; set; }
    public VideoGenerationStatus Status { get; set; } = VideoGenerationStatus.Pending;
    public string? ResultFileRelativePath { get; set; }
    public long? ResultFileSizeBytes { get; set; }
    public int AttemptCount { get; set; }
    public int MaxAttempts { get; set; } = 3;
    public string? LastError { get; set; }
    public GenerationErrorType? LastErrorType { get; set; }
    public decimal CostUsd { get; set; }
    public bool IsDemo { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;

    public VideoProduction? VideoProduction { get; set; }
    public ICollection<VideoGenerationTask> Tasks { get; set; } = new List<VideoGenerationTask>();
}

/// <summary>Tarefa assíncrona de geração de uma cena ou ativo.</summary>
public class VideoGenerationTask
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid VideoProductionId { get; set; }
    public Guid? VideoSceneId { get; set; }
    public string ProviderName { get; set; } = string.Empty;
    public string ModelId { get; set; } = string.Empty;
    public string TaskType { get; set; } = string.Empty; // "scene_video", "scene_image", "audio", "subtitle", "composite"
    public string RequestJson { get; set; } = "{}"; // solicitação serializada para o provedor
    public string? ExternalTaskId { get; set; } // ID do provedor externo (quando assíncrono)
    public VideoGenerationStatus Status { get; set; } = VideoGenerationStatus.Pending;
    public int Attempt { get; set; } = 1;
    public int MaxAttempts { get; set; } = 3;
    public string? ErrorMessage { get; set; }
    public GenerationErrorType? ErrorType { get; set; }
    public bool IsFallback { get; set; } // true se esta tarefa é um fallback de outra
    public string? FallbackFromProvider { get; set; } // provedor original que falhou
    public string? ResultFileRelativePath { get; set; }
    public string? ResultUrl { get; set; }
    public decimal CostUsd { get; set; }
    public int DurationSeconds { get; set; }
    public bool IsDemo { get; set; }
    public DateTime? StartedAt { get; set; }
    public DateTime? CompletedAt { get; set; }
    public DateTime? NextRetryAt { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;

    public VideoProduction? VideoProduction { get; set; }
    public VideoScene? VideoScene { get; set; }
    public ICollection<VideoGenerationAttempt> Attempts { get; set; } = new List<VideoGenerationAttempt>();
}

/// <summary>Histórico de tentativas de uma tarefa de geração (para fallback e auditoria).</summary>
public class VideoGenerationAttempt
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid VideoGenerationTaskId { get; set; }
    public int AttemptNumber { get; set; }
    public string ProviderName { get; set; } = string.Empty;
    public string ModelId { get; set; } = string.Empty;
    public VideoGenerationStatus Status { get; set; }
    public GenerationErrorType? ErrorType { get; set; }
    public string? ErrorMessage { get; set; }
    public int? HttpStatus { get; set; }
    public int DurationMs { get; set; }
    public decimal CostUsd { get; set; }
    public string? ResultFileRelativePath { get; set; }
    public string ResponseSummary { get; set; } = string.Empty;
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    public VideoGenerationTask? VideoGenerationTask { get; set; }
}

/// <summary>Ativo gerado (vídeo de cena, imagem, áudio, legenda, etc.).</summary>
public class GeneratedAsset
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid VideoProductionId { get; set; }
    public Guid? VideoSceneId { get; set; }
    public GeneratedAssetKind Kind { get; set; }
    public string FileName { get; set; } = string.Empty;
    public string RelativePath { get; set; } = string.Empty;
    public string MimeType { get; set; } = "application/octet-stream";
    public long SizeBytes { get; set; }
    public int? Width { get; set; }
    public int? Height { get; set; }
    public double? DurationSeconds { get; set; }
    public string Provider { get; set; } = string.Empty;
    public string? Model { get; set; }
    public string License { get; set; } = string.Empty;
    public string CopyrightNote { get; set; } = string.Empty;
    public string Sha256 { get; set; } = string.Empty;
    public bool IsDemo { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    public VideoProduction? VideoProduction { get; set; }
    public VideoScene? VideoScene { get; set; }
}

/// <summary>Storyboard estruturado para uma produção de vídeo.</summary>
public class VideoStoryboard
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid VideoProductionId { get; set; }
    public int Version { get; set; } = 1;
    public string Title { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public VisualStyle VisualStyle { get; set; }
    public int TotalScenes { get; set; }
    public double TotalDurationSeconds { get; set; }
    public string NotesJson { get; set; } = "{}";
    public bool IsApproved { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;

    public VideoProduction? VideoProduction { get; set; }
    public ICollection<VideoScene> Scenes { get; set; } = new List<VideoScene>();
}

/// <summary>Template visual para manter a identidade do canal entre produções.</summary>
public class VideoTemplate
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = string.Empty;
    public VisualStyle VisualStyle { get; set; }
    public string Description { get; set; } = string.Empty;
    public string ConfigJson { get; set; } = "{}"; // cores, fontes, transições, movimentos, overlays
    public bool IsDefault { get; set; }
    public bool IsEnabled { get; set; } = true;
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
}

/// <summary>Relatório detalhado de controle de qualidade de um vídeo/cena.</summary>
public class VideoQualityReport
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid VideoProductionId { get; set; }
    public Guid? VideoSceneId { get; set; }
    public int Score { get; set; } // 0-100
    public bool Passed { get; set; }
    public int MinScore { get; set; } // pontuação mínima configurada
    public string Summary { get; set; } = string.Empty;
    public string DetailsJson { get; set; } = "{}";
    public List<string> FailedChecks => string.IsNullOrWhiteSpace(DetailsJson)
        ? []
        : System.Text.Json.JsonSerializer.Deserialize<List<string>>(DetailsJson) ?? [];
    public string? RemediationStep { get; set; } // etapa para reprocessar (ex.: "VisualGeneration")
    public bool IsDemo { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    public VideoProduction? VideoProduction { get; set; }
    public VideoScene? VideoScene { get; set; }
}

/// <summary>Custo registrado por provedor/operação.</summary>
public class ProviderCost
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid VideoProductionId { get; set; }
    public string Provider { get; set; } = string.Empty;
    public string? Model { get; set; }
    public string Category { get; set; } = string.Empty; // "video", "image", "audio", "subtitle", "composite"
    public string Description { get; set; } = string.Empty;
    public decimal Quantity { get; set; }
    public string Unit { get; set; } = "unit";
    public decimal UnitCostUsd { get; set; }
    public decimal AmountUsd { get; set; }
    public bool IsDemo { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    public VideoProduction? VideoProduction { get; set; }
}

/// <summary>Orçamento de produção (limites configuráveis).</summary>
public class ProductionBudget
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = string.Empty;
    public decimal DailyLimitUsd { get; set; }
    public decimal MonthlyLimitUsd { get; set; }
    public decimal PerVideoLimitUsd { get; set; }
    public decimal PerProviderLimitUsd { get; set; }
    public int MaxDailyProductions { get; set; }
    public bool IsEnabled { get; set; } = true;
    public bool IsDefault { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
}

/// <summary>Configurações de agendamento de publicação por canal: frequência diária e horários preferenciais (fuso America/Sao_Paulo).</summary>
public class PublicationScheduleSettings
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid ChannelId { get; set; }
    /// <summary>Vídeos por dia: 1, 2 ou 3.</summary>
    public int VideosPerDay { get; set; } = 1;
    /// <summary>Horários preferenciais em 24h (ex.: "09:00,14:00,18:00").</summary>
    public string PreferredHoursJson { get; set; } = "09:00";
    public TimeZoneInfo TimeZone { get; set; } = TimeZoneInfo.FindSystemTimeZoneById("E. South America Standard Time"); // America/Sao_Paulo
    public bool AutoPublishEnabled { get; set; } = false;
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;

    public Channel? Channel { get; set; }
}
