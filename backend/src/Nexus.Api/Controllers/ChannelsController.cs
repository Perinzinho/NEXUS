using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Nexus.Api.Contracts;
using Nexus.Api.Support;
using Nexus.Application.Abstractions;
using Nexus.Application.Common;
using Nexus.Domain;
using Nexus.Domain.Entities;

namespace Nexus.Api.Controllers;

[ApiController]
[Route("api/channels")]
[Authorize]
public sealed class ChannelsController : ControllerBase
{
    private readonly INexusDbContext _db;
    private readonly IClock _clock;

    public ChannelsController(INexusDbContext db, IClock clock)
    {
        _db = db;
        _clock = clock;
    }

    public static string NormalizeCategoryFocus(string? raw, string fallback = "Mystery,History,AbandonedPlace,Legend,Unexplained,Curiosities")
    {
        if (string.IsNullOrWhiteSpace(raw)) return fallback;
        var names = Enum.GetNames<ContentCategory>();
        var parsed = raw.Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(token => names.FirstOrDefault(n => n.Equals(token, StringComparison.OrdinalIgnoreCase)))
            .Where(n => n is not null)
            .Distinct()
            .ToList();
        if (parsed.Count == 0) throw new ValidationException($"Informe ao menos uma categoria válida: {string.Join(", ", names)}.");
        return string.Join(",", parsed!);
    }

    public static string Slugify(string? value)
    {
        var normalized = TextAnalysis.Normalize(value);
        var slug = normalized.Replace(' ', '-');
        return slug.Length > 70 ? slug[..70].TrimEnd('-') : slug;
    }

    [HttpGet]
    public async Task<IActionResult> List(CancellationToken ct)
    {
        var channels = await _db.Channels.AsNoTracking().OrderBy(c => c.Name).ToListAsync(ct);
        var productionCounts = await _db.Productions.AsNoTracking().GroupBy(p => p.ChannelId).Select(g => new { g.Key, Count = g.Count(), Published = g.Count(p => p.Status == ProductionStatus.Published) }).ToListAsync(ct);
        var videoCounts = await _db.Videos.AsNoTracking().GroupBy(v => v.ChannelId).Select(g => new { g.Key, Count = g.Count() }).ToListAsync(ct);
        var accountCounts = await _db.PlatformAccounts.AsNoTracking().GroupBy(a => a.ChannelId).Select(g => new { g.Key, Count = g.Count(), Connected = g.Count(a => a.Status == AccountStatus.Connected) }).ToListAsync(ct);
        var scheduleCounts = await _db.Schedules.AsNoTracking().GroupBy(s => s.ChannelId).Select(g => new { g.Key, Count = g.Count(), Active = g.Count(s => s.IsActive) }).ToListAsync(ct);

        var items = channels.Select(c => new
        {
            c.Id, c.Name, c.Slug, c.Description, c.Language, c.CategoryFocus,
            categories = SplitCategories(c.CategoryFocus),
            c.VisualStylePrompt, c.TargetDurationSeconds, c.MinReliabilityScore, c.AutoPublish, c.IsActive,
            c.VoiceProvider, c.VoiceId, c.VoiceSpeed, c.MusicVolume, c.CreatedAt, c.UpdatedAt,
            stats = new
            {
                productions = productionCounts.FirstOrDefault(x => x.Key == c.Id)?.Count ?? 0,
                published = productionCounts.FirstOrDefault(x => x.Key == c.Id)?.Published ?? 0,
                videos = videoCounts.FirstOrDefault(x => x.Key == c.Id)?.Count ?? 0,
                accounts = accountCounts.FirstOrDefault(x => x.Key == c.Id)?.Count ?? 0,
                connectedAccounts = accountCounts.FirstOrDefault(x => x.Key == c.Id)?.Connected ?? 0,
                schedules = scheduleCounts.FirstOrDefault(x => x.Key == c.Id)?.Count ?? 0,
                activeSchedules = scheduleCounts.FirstOrDefault(x => x.Key == c.Id)?.Active ?? 0
            }
        }).ToList();
        return Ok(new { items });
    }

