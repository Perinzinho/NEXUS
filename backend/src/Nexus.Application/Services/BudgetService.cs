using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Nexus.Application.Abstractions;
using Nexus.Application.Common;
using Nexus.Domain;

namespace Nexus.Application.Services;

public sealed record BudgetStatus
{
    public decimal DailyLimitUsd { get; init; }
    public decimal MonthlyLimitUsd { get; init; }
    public decimal SpentTodayUsd { get; init; }
    public decimal SpentThisMonthUsd { get; init; }
    public int DailyProductionLimit { get; init; }
    public int ProductionsToday { get; init; }
    public bool Paused { get; init; }
    public bool PauseIsAuto { get; init; }
    public string PauseReason { get; init; } = string.Empty;
    public bool BudgetExceeded { get; init; }
    public bool CanStartRealProduction { get; init; }
    public string? BlockReason { get; init; }
    public int ConsecutiveFailures { get; init; }
    public int AutoPauseErrorThreshold { get; init; }
    public string? BudgetExceededBy { get; init; }
}

/// <summary>
/// Controle de custos e limites: orçamento diário/mensal, limite diário de produções,
/// pausa automática por orçamento ou falhas consecutivas e pausa manual.
/// Custos marcados como IsDemo (modo demonstração) não consomem orçamento real.
/// </summary>
public sealed class BudgetService
{
    private readonly INexusDbContext _db;
    private readonly SettingsService _settings;
    private readonly IClock _clock;

    public BudgetService(INexusDbContext db, SettingsService settings, IClock clock)
    {
        _db = db;
        _settings = settings;
        _clock = clock;
    }

    public async Task<BudgetStatus> GetStatusAsync(CancellationToken ct = default)
    {
        var now = _clock.UtcNow;
        var dayStart = new DateTime(now.Year, now.Month, now.Day, 0, 0, 0, DateTimeKind.Utc);
        var monthStart = new DateTime(now.Year, now.Month, 1, 0, 0, 0, DateTimeKind.Utc);

        var dailyLimit = await _settings.GetDecimalAsync(SettingKeys.DailyBudgetLimitUsd, ct);
        var monthlyLimit = await _settings.GetDecimalAsync(SettingKeys.MonthlyBudgetLimitUsd, ct);
        var dailyLimitProductions = await _settings.GetIntAsync(SettingKeys.MaxDailyProductions, ct);
        var errorThreshold = await _settings.GetIntAsync(SettingKeys.AutoPauseErrorThreshold, ct);

        var spentToday = await _db.Costs.AsNoTracking().Where(c => !c.IsDemo && c.CreatedAt >= dayStart).SumAsync(c => (decimal?)c.AmountUsd, ct) ?? 0m;
        var spentMonth = await _db.Costs.AsNoTracking().Where(c => !c.IsDemo && c.CreatedAt >= monthStart).SumAsync(c => (decimal?)c.AmountUsd, ct) ?? 0m;
        var productionsToday = await _db.Productions.AsNoTracking().CountAsync(p => !p.IsDemo && p.CreatedAt >= dayStart && p.Status != ProductionStatus.Cancelled, ct);

        var paused = await _settings.GetBoolAsync(SettingKeys.Paused, ct);
        var pauseIsAuto = await _settings.GetBoolAsync(SettingKeys.PauseIsAuto, ct);
        var pauseReason = await _settings.GetStringAsync(SettingKeys.PauseReason, ct) ?? string.Empty;
        var consecutiveFailures = await _settings.GetIntAsync(SettingKeys.ConsecutiveFailures, ct);

        string? exceededBy = null;
        if (dailyLimit > 0 && spentToday >= dailyLimit) exceededBy = "daily";
        else if (monthlyLimit > 0 && spentMonth >= monthlyLimit) exceededBy = "monthly";

        string? blockReason = null;
        if (paused && !pauseIsAuto) blockReason = string.IsNullOrWhiteSpace(pauseReason) ? "Automação pausada manualmente." : pauseReason;
        else if (paused && pauseIsAuto) blockReason = string.IsNullOrWhiteSpace(pauseReason) ? "Automação pausada automaticamente." : pauseReason;
        else if (exceededBy == "daily") blockReason = $"Orçamento diário atingido (US$ {spentToday:0.00} de US$ {dailyLimit:0.00}).";
        else if (exceededBy == "monthly") blockReason = $"Orçamento mensal atingido (US$ {spentMonth:0.00} de US$ {monthlyLimit:0.00}).";
        else if (dailyLimitProductions > 0 && productionsToday >= dailyLimitProductions) blockReason = $"Limite diário de produções atingido ({productionsToday}/{dailyLimitProductions}).";

        return new BudgetStatus
        {
            DailyLimitUsd = dailyLimit,
            MonthlyLimitUsd = monthlyLimit,
            SpentTodayUsd = spentToday,
            SpentThisMonthUsd = spentMonth,
            DailyProductionLimit = dailyLimitProductions,
            ProductionsToday = productionsToday,
            Paused = paused,
            PauseIsAuto = pauseIsAuto,
            PauseReason = pauseReason,
            BudgetExceeded = exceededBy is not null,
            BudgetExceededBy = exceededBy,
            CanStartRealProduction = blockReason is null,
            BlockReason = blockReason,
            ConsecutiveFailures = consecutiveFailures,
            AutoPauseErrorThreshold = errorThreshold
        };
    }

