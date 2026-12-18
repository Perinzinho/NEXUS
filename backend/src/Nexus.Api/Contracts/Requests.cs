using Nexus.Domain;

namespace Nexus.Api.Contracts;

// ---------- Autenticação ----------
public sealed record LoginRequest(string? Email, string? Password);
public sealed record ChangePasswordRequest(string? CurrentPassword, string? NewPassword);

// ---------- Canais ----------
public sealed record ChannelRequest(
    string? Name, string? Slug, string? Description, string? Language,
    string? CategoryFocus, string? VisualStylePrompt,
    int? TargetDurationSeconds, int? MinReliabilityScore, bool? AutoPublish, bool? IsActive,
    string? VoiceProvider, string? VoiceId, double? VoiceSpeed, double? MusicVolume);

// ---------- Pautas e pesquisas ----------
public sealed record CreateTopicRequest(string? Title, string? Summary, ContentCategory? Category, string[]? Keywords, Guid? ChannelId);
public sealed record UpdateTopicRequest(string? Title, string? Summary, ContentCategory? Category, string[]? Keywords, TopicStatus? Status);
public sealed record UpdateResearchRequest(ResearchStatus? Status, string? Summary);

// ---------- Produções ----------
public sealed record StartProductionRequest(Guid? ChannelId, bool? IsDemo, string? TopicHint, ContentCategory? CategoryHint, DateTime? ScheduledAt, string? IdempotencyKey);
public sealed record PublishProductionRequest(DateTime? ScheduledAt);

// ---------- Roteiros e storyboards ----------
public sealed record UpdateScriptRequest(string? Title, string? Hook, string? Narration, string? Description, string[]? Hashtags, string? ChangeNote);
public sealed record ScriptStatusRequest(ScriptStatus Status);
public sealed record UpdateSceneRequest(string? NarrationExcerpt, string? VisualDescription, string? ImagePrompt, string? CameraMovement, string? Transition, double? DurationSeconds);

// ---------- Contas e OAuth ----------
public sealed record StartOAuthRequest(Guid? ChannelId);

// ---------- Agenda ----------
public sealed record ScheduleRequest(
    ScheduleKind? Kind, Guid? ChannelId, string? Name, ScheduleRecurrence? Recurrence,
    int? TimeOfDayMinutes, int? DayOfWeek, string? TimeZone, bool? IsDemo, bool? IsActive);

// ---------- Agentes ----------
public sealed record UpdateAgentRequest(string? Provider, string? Model, bool? IsEnabled, int? MaxRetries, int? TimeoutSeconds, double? Temperature, string? SystemPrompt);

// ---------- Analytics ----------
public sealed record GenerateRecommendationsRequest(bool? IncludeLlm);

// ---------- Financeiro ----------
public sealed record RevenueRequest(Guid? ChannelId, Guid? VideoId, Platform? Platform, RevenueSource? Source, decimal? Amount, string? Currency, string? Description, DateTime? ReceivedAt);

// ---------- Configurações ----------
public sealed record SettingItem(string? Key, string? Value);
public sealed record UpdateSettingsRequest(List<SettingItem>? Settings);
public sealed record PauseRequest(string? Reason);

// ---------- Publicações ----------
public sealed record RetryPublicationRequest(int? ExtraAttempts);
public sealed record UpdatePublicationRequest(string? Title, string? Description);

// ---------- Agendamento ----------
public sealed record PublicationScheduleSettingsRequest(int VideosPerDay, string PreferredHoursJson, bool AutoPublishEnabled);