    [HttpGet("{id:guid}")]
    public async Task<IActionResult> Get(Guid id, CancellationToken ct)
    {
        var channel = await _db.Channels.AsNoTracking().FirstOrDefaultAsync(c => c.Id == id, ct) ?? throw new NotFoundException("Canal não encontrado.");
        var productions = await _db.Productions.AsNoTracking().Where(p => p.ChannelId == id).GroupBy(p => p.Status).Select(g => new { Status = g.Key, Count = g.Count() }).ToListAsync(ct);
        var accounts = await _db.PlatformAccounts.AsNoTracking().Where(a => a.ChannelId == id).OrderBy(a => a.Platform).ToListAsync(ct);
        var schedules = await _db.Schedules.AsNoTracking().Where(s => s.ChannelId == id).OrderBy(s => s.NextRunAt).ToListAsync(ct);
        return Ok(new
        {
            channel = new
            {
                channel.Id, channel.Name, channel.Slug, channel.Description, channel.Language, channel.CategoryFocus,
                categories = SplitCategories(channel.CategoryFocus), channel.VisualStylePrompt, channel.TargetDurationSeconds,
                channel.MinReliabilityScore, channel.AutoPublish, channel.IsActive, channel.VoiceProvider, channel.VoiceId,
                channel.VoiceSpeed, channel.MusicVolume, channel.CreatedAt, channel.UpdatedAt
            },
            productionsByStatus = productions.ToDictionary(p => p.Status.ToString(), p => p.Count),
            accounts = accounts.Select(AccountView),
            schedules = schedules.Select(s => new
            {
                s.Id, s.Kind, s.Name, s.Recurrence, s.TimeOfDayMinutes, s.DayOfWeek, s.TimeZone, s.IsDemo, s.IsActive, s.NextRunAt, s.LastRunAt
            })
        });
    }

    [HttpPost]
    public async Task<IActionResult> Create([FromBody] ChannelRequest request, CancellationToken ct)
    {
        var name = request.Name.Require("nome", 120);
        var slug = string.IsNullOrWhiteSpace(request.Slug) ? Slugify(name) : Slugify(request.Slug);
        if (slug.Length < 2) throw new ValidationException("Não foi possível gerar um identificador (slug) válido para o canal.");
        if (await _db.Channels.AnyAsync(c => c.Slug == slug, ct)) throw new ConflictException($"Já existe um canal com o identificador '{slug}'.");

        var now = _clock.UtcNow;
        var channel = new Channel
        {
            Name = name,
            Slug = slug,
            Description = request.Description.Optional(1500) ?? string.Empty,
            Language = request.Language.Optional(12) ?? "pt-BR",
            CategoryFocus = NormalizeCategoryFocus(request.CategoryFocus),
            VisualStylePrompt = request.VisualStylePrompt.Optional(1500) ?? new Channel().VisualStylePrompt,
            TargetDurationSeconds = (request.TargetDurationSeconds ?? 45).Between(10, 180, "duração alvo"),
            MinReliabilityScore = (request.MinReliabilityScore ?? 55).Between(0, 100, "confiabilidade mínima"),
            AutoPublish = request.AutoPublish ?? false,
            IsActive = request.IsActive ?? true,
            VoiceProvider = request.VoiceProvider.Optional(40),
            VoiceId = request.VoiceId.Optional(120),
            VoiceSpeed = Math.Clamp(request.VoiceSpeed ?? 1.0, 0.7, 1.3),
            MusicVolume = Math.Clamp(request.MusicVolume ?? 0.12, 0.0, 1.0),
            CreatedAt = now,
            UpdatedAt = now
        };
        _db.Channels.Add(channel);
        _db.SystemLogs.Add(new SystemLog { Timestamp = now, Level = "Information", Category = "Channels", Message = $"Canal criado: {channel.Name} ({channel.Slug})." });
        await _db.SaveChangesAsync(ct);
        return CreatedAtAction(nameof(Get), new { id = channel.Id }, new { channel = ToView(channel) });
    }

