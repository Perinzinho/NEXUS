using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Nexus.Application.Abstractions;
using Nexus.Application.Common;
using Nexus.Domain;
using Nexus.Domain.Entities;

namespace Nexus.Application.Services;

/// <summary>
/// Serviço de agendamento de publicações: com base na frequência configurada por canal
/// (1-3 vídeos por dia) e nos horários preferenciais (fuso America/Sao_Paulo),
/// cria registros de publicação com status Scheduled para que o worker os processe no momento certo.
/// </summary>
public sealed class PublicationSchedulingService
{
    private readonly INexusDbContext _db;
    private readonly IClock _clock;
    private readonly ILogger<PublicationSchedulingService> _logger;

    public PublicationSchedulingService(INexusDbContext db, IClock clock, ILogger<PublicationSchedulingService> logger)
    {
        _db = db;
        _clock = clock;
        _logger = logger;
    }

    /// <summary>Obtém ou cria as configurações de agendamento para um canal.</summary>
    public async Task<PublicationScheduleSettings> GetOrCreateSettingsAsync(Guid channelId, CancellationToken ct)
    {
        var settings = await _db.PublicationScheduleSettings
            .FirstOrDefaultAsync(s => s.ChannelId == channelId, ct);
        if (settings is null)
        {
            settings = new PublicationScheduleSettings
            {
                ChannelId = channelId,
                VideosPerDay = 1,
                PreferredHoursJson = "09:00",
                AutoPublishEnabled = false,
                CreatedAt = _clock.UtcNow,
                UpdatedAt = _clock.UtcNow
            };
            _db.PublicationScheduleSettings.Add(settings);
            await _db.SaveChangesAsync(ct);
        }
        return settings;
    }

    /// <summary>Atualiza as configurações de agendamento de um canal.</summary>
    public async Task UpdateSettingsAsync(Guid channelId, int videosPerDay, string preferredHoursJson, bool autoPublishEnabled, CancellationToken ct)
    {
        if (videosPerDay < 1 || videosPerDay > 3)
            throw new ValidationException("Vídeos por dia deve estar entre 1 e 3.");

        var settings = await GetOrCreateSettingsAsync(channelId, ct);
        settings.VideosPerDay = videosPerDay;
        settings.PreferredHoursJson = preferredHoursJson;
        settings.AutoPublishEnabled = autoPublishEnabled;
        settings.UpdatedAt = _clock.UtcNow;
        await _db.SaveChangesAsync(ct);
    }

    /// <summary>Calcula os próximos horários de publicação para hoje e amanhã com base nas configurações.</summary>
    public async Task<List<DateTime>> ComputeNextSlotsAsync(Guid channelId, int count, CancellationToken ct)
    {
        var settings = await GetOrCreateSettingsAsync(channelId, ct);
        var tz = settings.TimeZone;
        var nowUtc = _clock.UtcNow;
        var nowInTz = TimeZoneInfo.ConvertTimeFromUtc(nowUtc, tz);

        var preferredHours = ParsePreferredHours(settings.PreferredHoursJson);
        if (preferredHours.Count == 0) preferredHours = [9];

        var slots = new List<DateTime>();
        var date = nowInTz.Date;
        var videosRemaining = settings.VideosPerDay;

        // Se já passaram todos os horários de hoje, começa amanhã.
        var todaySlots = preferredHours
            .Select(h => new DateTime(date.Year, date.Month, date.Day, h, 0, 0, DateTimeKind.Unspecified))
            .Where(s => TimeZoneInfo.ConvertTimeToUtc(s, tz) > nowUtc)
            .OrderBy(s => s)
            .ToList();

        foreach (var slot in todaySlots)
        {
            if (slots.Count >= count) break;
            slots.Add(TimeZoneInfo.ConvertTimeToUtc(slot, tz));
        }

        // Preenche com dias seguintes se necessário.
        var dayOffset = 1;
        while (slots.Count < count)
        {
            var nextDay = date.AddDays(dayOffset);
            foreach (var h in preferredHours)
            {
                if (slots.Count >= count) break;
                var slot = new DateTime(nextDay.Year, nextDay.Month, nextDay.Day, h, 0, 0, DateTimeKind.Unspecified);
                slots.Add(TimeZoneInfo.ConvertTimeToUtc(slot, tz));
            }
            dayOffset++;
        }

        return slots;
    }

    /// <summary>Cria publicações agendadas para vídeos aprovados que ainda não têm publicação para o canal.</summary>
    public async Task SchedulePendingVideosAsync(Guid channelId, CancellationToken ct)
    {
        var settings = await GetOrCreateSettingsAsync(channelId, ct);
        if (!settings.AutoPublishEnabled) return;

        var now = _clock.UtcNow;

        // Vídeos aprovados no QC sem publicação agendada ou publicada.
        var videos = await _db.Videos
            .Include(v => v.Publications)
            .Where(v => v.ChannelId == channelId
                && v.QualityStatus == VideoQualityStatus.Passed
                && !v.Publications.Any(p => p.Status == PublicationStatus.Published))
            .OrderBy(v => v.CreatedAt)
            .ToListAsync(ct);

        if (videos.Count == 0) return;

        // Quantos slots precisamos preencher para este canal hoje/próximos dias.
        var existingScheduled = await _db.Publications
            .Where(p => p.ChannelId == channelId && p.Status == PublicationStatus.Scheduled)
            .CountAsync(ct);

        var needed = Math.Max(0, settings.VideosPerDay - existingScheduled);
        var slots = await ComputeNextSlotsAsync(channelId, needed, ct);

        var accounts = await _db.PlatformAccounts
            .Where(a => a.ChannelId == channelId && a.Status == AccountStatus.Connected)
            .ToListAsync(ct);

        if (accounts.Count == 0)
        {
            _logger.LogWarning("Canal {ChannelId} tem agendamento automático ativado mas nenhuma conta conectada.", channelId);
            return;
        }

        var scheduleIndex = 0;
        var accountIndex = 0;
        foreach (var video in videos)
        {
            if (scheduleIndex >= slots.Count) break;

            var account = accounts[accountIndex % accounts.Count];
            accountIndex++;

            var key = PublishingService.BuildIdempotencyKey(video.Id, account.Platform, account.Id);
            var existing = await _db.Publications.FirstOrDefaultAsync(p => p.IdempotencyKey == key, ct);
            if (existing is not null) continue;

            var publication = new Publication
            {
                VideoId = video.Id,
                ChannelId = channelId,
                PlatformAccountId = account.Id,
                Platform = account.Platform,
                Status = PublicationStatus.Scheduled,
                Title = video.Title,
                Description = video.Description,
                ScheduledAt = slots[scheduleIndex],
                IdempotencyKey = key,
                IsDemo = video.IsDemo,
                CreatedAt = now,
                UpdatedAt = now
            };
            _db.Publications.Add(publication);
            scheduleIndex++;
        }

        if (scheduleIndex > 0)
        {
            await _db.SaveChangesAsync(ct);
            _logger.LogInformation("Agendadas {Count} publicações para o canal {ChannelId}.", scheduleIndex, channelId);
        }
    }

    private static List<int> ParsePreferredHours(string json)
    {
        var result = new List<int>();
        try
        {
            foreach (var part in json.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                if (int.TryParse(part.Trim().Split(':')[0], out var h) && h >= 0 && h <= 23)
                    result.Add(h);
            }
        }
        catch { /* ignora parsing inválido */ }
        return result;
    }
}
