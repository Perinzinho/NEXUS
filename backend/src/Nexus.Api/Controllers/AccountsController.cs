using System.Security.Cryptography;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Nexus.Api.Contracts;
using Nexus.Api.Support;
using Nexus.Application.Abstractions;
using Nexus.Application.Common;
using Nexus.Domain;
using Nexus.Domain.Entities;
using Nexus.Infrastructure.Providers;

namespace Nexus.Api.Controllers;

[ApiController]
[Route("api/accounts")]
public sealed class AccountsController : ControllerBase
{
    private readonly INexusDbContext _db;
    private readonly IClock _clock;
    private readonly ICredentialProtector _protector;
    private readonly IPublisherRouter _router;
    private readonly ProviderEnvironment _env;
    private readonly ILogger<AccountsController> _logger;

    public AccountsController(INexusDbContext db, IClock clock, ICredentialProtector protector, IPublisherRouter router, ProviderEnvironment env, ILogger<AccountsController> logger)
    {
        _db = db;
        _clock = clock;
        _protector = protector;
        _router = router;
        _env = env;
        _logger = logger;
    }

    public static bool TryParsePlatform(string? raw, out Platform platform)
    {
        var normalized = (raw ?? string.Empty).Replace("-", string.Empty).Replace("_", string.Empty).Trim().ToLowerInvariant();
        platform = normalized switch
        {
            "youtube" or "youtubeshorts" or "shorts" => Platform.YouTubeShorts,
            "instagram" or "instagramreels" or "reels" => Platform.InstagramReels,
            "tiktok" => Platform.TikTok,
            _ => (Platform)(-1)
        };
        return (int)platform >= 0;
    }

    [HttpGet]
    [Authorize]
    public async Task<IActionResult> List([FromQuery] Guid? channelId, CancellationToken ct)
    {
        var query = _db.PlatformAccounts.AsNoTracking().Include(a => a.Channel).AsQueryable();
        if (channelId is not null) query = query.Where(a => a.ChannelId == channelId);
        var accounts = await query.OrderBy(a => a.Platform).ThenBy(a => a.DisplayName).ToListAsync(ct);
        var accountIds = accounts.Select(a => a.Id).ToList();
        var pubCounts = await _db.Publications.AsNoTracking().Where(p => p.PlatformAccountId != null && accountIds.Contains(p.PlatformAccountId.Value))
            .GroupBy(p => p.PlatformAccountId!.Value).Select(g => new { g.Key, Total = g.Count(), Published = g.Count(p => p.Status == PublicationStatus.Published) }).ToListAsync(ct);
        var items = accounts.Select(a => new
        {
            a.Id, a.ChannelId, channelName = a.Channel?.Name, platform = a.Platform.ToString(), platformLabel = a.Platform.PtBr(),
            a.DisplayName, a.ExternalAccountId, status = a.Status.ToString(), statusLabel = StatusLabel(a.Status), a.TokenExpiresAt, a.Scopes,
            hasAccessToken = !string.IsNullOrWhiteSpace(a.AccessTokenEncrypted), hasRefreshToken = !string.IsNullOrWhiteSpace(a.RefreshTokenEncrypted),
            a.ConnectedAt, a.UpdatedAt,
            publicationsTotal = pubCounts.FirstOrDefault(x => x.Key == a.Id)?.Total ?? 0,
            publicationsPublished = pubCounts.FirstOrDefault(x => x.Key == a.Id)?.Published ?? 0
        });
        return Ok(new { items });
    }

    [HttpGet("status")]
    [Authorize]
    public IActionResult Status()
    {
        var publishers = _router.GetStatuses();
        return Ok(new
        {
            publishers = publishers.Select(p => new
            {
                p.Platform,
                platformLabel = Enum.TryParse<Platform>(p.Platform, out var pf) ? pf.PtBr() : p.Platform,
                configured = p.IsConfigured, missingConfiguration = p.MissingConfiguration, redirectUri = p.RedirectUri
            }),
            demoMode = new
            {
                available = true,
                platforms = Enum.GetNames<Platform>(),
                description = "No modo demonstração, o NEXUS simula a publicação em YouTube Shorts, Instagram Reels e TikTok com URLs demo.nexus.local, sem chamadas externas e sem custo. Nenhum dado real é enviado."
            }
        });
    }