    [HttpPut("{id:guid}")]
    public async Task<IActionResult> Update(Guid id, [FromBody] ChannelRequest request, CancellationToken ct)
    {
        var channel = await _db.Channels.FirstOrDefaultAsync(c => c.Id == id, ct) ?? throw new NotFoundException("Canal não encontrado.");
        if (request.Name is not null)
        {
            var name = request.Name.Require("nome", 120);
            channel.Name = name;
            if (request.Slug is not null)
            {
                var slug = Slugify(request.Slug);
                if (slug.Length < 2) throw new ValidationException("Identificador (slug) inválido.");
                if (await _db.Channels.AnyAsync(c => c.Slug == slug && c.Id != id, ct)) throw new ConflictException($"Já existe um canal com o identificador '{slug}'.");
                channel.Slug = slug;
            }
        }
        if (request.Description is not null) channel.Description = request.Description.Optional(1500) ?? string.Empty;
        if (request.Language is not null) channel.Language = request.Language.Optional(12) ?? "pt-BR";
        if (request.CategoryFocus is not null) channel.CategoryFocus = NormalizeCategoryFocus(request.CategoryFocus);
        if (request.VisualStylePrompt is not null) channel.VisualStylePrompt = request.VisualStylePrompt.Require("estilo visual", 1500);
        if (request.TargetDurationSeconds is not null) channel.TargetDurationSeconds = request.TargetDurationSeconds.Value.Between(10, 180, "duração alvo");
        if (request.MinReliabilityScore is not null) channel.MinReliabilityScore = request.MinReliabilityScore.Value.Between(0, 100, "confiabilidade mínima");
        if (request.AutoPublish is not null) channel.AutoPublish = request.AutoPublish.Value;
        if (request.IsActive is not null) channel.IsActive = request.IsActive.Value;
        if (request.VoiceProvider is not null) channel.VoiceProvider = request.VoiceProvider.Optional(40);
        if (request.VoiceId is not null) channel.VoiceId = request.VoiceId.Optional(120);
        if (request.VoiceSpeed is not null) channel.VoiceSpeed = Math.Clamp(request.VoiceSpeed.Value, 0.7, 1.3);
        if (request.MusicVolume is not null) channel.MusicVolume = Math.Clamp(request.MusicVolume.Value, 0.0, 1.0);
        channel.UpdatedAt = _clock.UtcNow;

        _db.SystemLogs.Add(new SystemLog { Timestamp = channel.UpdatedAt, Level = "Information", Category = "Channels", Message = $"Canal atualizado: {channel.Name}." });
        await _db.SaveChangesAsync(ct);
        return Ok(new { channel = ToView(channel) });
    }

    [HttpDelete("{id:guid}")]
    public async Task<IActionResult> Delete(Guid id, CancellationToken ct)
    {
        var channel = await _db.Channels.FirstOrDefaultAsync(c => c.Id == id, ct) ?? throw new NotFoundException("Canal não encontrado.");
        if (await _db.Productions.AnyAsync(p => p.ChannelId == id, ct) || await _db.Videos.AnyAsync(v => v.ChannelId == id, ct))
            throw new ConflictException("Não é possível excluir um canal que já possui produções ou vídeos. Desative-o em vez de excluir.");
        var now = _clock.UtcNow;
        _db.Channels.Remove(channel);
        _db.SystemLogs.Add(new SystemLog { Timestamp = now, Level = "Warning", Category = "Channels", Message = $"Canal excluído: {channel.Name} ({channel.Slug})." });
        await _db.SaveChangesAsync(ct);
        return Ok(new { message = "Canal excluído." });
    }

    private static string[] SplitCategories(string focus) => focus.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    private static object ToView(Channel c) => new
    {
        c.Id, c.Name, c.Slug, c.Description, c.Language, c.CategoryFocus, categories = SplitCategories(c.CategoryFocus),
        c.VisualStylePrompt, c.TargetDurationSeconds, c.MinReliabilityScore, c.AutoPublish, c.IsActive,
        c.VoiceProvider, c.VoiceId, c.VoiceSpeed, c.MusicVolume, c.CreatedAt, c.UpdatedAt
    };

    public static object AccountView(PlatformAccount a) => new
    {
        a.Id, a.ChannelId, platform = a.Platform.ToString(), platformLabel = a.Platform.PtBr(),
        a.DisplayName, a.ExternalAccountId, status = a.Status.ToString(), a.TokenExpiresAt, a.Scopes,
        hasAccessToken = !string.IsNullOrWhiteSpace(a.AccessTokenEncrypted),
        hasRefreshToken = !string.IsNullOrWhiteSpace(a.RefreshTokenEncrypted),
        a.ConnectedAt, a.UpdatedAt, a.MetadataJson
    };
}
