namespace Nexus.Domain.Entities;

public class Topic
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid? ChannelId { get; set; }
    public string Title { get; set; } = string.Empty;
    /// <summary>Título normalizado (minúsculas, sem acentos/pontuação) usado na detecção de duplicidade.</summary>
    public string NormalizedTitle { get; set; } = string.Empty;
    public string Summary { get; set; } = string.Empty;
    public ContentCategory Category { get; set; }
    public string KeywordsJson { get; set; } = "[]";
    /// <summary>Pontuação editorial de 0 a 100 (potencial narrativo, verificabilidade, originalidade).</summary>
    public int EditorialScore { get; set; }
    public int NarrativePotential { get; set; }
    public TopicStatus Status { get; set; } = TopicStatus.Proposed;
    public bool IsDemo { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? UsedAt { get; set; }

    public Channel? Channel { get; set; }
    public Research? Research { get; set; }
    public ICollection<Script> Scripts { get; set; } = new List<Script>();
}

public class Research
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid TopicId { get; set; }
    public Guid? ChannelId { get; set; }
    public string Summary { get; set; } = string.Empty;
    /// <summary>Lista JSON de Claims (Kind, Text, SourceUrl). Separa fatos, hipóteses, lendas e especulações.</summary>
    public string ClaimsJson { get; set; } = "[]";
    /// <summary>Grau de confiabilidade de 0 a 100, calculado a partir das fontes e da proporção de fatos verificados.</summary>
    public int ReliabilityScore { get; set; }
    public ResearchStatus Status { get; set; } = ResearchStatus.Draft;
    public string SearchProvider { get; set; } = string.Empty;
    public string SynthesisProvider { get; set; } = string.Empty;
    public string Query { get; set; } = string.Empty;
    public bool IsDemo { get; set; }
    public DateTime AccessedAt { get; set; } = DateTime.UtcNow;
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    public Topic? Topic { get; set; }
    public ICollection<Source> Sources { get; set; } = new List<Source>();
}

public class Source
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid ResearchId { get; set; }
    public string Title { get; set; } = string.Empty;
    public string Url { get; set; } = string.Empty;
    public string Publisher { get; set; } = string.Empty;
    public SourceKind Kind { get; set; } = SourceKind.Other;
    public ReliabilityLevel Reliability { get; set; } = ReliabilityLevel.Medium;
    public DateTime? PublishedAt { get; set; }
    public DateTime AccessedAt { get; set; } = DateTime.UtcNow;
    public string? Notes { get; set; }

    public Research? Research { get; set; }
}

public class Script
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid TopicId { get; set; }
    public Guid ResearchId { get; set; }
    public Guid ChannelId { get; set; }
    public string Title { get; set; } = string.Empty;
    public string Hook { get; set; } = string.Empty;
    public string Narration { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public string HashtagsJson { get; set; } = "[]";
    public string KeywordsJson { get; set; } = "[]";
    public int EstimatedDurationSeconds { get; set; }
    public ScriptStatus Status { get; set; } = ScriptStatus.Draft;
    public int CurrentVersion { get; set; } = 1;
    public string LlmProvider { get; set; } = string.Empty;
    public string Model { get; set; } = string.Empty;
    public bool IsDemo { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;

    public Topic? Topic { get; set; }
    public Research? Research { get; set; }
    public Channel? Channel { get; set; }
    public ICollection<ScriptVersion> Versions { get; set; } = new List<ScriptVersion>();
    public ICollection<Scene> Scenes { get; set; } = new List<Scene>();

    /// <summary>Estimativa de duração da narração em pt-BR (~145 palavras por minuto em ritmo de suspense).</summary>
    public static int EstimateDurationSeconds(string narration, double wordsPerMinute = 145)
    {
        if (string.IsNullOrWhiteSpace(narration)) return 0;
        var words = narration.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length;
        return Math.Max(1, (int)Math.Ceiling(words / wordsPerMinute * 60.0));
    }
}

public class ScriptVersion
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid ScriptId { get; set; }
    public int Version { get; set; }
    public string Title { get; set; } = string.Empty;
    public string Hook { get; set; } = string.Empty;
    public string Narration { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public string ChangeNote { get; set; } = string.Empty;
    public string Author { get; set; } = "system";
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    public Script? Script { get; set; }
}

public class Scene
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid ScriptId { get; set; }
    public int Number { get; set; }
    /// <summary>Trecho da narração correspondente à cena.</summary>
    public string NarrationExcerpt { get; set; } = string.Empty;
    /// <summary>Duração real da cena (após a geração do áudio) ou estimada antes disso.</summary>
    public double DurationSeconds { get; set; }
    public double StartSeconds { get; set; }
    public double EndSeconds { get; set; }
    public string VisualDescription { get; set; } = string.Empty;
    public string ImagePrompt { get; set; } = string.Empty;
    public string CameraMovement { get; set; } = "zoom-in";
    public string EffectsJson { get; set; } = "[]";
    public string Transition { get; set; } = "fade";
    public Guid? ImageAssetId { get; set; }
    public Guid? NarrationAssetId { get; set; }
    public VisualStyle VisualStyle { get; set; } = VisualStyle.Cinematic;
    public SceneStatus Status { get; set; } = SceneStatus.Pending;
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;

    public Script? Script { get; set; }
    public Asset? ImageAsset { get; set; }
    public Asset? NarrationAsset { get; set; }
}

public class Asset
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid? ChannelId { get; set; }
    public Guid? ProductionId { get; set; }
    public AssetKind Kind { get; set; }
    public string FileName { get; set; } = string.Empty;
    /// <summary>Caminho relativo ao diretório de armazenamento (Storage:RootPath).</summary>
    public string RelativePath { get; set; } = string.Empty;
    public string MimeType { get; set; } = "application/octet-stream";
    public long SizeBytes { get; set; }
    public int? Width { get; set; }
    public int? Height { get; set; }
    public double? DurationSeconds { get; set; }
    public string Provider { get; set; } = string.Empty;
    public bool IsDemo { get; set; }
    /// <summary>Licença / direito de utilização. Ex.: "Gerado por IA", "CC0", "Domínio público".</summary>
    public string License { get; set; } = string.Empty;
    public string CopyrightNote { get; set; } = string.Empty;
    public string Sha256 { get; set; } = string.Empty;
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    public Production? Production { get; set; }
}
