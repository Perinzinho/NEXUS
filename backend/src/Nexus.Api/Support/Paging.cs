using System.Security.Claims;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Nexus.Application.Common;

namespace Nexus.Api.Support;

public sealed record PagedResult<T>(IReadOnlyList<T> Items, int Total, int Page, int PageSize, int TotalPages);

public static class ApiQuery
{
    public const int MaxPageSize = 200;

    public static (int Page, int PageSize) Normalize(int? page, int? pageSize)
    {
        var p = Math.Max(1, page ?? 1);
        var size = Math.Clamp(pageSize ?? 20, 1, MaxPageSize);
        return (p, size);
    }

    public static async Task<PagedResult<T>> ToPagedAsync<T>(IQueryable<T> query, int? page, int? pageSize, CancellationToken ct)
    {
        var (p, size) = Normalize(page, pageSize);
        var total = await query.CountAsync(ct);
        var items = await query.Skip((p - 1) * size).Take(size).ToListAsync(ct);
        var pages = total == 0 ? 0 : (int)Math.Ceiling(total / (double)size);
        return new PagedResult<T>(items, total, p, size, pages);
    }
}

public static class JsonText
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web) { PropertyNameCaseInsensitive = true };

    public static T? ParseOrDefault<T>(string? json, T? fallback = default)
    {
        if (string.IsNullOrWhiteSpace(json)) return fallback;
        try { return JsonSerializer.Deserialize<T>(json, Options) ?? fallback; }
        catch (JsonException) { return fallback; }
    }

    public static string Serialize(object value) => JsonSerializer.Serialize(value, Options);
}

public static class ClaimsExtensions
{
    public static Guid? UserId(this ClaimsPrincipal user)
    {
        var raw = user.FindFirstValue(ClaimTypes.NameIdentifier) ?? user.FindFirstValue("sub");
        return Guid.TryParse(raw, out var id) ? id : null;
    }

    public static string Email(this ClaimsPrincipal user) => user.FindFirstValue(ClaimTypes.Email) ?? user.FindFirstValue("email") ?? string.Empty;
    public static string DisplayName(this ClaimsPrincipal user) => user.FindFirstValue(ClaimTypes.Name) ?? user.FindFirstValue("name") ?? "Administrador";
}

public static class RequestHelpers
{
    public static string Require(this string? value, string field, int maxLength = 500)
    {
        if (string.IsNullOrWhiteSpace(value)) throw new ValidationException($"O campo '{field}' é obrigatório.");
        var trimmed = value.Trim();
        if (trimmed.Length > maxLength) throw new ValidationException($"O campo '{field}' excede o limite de {maxLength} caracteres.");
        return trimmed;
    }

    public static string? Optional(this string? value, int maxLength = 2000)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var trimmed = value.Trim();
        if (trimmed.Length > maxLength) throw new ValidationException($"O texto excede o limite de {maxLength} caracteres.");
        return trimmed;
    }

    public static int Between(this int value, int min, int max, string field)
    {
        if (value < min || value > max) throw new ValidationException($"O campo '{field}' deve estar entre {min} e {max}.");
        return value;
    }

    public static string NormalizeTags(IEnumerable<string>? values, int maxCount, int maxLength = 40)
    {
        if (values is null) return "[]";
        var clean = values.Select(v => v.Trim().TrimStart('#')).Where(v => v.Length > 0).Select(v => v.Length > maxLength ? v[..maxLength] : v).Distinct(StringComparer.OrdinalIgnoreCase).Take(maxCount).ToList();
        return JsonSerializer.Serialize(clean);
    }

    public static string[] ParseTags(string? json)
    {
        var list = JsonText.ParseOrDefault<List<string>>(json, []) ?? [];
        return list.ToArray();
    }
}