    [HttpPost("platforms/{platform}/authorize")]
    [Authorize]
    public async Task<IActionResult> Authorize(string platform, [FromBody] StartOAuthRequest request, CancellationToken ct)
    {
        if (!TryParsePlatform(platform, out var pf)) throw new ValidationException("Plataforma inválida. Use YouTubeShorts, InstagramReels ou TikTok.");
        if (request.ChannelId is not Guid channelId) throw new ValidationException("Informe o canal que será conectado à conta.");
        if (!await _db.Channels.AnyAsync(c => c.Id == channelId, ct)) throw new NotFoundException("Canal não encontrado.");

        var publisher = _router.Resolve(pf, demo: false);
        if (!publisher.IsConfigured) throw new ProviderNotConfiguredException($"{pf.PtBr()} Publisher", publisher.MissingConfiguration);

        var now = _clock.UtcNow;
        var state = Base64Url(RandomNumberGenerator.GetBytes(32));
        var codeVerifier = pf == Platform.TikTok ? Base64Url(RandomNumberGenerator.GetBytes(48)) : null;
        var redirectUri = publisher.RedirectUri;
        var url = publisher.BuildAuthorizationUrl(state, redirectUri, codeVerifier);

        _db.OAuthStates.Add(new OAuthState
        {
            State = state,
            Platform = pf,
            ChannelId = channelId,
            CodeVerifier = codeVerifier,
            CreatedAt = now,
            ExpiresAt = now.AddMinutes(10),
            IsConsumed = false
        });
        // Remove estados expirados para manter a tabela pequena.
        var expired = await _db.OAuthStates.Where(s => s.ExpiresAt < now.AddHours(-1)).ToListAsync(ct);
        if (expired.Count > 0) _db.OAuthStates.RemoveRange(expired);
        await _db.SaveChangesAsync(ct);

        return Ok(new { authorizationUrl = url, state, redirectUri, platform = pf.ToString(), platformLabel = pf.PtBr(), expiresInSeconds = 600 });
    }

    [HttpGet("oauth/{platform}/callback")]
    [AllowAnonymous]
    public async Task<IActionResult> Callback(string platform, [FromQuery] string? code, [FromQuery] string? state, [FromQuery] string? error, [FromQuery(Name = "error_description")] string? errorDescription, CancellationToken ct)
    {
        string Front(string query) => $"{_env.FrontendUrl}/canais?{query}";
        if (!string.IsNullOrWhiteSpace(error))
            return Redirect(Front($"oauth=error&message={Uri.EscapeDataString($"A plataforma recusou a autorização: {TextAnalysis.Truncate(errorDescription ?? error, 200)}")}"));
        if (string.IsNullOrWhiteSpace(code) || string.IsNullOrWhiteSpace(state))
            return Redirect(Front($"oauth=error&message={Uri.EscapeDataString("Callback OAuth sem código ou estado.")}"));
        if (!TryParsePlatform(platform, out var pf))
            return Redirect(Front($"oauth=error&message={Uri.EscapeDataString("Plataforma inválida no callback OAuth.")}"));

        var oauthState = await _db.OAuthStates.FirstOrDefaultAsync(s => s.State == state, ct);
        var now = _clock.UtcNow;
        if (oauthState is null || oauthState.IsConsumed || oauthState.ExpiresAt < now || oauthState.Platform != pf)
            return Redirect(Front($"oauth=error&message={Uri.EscapeDataString("Estado OAuth inválido, expirado ou já utilizado. Inicie a conexão novamente.")}"));

        // Estado é de uso único: consome antes de trocar o código.
        oauthState.IsConsumed = true;
        await _db.SaveChangesAsync(ct);

        try
        {
            var publisher = _router.Resolve(pf, demo: false);
            if (!publisher.IsConfigured)
                return Redirect(Front($"oauth=error&message={Uri.EscapeDataString($"Integração {pf.PtBr()} não configurada: {string.Join(", ", publisher.MissingConfiguration)}")}"));

            var tokens = await publisher.ExchangeCodeAsync(code, publisher.RedirectUri, oauthState.CodeVerifier, ct);
            if (string.IsNullOrWhiteSpace(tokens.AccessToken))
                return Redirect(Front($"oauth=error&message={Uri.EscapeDataString("A plataforma não retornou um token de acesso.")}"));

            var channel = await _db.Channels.FirstOrDefaultAsync(c => c.Id == oauthState.ChannelId, ct);
            if (channel is null)
                return Redirect(Front($"oauth=error&message={Uri.EscapeDataString("Canal não encontrado para concluir a conexão.")}"));

            var account = await _db.PlatformAccounts.FirstOrDefaultAsync(a => a.ChannelId == channel.Id && a.Platform == pf, ct);
            var isNew = account is null;
            if (account is null)
            {
                account = new PlatformAccount { ChannelId = channel.Id, Platform = pf };
                _db.PlatformAccounts.Add(account);
            }
            account.DisplayName = string.IsNullOrWhiteSpace(tokens.DisplayName) ? (account.DisplayName is { Length: > 0 } old ? old : pf.PtBr()) : tokens.DisplayName!;
            if (!string.IsNullOrWhiteSpace(tokens.ExternalAccountId)) account.ExternalAccountId = tokens.ExternalAccountId;
            account.AccessTokenEncrypted = _protector.Protect(tokens.AccessToken);
            if (!string.IsNullOrWhiteSpace(tokens.RefreshToken)) account.RefreshTokenEncrypted = _protector.Protect(tokens.RefreshToken!);
            account.TokenExpiresAt = tokens.ExpiresAt;
            account.Scopes = tokens.Scopes;
            account.Status = AccountStatus.Connected;
            account.ConnectedAt ??= now;
            account.UpdatedAt = now;

            _db.SystemLogs.Add(new SystemLog
            {
                Timestamp = now, Level = "Information", Category = "Accounts",
                Message = $"Conta {pf.PtBr()} \"{account.DisplayName}\" {(isNew ? "conectada" : "reconectada")} ao canal \"{channel.Name}\" via OAuth oficial."
            });
            await _db.SaveChangesAsync(ct);
            return Redirect(Front($"oauth=success&platform={pf}"));
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogWarning(ex, "Falha ao concluir OAuth de {Platform}", pf);
            _db.ClearChangeTracker();
            _db.SystemLogs.Add(new SystemLog { Timestamp = DateTime.UtcNow, Level = "Warning", Category = "Accounts", Message = $"Falha ao conectar conta {pf.PtBr()} via OAuth: {TextAnalysis.Truncate(ex.Message, 400)}" });
            try { await _db.SaveChangesAsync(CancellationToken.None); } catch { /* ignore */ }
            return Redirect(Front($"oauth=error&message={Uri.EscapeDataString($"Falha ao concluir a conexão: {TextAnalysis.Truncate(ex.Message, 280)}")}"));
        }
    }

