namespace Nexus.Domain;

public enum ProductionStatus
{
    Pending,
    Researching,
    ScriptGeneration,
    Storyboarding,
    AudioGeneration,
    VisualGeneration,
    Rendering,
    QualityCheck,
    ReadyToPublish,
    Publishing,
    Published,
    Failed,
    Cancelled
}

public enum ContentCategory
{
    Mystery,
    History,
    AbandonedPlace,
    Legend,
    Unexplained,
    Curiosities
}

public enum TopicStatus
{
    Proposed,
    Approved,
    Rejected,
    Used
}

public enum ResearchStatus
{
    Draft,
    Approved,
    Rejected
}

public enum ClaimKind
{
    Fact,
    Hypothesis,
    Legend,
    Speculation
}

public enum SourceKind
{
    Encyclopedia,
    OfficialData,
    News,
    Academic,
    Book,
    Other
}

public enum ReliabilityLevel
{
    Low,
    Medium,
    High
}

public enum ScriptStatus
{
    Draft,
    Approved,
    Rejected,
    Used
}

public enum SceneStatus
{
    Pending,
    ImageReady,
    Failed
}

public enum AssetKind
{
    SceneImage,
    Narration,
    Music,
    Sfx,
    Video,
    Subtitle,
    Thumbnail
}

public enum VideoQualityStatus
{
    Pending,
    Passed,
    Failed
}

public enum Platform
{
    YouTubeShorts,
    InstagramReels,
    TikTok,
    FacebookReels
}

public enum PublicationStatus
{
    Pending,
    Scheduled,
    Uploading,
    Processing,
    Published,
    Failed,
    Cancelled
}

public enum AgentType
{
    Research,
    Script,
    ArtDirector,
    Voice,
    Video,
    QualityControl,
    Publisher,
    Analytics,
    Analyst
}

public enum AgentExecutionStatus
{
    Running,
    Succeeded,
    Failed,
    Cancelled,
    TimedOut
}

public enum CostCategory
{
    Llm,
    Tts,
    Image,
    Music,
    Infrastructure,
    Other
}

public enum RevenueSource
{
    AdSense,
    BrandDeal,
    Affiliate,
    Sponsorship,
    Other
}

public enum ScheduleKind
{
    Production,
    Publication
}

public enum ScheduleRecurrence
{
    Once,
    Daily,
    Weekly
}

public enum AccountStatus
{
    Disconnected,
    Connected,
    NeedsReauth,
    Error
}

public static class DomainLabels
{
    public static string PtBr(this Platform platform) => platform switch
    {
        Platform.YouTubeShorts => "YouTube Shorts",
        Platform.InstagramReels => "Instagram Reels",
        Platform.TikTok => "TikTok",
        Platform.FacebookReels => "Facebook Reels",
        _ => platform.ToString()
    };

    public static string PtBr(this ContentCategory category) => category switch
    {
        ContentCategory.Mystery => "Mistérios",
        ContentCategory.History => "História",
        ContentCategory.AbandonedPlace => "Lugares abandonados",
        ContentCategory.Legend => "Lendas",
        ContentCategory.Unexplained => "Fenômenos inexplicados",
        ContentCategory.Curiosities => "Curiosidades",
        _ => category.ToString()
    };

    public static string PtBr(this ProductionStatus status) => status switch
    {
        ProductionStatus.Pending => "Na fila",
        ProductionStatus.Researching => "Pesquisando",
        ProductionStatus.ScriptGeneration => "Gerando roteiro",
        ProductionStatus.Storyboarding => "Criando storyboard",
        ProductionStatus.AudioGeneration => "Gerando narração",
        ProductionStatus.VisualGeneration => "Gerando imagens",
        ProductionStatus.Rendering => "Renderizando vídeo",
        ProductionStatus.QualityCheck => "Controle de qualidade",
        ProductionStatus.ReadyToPublish => "Pronto para publicar",
        ProductionStatus.Publishing => "Publicando",
        ProductionStatus.Published => "Publicado",
        ProductionStatus.Failed => "Falhou",
        ProductionStatus.Cancelled => "Cancelado",
        _ => status.ToString()
    };
}
