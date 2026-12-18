using System.Globalization;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Nexus.Api.Contracts;
using Nexus.Api.Support;
using Nexus.Application.Abstractions;
using Nexus.Application.Common;
using Nexus.Application.Services;
using Nexus.Domain;
using Nexus.Domain.Entities;
using Nexus.Infrastructure.Workers;

namespace Nexus.Api.Controllers;

[ApiController]
[Route("api/schedules")]
[Authorize]
public sealed class SchedulesController : ControllerBase
{
    private static readonly string[] CommonTimeZones =
    [
        "America/Sao_Paulo", "America/Manaus", "America/Belem", "America/Fortaleza", "America/Recife",
        "America/Maceio", "America/Bahia", "America/Cuiaba", "America/Campo_Grande", "America/Porto_Velho", "America/Rio_Branco", "UTC"
    ];

    private readonly INexusDbContext _db;
    private readonly IClock _clock;
    private readonly SettingsService _settings;
    private readonly BudgetService _budget;

    public SchedulesController(INexusDbContext db, IClock clock, SettingsService settings, BudgetService budget)
    {
        _db = db;
        _clock = clock;
        _settings = settings;
        _budget = budget;
    }

    [HttpGet("options")]
    public IActionResult Options() => Ok(new
    {
        timeZones = CommonTimeZones,
        recurrences = Enum.GetNames<ScheduleRecurrence>().Select(n => new { value = n, label = n switch { "Once" => "Uma vez", "Daily" => "Diariamente", "Weekly" => "Semanalmente", _ => n } }),
        kinds = new[] { new { value = "Production", label = "Produção de vídeo" } },
        weekDays = new[] { "Domingo", "Segunda-feira", "Terça-feira", "Quarta-feira", "Quinta-feira", "Sexta-feira", "Sábado" }
    });

    [HttpGet]
    public async Task<IActionResult> List([FromQuery] Guid? channelId, [FromQuery] bool? isDemo, CancellationToken ct)
    {
        var query = _db.Schedules.AsNoTracking().Include(s => s.Channel).AsQueryable();
        if (channelId is not null) query = query.Where(s => s.ChannelId == channelId);
        if (isDemo is not null) query = query.Where(s => s.IsDemo == isDemo);
        var schedules = await query.ToListAsync(ct);
        var productionIds = schedules.Where(s => s.ProductionId != null).Select(s => s.ProductionId!.Value).ToList();
        var referenceById = await _db.Productions.AsNoTracking().Where(p => productionIds.Contains(p.Id)).ToDictionaryAsync(p => p.Id, p => p.ReferenceCode, ct);
        var items = schedules.OrderBy(s => !s.IsActive).ThenBy(s => s.NextRunAt ?? DateTime.MaxValue).Select(s => new
        {
            s.Id, kind = s.Kind.ToString(), s.ChannelId, channelName = s.Channel?.Name, s.ProductionId,
            productionRef = s.ProductionId is Guid pid && referenceById.TryGetValue(pid, out var r) ? r : null,
            s.PublicationId, s.Name, recurrence = s.Recurrence.ToString(), recurrenceLabel = RecurrenceLabel(s.Recurrence),
            s.TimeOfDayMinutes, timeOfDay = $"{s.TimeOfDayMinutes / 60:00}:{s.TimeOfDayMinutes % 60:00}", s.DayOfWeek,
            s.TimeZone, s.IsDemo, s.IsActive, s.NextRunAt, s.LastRunAt, s.CreatedAt, s.UpdatedAt
        });
        return Ok(new { items });
    }

