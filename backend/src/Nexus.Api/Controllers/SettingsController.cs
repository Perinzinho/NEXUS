using System.Globalization;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Nexus.Api.Contracts;
using Nexus.Api.Support;
using Nexus.Application.Abstractions;
using Nexus.Application.Common;
using Nexus.Application.Services;
using Nexus.Domain.Entities;

namespace Nexus.Api.Controllers;

[ApiController]
[Route("api/settings")]
[Authorize]
public sealed class SettingsController : ControllerBase
{
    public sealed record SettingDefinition(string Key, string Group, string Label, string Type, string Description, double? Min, double? Max, double? Step, string? Unit);

    /// <summary>Catálogo de configurações editáveis pelo painel. Chaves internas de pausa/contador não aparecem aqui.</summary>
    public static readonly IReadOnlyList<SettingDefinition> Catalog =
    [
        new(SettingKeys.DailyBudgetLimitUsd, "Orçamento", "Limite diário de gastos", "decimal", "Limite diário de gastos reais com APIs externas. 0 = sem limite. Custos do modo demonstração não contam.", 0, 100000, 0.5, "USD"),
        new(SettingKeys.MonthlyBudgetLimitUsd, "Orçamento", "Limite mensal de gastos", "decimal", "Limite mensal de gastos reais com APIs externas. 0 = sem limite. Ao atingir, a automação é pausada automaticamente.", 0, 1000000, 1, "USD"),
        new(SettingKeys.MaxDailyProductions, "Orçamento", "Limite diário de produções reais", "int", "Quantidade máxima de produções reais iniciadas por dia (UTC). 0 = sem limite. O modo demonstração não conta.", 0, 1000, 1, "produções"),
        new(SettingKeys.DefaultMaxRetries, "Produção", "Tentativas automáticas por produção", "int", "Quantas vezes uma produção que falhou por erro temporário é reenfileirada automaticamente.", 0, 10, 1, "tentativas"),
        new(SettingKeys.MaxQcRemediations, "Produção", "Correções automáticas de QC", "int", "Quantas vezes o pipeline pode corrigir automaticamente (áudio → imagens → renderização) um vídeo reprovado no controle de qualidade.", 0, 5, 1, "correções"),
        new(SettingKeys.MinReliabilityScore, "Qualidade", "Confiabilidade mínima da pesquisa", "int", "Nota mínima (0-100) para aprovar automaticamente uma pauta na pesquisa.", 0, 100, 1, "pontos"),
        new(SettingKeys.QualityMinDurationSeconds, "Qualidade", "Duração mínima do vídeo", "decimal", "Duração mínima aceita no controle de qualidade.", 3, 120, 1, "segundos"),
        new(SettingKeys.QualityMaxDurationSeconds, "Qualidade", "Duração máxima do vídeo", "decimal", "Duração máxima aceita no controle de qualidade (maior que a duração mínima).", 10, 600, 1, "segundos"),
        new(SettingKeys.QualityDuplicateSimilarity, "Qualidade", "Similaridade para duplicidade", "decimal", "Similaridade mínima (Jaccard, 0-1) para considerar o conteúdo duplicado de outro vídeo do canal.", 0.3, 0.99, 0.01, null),
        new(SettingKeys.AutoPauseErrorThreshold, "Erros e pausa", "Falhas consecutivas para pausa automática", "int", "Número de produções reais que falham em sequência para pausar a automação automaticamente. 0 = desativa.", 0, 100, 1, "falhas"),
        new(SettingKeys.AnalyticsLookbackDays, "Analytics", "Janela de coleta de métricas", "int", "Por quantos dias após a publicação o Analytics Agent continua coletando métricas reais.", 1, 365, 1, "dias"),
        new(SettingKeys.DemoModeEnabled, "Demonstração", "Permitir modo demonstração", "bool", "Quando ativado, permite produções simuladas ([DEMO]) com arquivos locais e custo real zero.", null, null, null, null)
    ];

    private static readonly HashSet<string> InternalKeys =
    [
        SettingKeys.ConsecutiveFailures, SettingKeys.Paused, SettingKeys.PauseIsAuto, SettingKeys.PauseReason
    ];

    private readonly INexusDbContext _db;
    private readonly IClock _clock;
    private readonly SettingsService _settings;
    private readonly BudgetService _budget;
    private readonly IServiceProvider _services;
    private readonly IConfiguration _config;

    public SettingsController(INexusDbContext db, IClock clock, SettingsService settings, BudgetService budget, IServiceProvider services, IConfiguration config)
    {
        _db = db;
        _clock = clock;
        _settings = settings;
        _budget = budget;
        _services = services;
        _config = config;
    }

    [HttpGet]
    public async Task<IActionResult> Get(CancellationToken ct)
    {
        var all = await _settings.GetAllAsync(ct);
        var items = Catalog.Select(d => new
        {
            d.Key, d.Group, d.Label, d.Type, d.Description, d.Min, d.Max, d.Step, d.Unit,
            Value = all.TryGetValue(d.Key, out var v) ? v : string.Empty
        }).ToList();
        var budget = await _budget.GetStatusAsync(ct);
        var updatedAt = await _db.AppSettings.AsNoTracking().OrderByDescending(s => s.UpdatedAt).Select(s => (DateTime?)s.UpdatedAt).FirstOrDefaultAsync(ct);
        return Ok(new
        {
            items,
            groups = Catalog.Select(d => d.Group).Distinct().ToList(),
            pause = new { budget.Paused, budget.PauseIsAuto, budget.PauseReason, budget.BlockReason, budget.ConsecutiveFailures, budget.AutoPauseErrorThreshold },
            lastUpdatedAt = updatedAt
        });
    }

