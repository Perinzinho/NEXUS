using System.Web;
using Npgsql;

namespace Nexus.Infrastructure.Neon;

/// <summary>
/// Converte a URL PostgreSQL fornecida pelo Neon (postgresql://usuario:senha@host/banco?sslmode=require&amp;channel_binding=require)
/// em uma connection string Npgsql com SSL obrigatório. Nunca aceita outro tipo de banco.
/// </summary>
public static class NeonConnectionStringFactory
{
    /// <summary>URL pooled (host com sufixo -pooler) para o tráfego da aplicação.</summary>
    public static string FromUrl(string? databaseUrl, bool pooled, string? applicationName = null, int? maxPoolSize = null)
    {
        if (string.IsNullOrWhiteSpace(databaseUrl))
            throw new InvalidOperationException("DATABASE_URL não configurada. O NEXUS usa exclusivamente o Neon PostgreSQL.");

        var uri = ParsePostgresUri(databaseUrl.Trim());
        var builder = BuildBuilder(uri, databaseUrl, pooled, applicationName, maxPoolSize);
        return builder.ConnectionString;
    }

    public static Uri ParsePostgresUri(string databaseUrl)
    {
        var trimmed = databaseUrl.Trim();
        if (!trimmed.StartsWith("postgres://", StringComparison.OrdinalIgnoreCase) && !trimmed.StartsWith("postgresql://", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("DATABASE_URL inválida: esperado o formato postgresql://usuario:senha@host/banco (Neon PostgreSQL).");
        if (!Uri.TryCreate(trimmed, UriKind.Absolute, out var uri))
            throw new InvalidOperationException("DATABASE_URL inválida: não foi possível interpretar a URL.");
        return uri;
    }

    private static NpgsqlConnectionStringBuilder BuildBuilder(Uri uri, string original, bool pooled, string? applicationName, int? maxPoolSize)
    {
        var userInfo = uri.UserInfo.Split(':', 2);
        var username = HttpUtility.UrlDecode(userInfo[0]);
        var password = userInfo.Length > 1 ? HttpUtility.UrlDecode(userInfo[1]) : string.Empty;
        if (string.IsNullOrWhiteSpace(username) || string.IsNullOrWhiteSpace(password))
            throw new InvalidOperationException("DATABASE_URL inválida: usuário e senha são obrigatórios.");

        var database = uri.AbsolutePath.Trim('/');
        if (string.IsNullOrWhiteSpace(database))
            throw new InvalidOperationException("DATABASE_URL inválida: nome do banco ausente.");

        var query = HttpUtility.ParseQueryString(uri.Query);
        var sslModeRaw = (query["sslmode"] ?? query["SSL Mode"] ?? "require").Replace(" ", "").Replace("-", "").ToLowerInvariant();
        var sslMode = sslModeRaw switch
        {
            "disable" => SslMode.Disable,
            "allow" => SslMode.Allow,
            "prefer" => SslMode.Prefer,
            "verifyca" => SslMode.VerifyCA,
            "verifyfull" => SslMode.VerifyFull,
            _ => SslMode.Require
        };
        var channelBindingRaw = (query["channel_binding"] ?? query["Channel Binding"] ?? string.Empty).Replace(" ", "").ToLowerInvariant();
        var channelBinding = channelBindingRaw switch
        {
            "disable" => ChannelBinding.Disable,
            "prefer" => ChannelBinding.Prefer,
            _ => ChannelBinding.Require
        };
        if (sslMode == SslMode.Disable)
            throw new InvalidOperationException("SSL é obrigatório para o Neon PostgreSQL (sslmode=disable não é permitido).");

        var host = uri.Host;
        // Se o host não tiver o sufixo do pooler, mantém o host informado (a URL pooled do Neon já termina em -pooler).
        var builder = new NpgsqlConnectionStringBuilder
        {
            Host = host,
            Port = uri.Port > 0 ? uri.Port : 5432,
            Database = database,
            Username = username,
            Password = password,
            SslMode = sslMode,
            ChannelBinding = channelBinding,
            ApplicationName = applicationName ?? "nexus",
            Pooling = true,
            Timeout = 15,
            CommandTimeout = 60,
            KeepAlive = 30,
            MaxAutoPrepare = 0 // compatível com PgBouncer em modo transaction
        };
        var size = maxPoolSize ?? (int.TryParse(query["max_pool_size"], out var p) ? p : 0);
        if (size > 0) builder.MaxPoolSize = Math.Clamp(size, 1, 200);
        else builder.MaxPoolSize = pooled ? 20 : 5;

        // A opção "options" do Neon (ex.: endpoint=...) não é repassada: o Npgsql não aceita todos os parâmetros do libpq.
        _ = original;
        return builder;
    }

    public static bool IsNeonHost(string? databaseUrl)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(databaseUrl)) return false;
            var uri = ParsePostgresUri(databaseUrl);
            return uri.Host.EndsWith(".neon.tech", StringComparison.OrdinalIgnoreCase) || uri.Host.Equals("neon.tech", StringComparison.OrdinalIgnoreCase) || uri.Host.EndsWith(".neon.build", StringComparison.OrdinalIgnoreCase) || uri.Host.EndsWith(".aws.neon.tech", StringComparison.OrdinalIgnoreCase);
        }
        catch { return false; }
    }

    public static string DescribeTarget(string? databaseUrl)
    {
        if (string.IsNullOrWhiteSpace(databaseUrl)) return "não configurado";
        try
        {
            var uri = ParsePostgresUri(databaseUrl);
            return $"{uri.Host}:{(uri.Port > 0 ? uri.Port : 5432)}/{uri.AbsolutePath.Trim('/')}";
        }
        catch { return "URL inválida"; }
    }
}