    [HttpPost]
    public async Task<IActionResult> Create([FromBody] ScheduleRequest request, CancellationToken ct)
    {
        var now = _clock.UtcNow;
        var kind = request.Kind ?? ScheduleKind.Production;
        if (kind != ScheduleKind.Production)
            throw new ValidationException("Agendamentos recorrentes são apenas de produção. Para agendar uma publicação, use a ação 'Agendar' em uma publicação pendente na Fila de vídeos.");
        if (request.ChannelId is not Guid channelId) throw new ValidationException("Informe o canal.");
        if (!await _db.Channels.AnyAsync(c => c.Id == channelId, ct)) throw new ValidationException("Canal informado não existe.");

        var schedule = new Schedule
        {
            Kind = kind,
            ChannelId = channelId,
            Name = request.Name.Require("nome", 200),
            Recurrence = request.Recurrence ?? ScheduleRecurrence.Daily,
            TimeOfDayMinutes = (request.TimeOfDayMinutes ?? 540).Between(0, 1439, "horário"),
            DayOfWeek = request.DayOfWeek,
            TimeZone = ValidateTimeZone(request.TimeZone),
            IsDemo = request.IsDemo ?? false,
            IsActive = request.IsActive ?? true,
            CreatedAt = now,
            UpdatedAt = now
        };
        ValidateSchedule(schedule);
        schedule.NextRunAt = schedule.IsActive ? ScheduleCalculator.NextOccurrence(schedule, now) : null;
        if (schedule.IsActive && schedule.NextRunAt is null && schedule.Recurrence == ScheduleRecurrence.Once)
            throw new ValidationException("Para agendamento único, escolha um horário que ainda não tenha passado hoje.");

        _db.Schedules.Add(schedule);
        _db.SystemLogs.Add(new SystemLog { Timestamp = now, Level = "Information", Category = "Scheduler", Message = $"Agenda \"{schedule.Name}\" criada ({RecurrenceLabel(schedule.Recurrence)}, {schedule.TimeOfDayMinutes / 60:00}:{schedule.TimeOfDayMinutes % 60:00}, {schedule.TimeZone}, {(schedule.IsDemo ? "DEMO" : "real")}){(schedule.IsActive && schedule.NextRunAt is not null ? $", próxima execução {schedule.NextRunAt:yyyy-MM-dd HH:mm} UTC" : ", inativa")}." });
        await _db.SaveChangesAsync(ct);
        return CreatedAtAction(nameof(List), new { }, new { schedule = ToView(schedule) });
    }

    [HttpPut("{id:guid}")]
    public async Task<IActionResult> Update(Guid id, [FromBody] ScheduleRequest request, CancellationToken ct)
    {
        var schedule = await _db.Schedules.FirstOrDefaultAsync(s => s.Id == id, ct) ?? throw new NotFoundException("Agenda não encontrada.");
        var now = _clock.UtcNow;
        if (request.Name is not null) schedule.Name = request.Name.Require("nome", 200);
        if (request.ChannelId is not null)
        {
            if (!await _db.Channels.AnyAsync(c => c.Id == request.ChannelId.Value, ct)) throw new ValidationException("Canal informado não existe.");
            schedule.ChannelId = request.ChannelId.Value;
        }
        if (request.Recurrence is not null) schedule.Recurrence = request.Recurrence.Value;
        if (request.TimeOfDayMinutes is not null) schedule.TimeOfDayMinutes = request.TimeOfDayMinutes.Value.Between(0, 1439, "horário");
        if (request.DayOfWeek is not null) schedule.DayOfWeek = request.DayOfWeek;
        if (request.TimeZone is not null) schedule.TimeZone = ValidateTimeZone(request.TimeZone);
        if (request.IsDemo is not null) schedule.IsDemo = request.IsDemo.Value;
        if (request.IsActive is not null) schedule.IsActive = request.IsActive.Value;
        ValidateSchedule(schedule);
        schedule.NextRunAt = schedule.IsActive ? ScheduleCalculator.NextOccurrence(schedule, now) : null;
        if (schedule.IsActive && schedule.NextRunAt is null && schedule.Recurrence == ScheduleRecurrence.Once)
            throw new ValidationException("Para agendamento único, escolha um horário que ainda não tenha passado hoje.");
        schedule.UpdatedAt = now;
        await _db.SaveChangesAsync(ct);
        return Ok(new { schedule = ToView(schedule) });
    }