    [HttpPut]
    public async Task<IActionResult> Update([FromBody] UpdateSettingsRequest request, CancellationToken ct)
    {
        if (request.Settings is null || request.Settings.Count == 0) throw new ValidationException("Nenhuma configuração informada.");
        var defs = Catalog.ToDictionary(d => d.Key, StringComparer.OrdinalIgnoreCase);
        var parsed = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var item in request.Settings)
        {
            var key = (item.Key ?? string.Empty).Trim();
            if (InternalKeys.Contains(key))
                throw new ValidationException($"A configuração '{key}' é controlada pelos botões Pausar/Retomar e não pode ser editada diretamente.");
            if (!defs.TryGetValue(key, out var def))
                throw new ValidationException($"Configuração desconhecida: '{key}'.");
            parsed[def.Key] = NormalizeValue(def, item.Value);
        }

        // Validação cruzada de durações do controle de qualidade.
        var effective = await _settings.GetAllAsync(ct);
        foreach (var (k, v) in parsed) effective[k] = v;
        var minDur = ParseDouble(effective[SettingKeys.QualityMinDurationSeconds], "duração mínima");
        var maxDur = ParseDouble(effective[SettingKeys.QualityMaxDurationSeconds], "duração máxima");
        if (maxDur <= minDur) throw new ValidationException("A duração máxima do vídeo deve ser maior que a duração mínima.");

        var now = _clock.UtcNow;
        foreach (var (key, value) in parsed)
        {
            var setting = await _db.AppSettings.FirstOrDefaultAsync(s => s.Key == key, ct);
            if (setting is null)
            {
                setting = new AppSetting { Key = key, Value = value, Description = defs[key].Description, UpdatedAt = now };
                _db.AppSettings.Add(setting);
            }
            else
            {
                setting.Value = value;
                setting.UpdatedAt = now;
            }
        }
        _db.SystemLogs.Add(new SystemLog
        {
            Timestamp = now, Level = "Information", Category = "Settings",
            Message = $"Configurações atualizadas pelo operador: {string.Join(", ", parsed.Keys)}."
        });
        await _db.SaveChangesAsync(ct);

        // Reavalia a pausa automática (ex.: orçamento aumentado libera a automação; limite reduzido pode pausar).
        await _budget.EvaluateAutoPausesAsync(ct);
        var budget = await _budget.GetStatusAsync(ct);
        return Ok(new
        {
            message = "Configurações salvas.",
            updated = parsed.Keys.ToList(),
            pause = new { budget.Paused, budget.PauseIsAuto, budget.PauseReason, budget.BlockReason, budget.CanStartRealProduction }
        });
    }

    [HttpPost("pause")]
    public async Task<IActionResult> Pause([FromBody] PauseRequest? request, CancellationToken ct)
    {
        var reason = request?.Reason.Optional(300) ?? "Pausa manual solicitada pelo administrador.";
        await _budget.PauseManuallyAsync(reason, ct);
        _db.SystemLogs.Add(new SystemLog { Timestamp = _clock.UtcNow, Level = "Warning", Category = "Settings", Message = $"Automação pausada manualmente pelo operador: {reason}" });
        await _db.SaveChangesAsync(ct);
        return Ok(new { message = "Automação pausada. Novas produções e publicações reais não serão iniciadas até retomar.", paused = true, reason });
    }

    [HttpPost("resume")]
    public async Task<IActionResult> Resume(CancellationToken ct)
    {
        await _budget.ResumeAsync(ct);
        var status = await _budget.GetStatusAsync(ct);
        _db.SystemLogs.Add(new SystemLog { Timestamp = _clock.UtcNow, Level = "Information", Category = "Settings", Message = "Automação retomada pelo operador." });
        await _db.SaveChangesAsync(ct);
        return Ok(new
        {
            message = status.CanStartRealProduction
                ? "Automação retomada."
                : $"Pausa manual removida, mas ainda há bloqueio: {status.BlockReason}",
            paused = status.Paused, canStartRealProduction = status.CanStartRealProduction, blockReason = status.BlockReason
        });
    }

    [HttpGet("integrations")]
    public IActionResult Integrations() => Ok(IntegrationCatalog.Build(_services, _config));

    private static string NormalizeValue(SettingDefinition def, string? raw)
    {
        var value = (raw ?? string.Empty).Trim();
        switch (def.Type)
        {
            case "bool":
                if (value.Equals("true", StringComparison.OrdinalIgnoreCase)) return "true";
                if (value.Equals("false", StringComparison.OrdinalIgnoreCase)) return "false";
                throw new ValidationException($"O campo '{def.Label}' deve ser verdadeiro ou falso.");
            case "int":
                if (!int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var i))
                    throw new ValidationException($"O campo '{def.Label}' deve ser um número inteiro.");
                if (def.Min is not null && i < def.Min) throw new ValidationException($"O campo '{def.Label}' deve ser no mínimo {def.Min}.");
                if (def.Max is not null && i > def.Max) throw new ValidationException($"O campo '{def.Label}' deve ser no máximo {def.Max}.");
                return i.ToString(CultureInfo.InvariantCulture);
            case "decimal":
                if (!double.TryParse(value.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var d) || double.IsNaN(d) || double.IsInfinity(d))
                    throw new ValidationException($"O campo '{def.Label}' deve ser um número.");
                if (def.Min is not null && d < def.Min) throw new ValidationException($"O campo '{def.Label}' deve ser no mínimo {def.Min}.");
                if (def.Max is not null && d > def.Max) throw new ValidationException($"O campo '{def.Label}' deve ser no máximo {def.Max}.");
                return Math.Round(d, 4).ToString(CultureInfo.InvariantCulture);
            default:
                return value;
        }
    }

    private static double ParseDouble(string raw, string field) =>
        double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) ? d : throw new ValidationException($"Valor inválido para {field}.");
}