    /// <summary>Garante que uma produção real pode ser iniciada; lança BudgetExceededException com o motivo.</summary>
    public async Task EnsureCanStartRealProductionAsync(CancellationToken ct = default)
    {
        await EvaluateAutoPausesAsync(ct);
        var status = await GetStatusAsync(ct);
        if (!status.CanStartRealProduction)
            throw new BudgetExceededException(status.BlockReason ?? "Produção bloqueada pelas políticas de custo/limite.");
    }

    /// <summary>Avalia orçamentos e falhas consecutivas: aciona ou libera a pausa automática conforme o caso.</summary>
    public async Task EvaluateAutoPausesAsync(CancellationToken ct = default)
    {
        var status = await GetStatusAsync(ct);
        if (status.Paused && !status.PauseIsAuto) return; // pausa manual nunca é alterada automaticamente

        if (status.BudgetExceeded)
        {
            var reason = status.BudgetExceededBy == "daily"
                ? $"Orçamento diário atingido (US$ {status.SpentTodayUsd:0.00} de US$ {status.DailyLimitUsd:0.00})."
                : $"Orçamento mensal atingido (US$ {status.SpentThisMonthUsd:0.00} de US$ {status.MonthlyLimitUsd:0.00}).";
            if (!status.Paused || !string.Equals(status.PauseReason, reason, StringComparison.Ordinal))
                await ApplyAutoPauseAsync(reason, ct);
            return;
        }

        if (status.Paused && status.PauseIsAuto)
        {
            // A pausa automática só é liberada se não houver orçamento estourado nem falhas acima do limite.
            if (status.ConsecutiveFailures < status.AutoPauseErrorThreshold)
                await ClearPauseAsync(ct);
        }
    }

    public async Task PauseManuallyAsync(string reason, CancellationToken ct = default)
    {
        await _settings.SetAsync(SettingKeys.Paused, "true", ct);
        await _settings.SetAsync(SettingKeys.PauseIsAuto, "false", ct);
        await _settings.SetAsync(SettingKeys.PauseReason, string.IsNullOrWhiteSpace(reason) ? "Pausa manual solicitada pelo administrador." : reason, ct);
    }

    public async Task ResumeAsync(CancellationToken ct = default)
    {
        await ClearPauseAsync(ct);
        await _settings.SetAsync(SettingKeys.ConsecutiveFailures, "0", ct);
    }

    private async Task ApplyAutoPauseAsync(string reason, CancellationToken ct)
    {
        await _settings.SetAsync(SettingKeys.Paused, "true", ct);
        await _settings.SetAsync(SettingKeys.PauseIsAuto, "true", ct);
        await _settings.SetAsync(SettingKeys.PauseReason, reason, ct);
        _db.SystemLogs.Add(new Domain.Entities.SystemLog
        {
            Timestamp = _clock.UtcNow,
            Level = "Warning",
            Category = "Budget",
            Message = $"Automação pausada automaticamente: {reason}"
        });
        await _db.SaveChangesAsync(ct);
    }

    private async Task ClearPauseAsync(CancellationToken ct)
    {
        await _settings.SetAsync(SettingKeys.Paused, "false", ct);
        await _settings.SetAsync(SettingKeys.PauseIsAuto, "false", ct);
        await _settings.SetAsync(SettingKeys.PauseReason, "", ct);
    }

    public async Task RegisterConsecutiveFailureAsync(CancellationToken ct = default)
    {
        var current = await _settings.GetIntAsync(SettingKeys.ConsecutiveFailures, ct);
        var threshold = await _settings.GetIntAsync(SettingKeys.AutoPauseErrorThreshold, ct);
        var next = current + 1;
        await _settings.SetAsync(SettingKeys.ConsecutiveFailures, next.ToString(CultureInfo.InvariantCulture), ct);
        if (threshold > 0 && next >= threshold)
            await ApplyAutoPauseAsync($"{next} falhas consecutivas de produção (limite: {threshold}).", ct);
    }

    public async Task ResetConsecutiveFailuresAsync(CancellationToken ct = default)
    {
        var current = await _settings.GetIntAsync(SettingKeys.ConsecutiveFailures, ct);
        if (current != 0) await _settings.SetAsync(SettingKeys.ConsecutiveFailures, "0", ct);
    }
}