    [HttpPost("{id:guid}/toggle")]
    public async Task<IActionResult> Toggle(Guid id, CancellationToken ct)
    {
        var schedule = await _db.Schedules.FirstOrDefaultAsync(s => s.Id == id, ct) ?? throw new NotFoundException("Agenda não encontrada.");
        var now = _clock.UtcNow;
        if (!schedule.IsActive)
        {
            schedule.IsActive = true;
            schedule.NextRunAt = ScheduleCalculator.NextOccurrence(schedule, now);
            if (schedule.NextRunAt is null && schedule.Recurrence == ScheduleRecurrence.Once)
            {
                schedule.IsActive = false;
                throw new ValidationException("Este agendamento único já passou do horário de hoje. Edite o horário antes de ativar.");
            }
        }
        else
        {
            schedule.IsActive = false;
            schedule.NextRunAt = null;
        }
        schedule.UpdatedAt = now;
        _db.SystemLogs.Add(new SystemLog { Timestamp = now, Level = "Information", Category = "Scheduler", Message = $"Agenda \"{schedule.Name}\" {(schedule.IsActive ? "ativada" : "desativada")} pelo operador." });
        await _db.SaveChangesAsync(ct);
        return Ok(new { schedule = ToView(schedule) });
    }

    [HttpPost("{id:guid}/run-now")]
    public async Task<IActionResult> RunNow(Guid id, CancellationToken ct)
    {
        var schedule = await _db.Schedules.Include(s => s.Channel).FirstOrDefaultAsync(s => s.Id == id, ct) ?? throw new NotFoundException("Agenda não encontrada.");
        var channel = schedule.Channel ?? throw new NotFoundException("Canal da agenda não encontrado.");
        if (!channel.IsActive) throw new ConflictException("O canal desta agenda está inativo.");
        if (await _settings.GetBoolAsync(SettingKeys.Paused, ct)) throw new ConflictException("A automação está pausada. Retome-a antes de executar a agenda.");
        if (!schedule.IsDemo) await _budget.EnsureCanStartRealProductionAsync(ct);
        else if (!await _settings.GetBoolAsync(SettingKeys.DemoModeEnabled, ct)) throw new ConflictException("O modo demonstração está desativado nas configurações.");

        var now = _clock.UtcNow;
        string reference;
        do { reference = $"PRD-{now:yyyyMMdd}-{Guid.NewGuid().ToString("N")[..4].ToUpperInvariant()}"; }
        while (await _db.Productions.AnyAsync(p => p.ReferenceCode == reference, ct));
        var production = new Production
        {
            ReferenceCode = reference,
            ChannelId = channel.Id,
            IsDemo = schedule.IsDemo,
            IdempotencyKey = $"schedule:{schedule.Id:N}:manual:{now:yyyyMMddHHmmss}",
            MaxRetries = Math.Clamp(await _settings.GetIntAsync(SettingKeys.DefaultMaxRetries, ct), 0, 10),
            Status = ProductionStatus.Pending,
            ScheduledAt = now,
            CreatedAt = now,
            UpdatedAt = now
        };
        _db.Productions.Add(production);
        _db.SystemLogs.Add(new SystemLog { Timestamp = now, Level = "Information", Category = "Scheduler", Message = $"[{production.ReferenceCode}] Agenda \"{schedule.Name}\" executada manualmente pelo operador{(schedule.IsDemo ? " (DEMO)" : string.Empty)}.", ProductionId = production.Id, CorrelationId = production.ReferenceCode });
        await _db.SaveChangesAsync(ct);
        return Ok(new { message = "Produção criada a partir da agenda e enfileirada.", production = new { production.Id, production.ReferenceCode, status = "Pending", statusLabel = "Na fila", production.IsDemo } });
    }

