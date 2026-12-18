using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Nexus.Application.Abstractions;
using Nexus.Domain.Entities;

namespace Nexus.Application.Services;

public static class SettingKeys
{
    public const string DailyBudgetLimitUsd = "budget.dailyLimitUsd";
    public const string MonthlyBudgetLimitUsd = "budget.monthlyLimitUsd";
    public const string MaxDailyProductions = "production.maxDaily";
    public const string DefaultMaxRetries = "production.maxRetries";
    public const string MaxQcRemediations = "production.maxQcRemediations";
    public const string MinReliabilityScore = "production.minReliabilityScore";
    public const string AutoPauseErrorThreshold = "errors.autoPauseThreshold";
    public const string ConsecutiveFailures = "errors.consecutiveFailures";
    public const string Paused = "system.paused";
    public const string PauseIsAuto = "system.pauseIsAuto";
    public const string PauseReason = "system.pauseReason";
    public const string AnalyticsLookbackDays = "analytics.lookbackDays";
    public const string QualityMinDurationSeconds = "quality.minDurationSeconds";
    public const string QualityMaxDurationSeconds = "quality.maxDurationSeconds";
    public const string QualityDuplicateSimilarity = "quality.duplicateSimilarityThreshold";
    public const string DemoModeEnabled = "demo.enabled";
}

public static class SettingDefaults
{
    public static readonly IReadOnlyDictionary<string, (string Value, string Description)> All = new Dictionary<string, (string, string)>
    {
        [SettingKeys.DailyBudgetLimitUsd] = ("5", "Limite diário de gastos com APIs externas (USD)."),
        [SettingKeys.MonthlyBudgetLimitUsd] = ("60", "Limite mensal de gastos com APIs externas (USD)."),
        [SettingKeys.MaxDailyProductions] = ("3", "Limite diário de produções reais (não conta o modo demonstração)."),
        [SettingKeys.DefaultMaxRetries] = ("2", "Tentativas automáticas por produção em caso de falha."),
        [SettingKeys.MaxQcRemediations] = ("2", "Correções automáticas permitidas após reprovação no controle de qualidade."),
        [SettingKeys.MinReliabilityScore] = ("55", "Confiabilidade mínima padrão (0-100) para aprovar uma pauta automaticamente."),
        [SettingKeys.AutoPauseErrorThreshold] = ("3", "Falhas consecutivas de produção para pausar a automação automaticamente."),
        [SettingKeys.ConsecutiveFailures] = ("0", "Contador interno de falhas consecutivas."),
        [SettingKeys.Paused] = ("false", "Pausa administrativa da automação (produção/publicação)."),
        [SettingKeys.PauseIsAuto] = ("false", "Indica se a pausa foi acionada automaticamente (orçamento/erros)."),
        [SettingKeys.PauseReason] = ("", "Motivo da pausa atual."),
        [SettingKeys.AnalyticsLookbackDays] = ("30", "Janela de coleta de métricas para publicações recentes."),
        [SettingKeys.QualityMinDurationSeconds] = ("10", "Duração mínima aceitável do vídeo (segundos)."),
        [SettingKeys.QualityMaxDurationSeconds] = ("180", "Duração máxima aceitável do vídeo (segundos)."),
        [SettingKeys.QualityDuplicateSimilarity] = ("0.62", "Similaridade mínima (Jaccard) para considerar conteúdo duplicado."),
        [SettingKeys.DemoModeEnabled] = ("true", "Permite executar produções em modo demonstração (simulado, sem custo)."),
    };
}

public sealed class SettingsService
{
    private readonly INexusDbContext _db;
    private readonly IClock _clock;

    public SettingsService(INexusDbContext db, IClock clock)
    {
        _db = db;
        _clock = clock;
    }

    public async Task<string?> GetStringAsync(string key, CancellationToken ct = default)
    {
        var setting = await _db.AppSettings.AsNoTracking().FirstOrDefaultAsync(s => s.Key == key, ct);
        return setting?.Value;
    }

    public async Task<bool> GetBoolAsync(string key, CancellationToken ct = default)
    {
        var raw = await GetStringAsync(key, ct);
        if (string.IsNullOrWhiteSpace(raw)) raw = SettingDefaults.All.TryGetValue(key, out var d) ? d.Value : "false";
        return bool.TryParse(raw, out var value) && value;
    }

    public async Task<int> GetIntAsync(string key, CancellationToken ct = default)
    {
        var raw = await GetStringAsync(key, ct);
        if (string.IsNullOrWhiteSpace(raw)) raw = SettingDefaults.All.TryGetValue(key, out var d) ? d.Value : "0";
        return int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) ? value : 0;
    }

    public async Task<decimal> GetDecimalAsync(string key, CancellationToken ct = default)
    {
        var raw = await GetStringAsync(key, ct);
        if (string.IsNullOrWhiteSpace(raw)) raw = SettingDefaults.All.TryGetValue(key, out var d) ? d.Value : "0";
        return decimal.TryParse(raw, NumberStyles.Number, CultureInfo.InvariantCulture, out var value) ? value : 0m;
    }

    public async Task<double> GetDoubleAsync(string key, CancellationToken ct = default)
    {
        var raw = await GetStringAsync(key, ct);
        if (string.IsNullOrWhiteSpace(raw)) raw = SettingDefaults.All.TryGetValue(key, out var d) ? d.Value : "0";
        return double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) ? value : 0d;
    }

    public async Task SetAsync(string key, string value, CancellationToken ct = default)
    {
        var setting = await _db.AppSettings.FirstOrDefaultAsync(s => s.Key == key, ct);
        if (setting is null)
        {
            setting = new AppSetting { Key = key, Value = value, UpdatedAt = _clock.UtcNow };
            if (SettingDefaults.All.TryGetValue(key, out var def)) setting.Description = def.Description;
            _db.AppSettings.Add(setting);
        }
        else
        {
            setting.Value = value;
            setting.UpdatedAt = _clock.UtcNow;
        }
        await _db.SaveChangesAsync(ct);
    }

    public async Task<Dictionary<string, string>> GetAllAsync(CancellationToken ct = default)
    {
        var stored = await _db.AppSettings.AsNoTracking().ToDictionaryAsync(s => s.Key, s => s.Value, ct);
        foreach (var (key, def) in SettingDefaults.All)
            stored.TryAdd(key, def.Value);
        return stored;
    }
}