    [HttpPost("{id:guid}/refresh")]
    [Authorize]
    public async Task<IActionResult> Refresh(Guid id, CancellationToken ct)
    {
        var account = await _db.PlatformAccounts.FirstOrDefaultAsync(a => a.Id == id, ct) ?? throw new NotFoundException("Conta não encontrada.");
        if (string.IsNullOrWhiteSpace(account.RefreshTokenEncrypted)) throw new ConflictException("Esta conta não possui refresh token armazenado. Reconecte-a via OAuth.");
        var publisher = _router.Resolve(account.Platform, demo: false);
        if (!publisher.IsConfigured) throw new ProviderNotConfiguredException($"{account.Platform.PtBr()} Publisher", publisher.MissingConfiguration);

        var refreshToken = _protector.Unprotect(account.RefreshTokenEncrypted);
        var refreshed = await publisher.RefreshAsync(refreshToken, ct);
        if (refreshed is null || string.IsNullOrWhiteSpace(refreshed.AccessToken))
            throw new ConflictException("A plataforma não retornou um novo token de acesso. Reconecte a conta via OAuth.");

        var now = _clock.UtcNow;
        account.AccessTokenEncrypted = _protector.Protect(refreshed.AccessToken);
        if (!string.IsNullOrWhiteSpace(refreshed.RefreshToken)) account.RefreshTokenEncrypted = _protector.Protect(refreshed.RefreshToken!);
        account.TokenExpiresAt = refreshed.ExpiresAt;
        if (!string.IsNullOrWhiteSpace(refreshed.Scopes)) account.Scopes = refreshed.Scopes;
        account.Status = AccountStatus.Connected;
        account.UpdatedAt = now;
        _db.SystemLogs.Add(new SystemLog { Timestamp = now, Level = "Information", Category = "Accounts", Message = $"Token da conta {account.Platform.PtBr()} \"{account.DisplayName}\" renovado com sucesso." });
        await _db.SaveChangesAsync(ct);
        return Ok(new { message = "Token renovado com sucesso.", tokenExpiresAt = account.TokenExpiresAt, status = account.Status.ToString() });
    }

    [HttpPost("{id:guid}/disconnect")]
    [Authorize]
    public async Task<IActionResult> Disconnect(Guid id, CancellationToken ct)
    {
        var account = await _db.PlatformAccounts.FirstOrDefaultAsync(a => a.Id == id, ct) ?? throw new NotFoundException("Conta não encontrada.");
        var now = _clock.UtcNow;
        account.AccessTokenEncrypted = null;
        account.RefreshTokenEncrypted = null;
        account.TokenExpiresAt = null;
        account.Status = AccountStatus.Disconnected;
        account.UpdatedAt = now;
        _db.SystemLogs.Add(new SystemLog { Timestamp = now, Level = "Information", Category = "Accounts", Message = $"Conta {account.Platform.PtBr()} \"{account.DisplayName}\" desconectada. Tokens removidos." });
        await _db.SaveChangesAsync(ct);
        return Ok(new { message = "Conta desconectada e tokens removidos.", status = "Disconnected" });
    }

    [HttpDelete("{id:guid}")]
    [Authorize]
    public async Task<IActionResult> Delete(Guid id, CancellationToken ct)
    {
        var account = await _db.PlatformAccounts.FirstOrDefaultAsync(a => a.Id == id, ct) ?? throw new NotFoundException("Conta não encontrada.");
        if (await _db.Publications.AnyAsync(p => p.PlatformAccountId == id, ct))
            throw new ConflictException("Esta conta possui histórico de publicações e não pode ser excluída. Use 'Desconectar' para remover os tokens.");
        _db.PlatformAccounts.Remove(account);
        await _db.SaveChangesAsync(ct);
        return Ok(new { message = "Conta removida." });
    }

    private static string StatusLabel(AccountStatus status) => status switch
    {
        AccountStatus.Connected => "Conectada",
        AccountStatus.NeedsReauth => "Precisa reconectar",
        AccountStatus.Error => "Erro",
        _ => "Desconectada"
    };

    private static string Base64Url(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}