    [HttpDelete("{id:guid}")]
    public async Task<IActionResult> Delete(Guid id, CancellationToken ct)
    {
        var schedule = await _db.Schedules.FirstOrDefaultAsync(s => s.Id == id, ct) ?? throw new NotFoundException("Agenda não encontrada.");
        _db.Schedules.Remove(schedule);
        _db.SystemLogs.Add(new SystemLog { Timestamp = _clock.UtcNow, Level = "Information", Category = "Scheduler", Message = $"Agenda \"{schedule.Name}\" excluída pelo operador." });
        await _db.SaveChangesAsync(ct);
        return Ok(new { message = "Agenda excluída." });
    }

    [HttpGet("calendar")]
    public async Task<IActionResult> Calendar([FromQuery] DateTime? start, [FromQuery] DateTime? end, [FromQuery] Guid? channelId, CancellationToken ct)
    {
        var now = _clock.UtcNow;
        var from = start is null ? now.Date : DateTime.SpecifyKind(start.Value.ToUniversalTime(), DateTimeKind.Utc);
        var to = end is null ? from.AddDays(14) : DateTime.SpecifyKind(end.Value.ToUniversalTime(), DateTimeKind.Utc);
        if (to <= from) throw new ValidationException("A data final deve ser posterior à inicial.");
        if ((to - from).TotalDays > 120) throw new ValidationException("O período máximo do calendário é de 120 dias.");

        var events = new List<CalendarEvent>();

        var schedules = await _db.Schedules.AsNoTracking().Include(s => s.Channel)
            .Where(s => s.IsActive && s.NextRunAt != null && s.NextRunAt >= from && s.NextRunAt <= to && (channelId == null || s.ChannelId == channelId))
            .ToListAsync(ct);
        foreach (var s in schedules)
            events.Add(new CalendarEvent("schedule", s.NextRunAt!.Value, $"Agenda: {s.Name}", s.IsDemo, s.Channel?.Name, null, s.Id, null, "Agendada", ProductionStatus.Pending.ToString(), null, RecurrenceLabel(s.Recurrence)));

        var scheduledProductions = await _db.Productions.AsNoTracking().Include(p => p.Channel).Include(p => p.Topic)
            .Where(p => p.ScheduledAt != null && p.ScheduledAt >= from && p.ScheduledAt <= to && (channelId == null || p.ChannelId == channelId))
            .ToListAsync(ct);
        var videoByProduction = await _db.Videos.AsNoTracking().Where(v => scheduledProductions.Select(p => p.Id).Contains(v.ProductionId))
            .Select(v => new { v.Id, v.ProductionId }).ToListAsync(ct);
        foreach (var p in scheduledProductions)
            events.Add(new CalendarEvent("productionScheduled", p.ScheduledAt!.Value, p.Topic?.Title ?? p.TopicHint ?? $"Produção {p.ReferenceCode}", p.IsDemo, p.Channel?.Name, p.Id, null, videoByProduction.FirstOrDefault(v => v.ProductionId == p.Id)?.Id, p.Status.ToString(), p.Status.PtBr(), null, p.ReferenceCode));

        var completedProductions = await _db.Productions.AsNoTracking().Include(p => p.Channel).Include(p => p.Topic)
            .Where(p => p.Status == ProductionStatus.Published && p.CompletedAt != null && p.CompletedAt >= from && p.CompletedAt <= to && (channelId == null || p.ChannelId == channelId))
            .ToListAsync(ct);
        var completedIds = completedProductions.Select(p => p.Id).ToList();
        var completedVideos = await _db.Videos.AsNoTracking().Where(v => completedIds.Contains(v.ProductionId)).Select(v => new { v.Id, v.ProductionId }).ToListAsync(ct);
        foreach (var p in completedProductions)
            events.Add(new CalendarEvent("productionPublished", p.CompletedAt!.Value, p.Topic?.Title ?? p.TopicHint ?? $"Produção {p.ReferenceCode}", p.IsDemo, p.Channel?.Name, p.Id, null, completedVideos.FirstOrDefault(v => v.ProductionId == p.Id)?.Id, "Published", "Publicado", null, p.ReferenceCode));

        var publications = await _db.Publications.AsNoTracking().Include(p => p.Channel).Include(p => p.Video)
            .Where(p => (channelId == null || p.ChannelId == channelId) &&
                ((p.ScheduledAt != null && p.ScheduledAt >= from && p.ScheduledAt <= to && (p.Status == PublicationStatus.Scheduled || p.Status == PublicationStatus.Pending)) ||
                 (p.PublishedAt != null && p.PublishedAt >= from && p.PublishedAt <= to && p.Status == PublicationStatus.Published)))
            .ToListAsync(ct);
        foreach (var p in publications)
        {
            var isFuture = p.ScheduledAt != null && p.PublishedAt is null;
            var at = isFuture ? p.ScheduledAt!.Value : p.PublishedAt!.Value;
            events.Add(new CalendarEvent(
                isFuture ? "publicationScheduled" : "publicationPublished", at, p.Title, p.IsDemo, p.Channel?.Name, p.Video?.ProductionId, p.VideoId, p.Id,
                p.Status.ToString(), ProductionsController.PublicationStatusLabel(p.Status), p.Platform.PtBr(), p.ExternalUrl));
        }

        return Ok(new
        {
            from, to, now,
            events = events.OrderBy(e => e.At).ToList()
        });
    }

