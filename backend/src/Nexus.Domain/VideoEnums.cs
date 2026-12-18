namespace Nexus.Domain;

/// <summary>Tipos de provedor de geração audiovisual suportados pelo NEXUS Video Engine.</summary>
public enum VideoProviderKind
{
    /// <summary>Renderização local com FFmpeg (imagens + áudio -> vídeo). Sempre disponível.</summary>
    Ffmpeg,
    /// <summary>Hera — motion graphics, animações gráficas, tipografia animada.</summary>
    Hera,
    /// <summary>Kling AI — cenas cinematográficas, animação de imagens e vídeo a partir de prompts.</summary>
    Kling,
    /// <summary>Google Veo — geração de cenas audiovisuais a partir de descrições e imagens.</summary>
    Veo,
    /// <summary>Remotion — animações programáticas (React), gráficos, mapas, documentos, transições.</summary>
    Remotion,
    /// <summary>Modo demonstração (simulado, sem custo real, sem chamada a API externa).</summary>
    Demo
}

/// <summary>Status de uma tarefa de geração de vídeo/cena.</summary>
public enum VideoGenerationStatus
{
    Pending,
    Queued,
    Processing,
    Completed,
    Failed,
    Cancelled,
    TimedOut
}

/// <summary>Classificação da natureza de um erro de geração, para decidir se é retentável e se dispara fallback.</summary>
public enum GenerationErrorType
{
    /// <summary>Erro temporário de rede/serviço. Retentável.</summary>
    Temporary,
    /// <summary>Erro de autenticação/credenciais inválidas. Não retentável sem reconfiguração.</summary>
    Authentication,
    /// <summary>Falta de créditos ou saldo insuficiente no provedor.</summary>
    CreditsExhausted,
    /// <summary>Limite de requisições (rate limit). Retentável após backoff.</summary>
    RateLimit,
    /// <summary>Timeout da operação.</summary>
    Timeout,
    /// <summary>Falha de processamento do provedor.</summary>
    Processing,
    /// <summary>Arquivo gerado inválido/corrompido.</summary>
    InvalidFile,
    /// <summary>Resultado reprovado na avaliação de qualidade.</summary>
    QualityRejected,
    /// <summary>Provedor não configurado (credenciais ausentes).</summary>
    NotConfigured
}

/// <summary>Modo de execução da NEXUS Video Engine.</summary>
public enum VideoGenerationMode
{
    /// <summary>O usuário aprova cada etapa antes de prosseguir.</summary>
    Manual,
    /// <summary>O sistema propõe e executa, mas a publicação exige aprovação.</summary>
    Semiautomatic,
    /// <summary>Execução completa sem intervenção humana (dentro dos limites configurados).</summary>
    Automatic
}

/// <summary>Tipo de ativo gerado.</summary>
public enum GeneratedAssetKind
{
    VideoScene,
    Image,
    AudioNarration,
    AudioMusic,
    AudioSfx,
    Subtitle,
    Thumbnail,
    CompositeVideo
}

/// <summary>Estilos de direção de arte disponíveis.</summary>
public enum VisualStyle
{
    InvestigativeDocumentary,
    SecretFiles,
    DocumentaryCollage,
    IllustratedAnimation,
    MotionGraphics,
    Cinematic,
    HistoricalReconstruction
}

public static class VideoDomainLabels
{
    public static string PtBr(this VideoProviderKind kind) => kind switch
    {
        VideoProviderKind.Ffmpeg => "FFmpeg (local)",
        VideoProviderKind.Hera => "Hera",
        VideoProviderKind.Kling => "Kling AI",
        VideoProviderKind.Veo => "Google Veo",
        VideoProviderKind.Remotion => "Remotion",
        VideoProviderKind.Demo => "Demonstração",
        _ => kind.ToString()
    };

    public static string PtBr(this VideoGenerationStatus status) => status switch
    {
        VideoGenerationStatus.Pending => "Pendente",
        VideoGenerationStatus.Queued => "Na fila",
        VideoGenerationStatus.Processing => "Processando",
        VideoGenerationStatus.Completed => "Concluído",
        VideoGenerationStatus.Failed => "Falhou",
        VideoGenerationStatus.Cancelled => "Cancelado",
        VideoGenerationStatus.TimedOut => "Tempo esgotado",
        _ => status.ToString()
    };

    public static string PtBr(this GenerationErrorType type) => type switch
    {
        GenerationErrorType.Temporary => "Erro temporário",
        GenerationErrorType.Authentication => "Falha de autenticação",
        GenerationErrorType.CreditsExhausted => "Créditos esgotados",
        GenerationErrorType.RateLimit => "Limite de requisições",
        GenerationErrorType.Timeout => "Tempo esgotado",
        GenerationErrorType.Processing => "Falha de processamento",
        GenerationErrorType.InvalidFile => "Arquivo inválido",
        GenerationErrorType.QualityRejected => "Reprovado na qualidade",
        GenerationErrorType.NotConfigured => "Não configurado",
        _ => type.ToString()
    };

    public static string PtBr(this VideoGenerationMode mode) => mode switch
    {
        VideoGenerationMode.Manual => "Manual",
        VideoGenerationMode.Semiautomatic => "Semiautomático",
        VideoGenerationMode.Automatic => "Automático",
        _ => mode.ToString()
    };

    public static string PtBr(this VisualStyle style) => style switch
    {
        VisualStyle.InvestigativeDocumentary => "Documentário investigativo",
        VisualStyle.SecretFiles => "Arquivos secretos",
        VisualStyle.DocumentaryCollage => "Colagem documental",
        VisualStyle.IllustratedAnimation => "Animação ilustrada",
        VisualStyle.MotionGraphics => "Motion graphics",
        VisualStyle.Cinematic => "Cinematográfico",
        VisualStyle.HistoricalReconstruction => "Reconstrução histórica",
        _ => style.ToString()
    };
}