    private static string ValidateTimeZone(string? raw)
    {
        var tz = string.IsNullOrWhiteSpace(raw) ? "America/Sao_Paulo" : raw.Trim();
        try { _ = TimeZoneInfo.FindSystemTimeZoneById(tz); }
        catch { throw new ValidationException($"Fuso horário inválido: '{tz}'. Use um identificador IANA, como America/Sao_Paulo."); }
        return tz;
    }

    private static void ValidateSchedule(Schedule schedule)
    {
        if (schedule.Recurrence == ScheduleRecurrence.Weekly && (schedule.DayOfWeek is null || schedule.DayOfWeek < 0 || schedule.DayOfWeek > 6))
            throw new ValidationException("Para recorrência semanal, informe o dia da semana (0 = domingo até 6 = sábado).");
        if (schedule.Recurrence != ScheduleRecurrence.Weekly) schedule.DayOfWeek = null;
        if (schedule.Kind != ScheduleKind.Production)
            throw new ValidationException("Somente agendamentos de produção são suportados.");
    }

    private static string RecurrenceLabel(ScheduleRecurrence recurrence) => recurrence switch
    {
        ScheduleRecurrence.Once => "Uma vez",
        ScheduleRecurrence.Daily => "Diariamente",
        ScheduleRecurrence.Weekly => "Semanalmente",
        _ => recurrence.ToString()
    };

    private static object ToView(Schedule s) => new
    {
        s.Id, kind = s.Kind.ToString(), s.ChannelId, s.ProductionId, s.PublicationId, s.Name, recurrence = s.Recurrence.ToString(), recurrenceLabel = RecurrenceLabel(s.Recurrence),
        s.TimeOfDayMinutes, timeOfDay = $"{s.TimeOfDayMinutes / 60:00}:{s.TimeOfDayMinutes % 60:00}", s.DayOfWeek, s.TimeZone, s.IsDemo, s.IsActive, s.NextRunAt, s.LastRunAt, s.CreatedAt, s.UpdatedAt
    };

    public sealed record CalendarEvent(
        string Type, DateTime At, string Title, bool IsDemo, string? ChannelName, Guid? ProductionId, Guid? VideoId, Guid? EntityId,
        string Status, string StatusLabel, string? PlatformLabel, string? Reference);
}
