using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Nexus.Api.Contracts;
using Nexus.Api.Support;
using Nexus.Application.Abstractions;
using Nexus.Application.Common;
using Nexus.Domain;
using Nexus.Domain.Entities;
using Nexus.Infrastructure.Security;

namespace Nexus.Api.Controllers;

[ApiController]
[Route("api/auth")]
public sealed class AuthController : ControllerBase
{
    private static readonly string DummyHash = new Pbkdf2PasswordHasher().Hash("nexus-dummy-password-for-timing");

    private readonly INexusDbContext _db;
    private readonly IPasswordHasher _hasher;
    private readonly JwtSigningKey _key;
    private readonly IClock _clock;

    public AuthController(INexusDbContext db, IPasswordHasher hasher, JwtSigningKey key, IClock clock)
    {
        _db = db;
        _hasher = hasher;
        _key = key;
        _clock = clock;
    }

    [HttpPost("login")]
    [AllowAnonymous]
    public async Task<IActionResult> Login([FromBody] LoginRequest request, CancellationToken ct)
    {
        var email = (request.Email ?? string.Empty).Trim().ToLowerInvariant();
        var password = request.Password ?? string.Empty;
        if (email.Length == 0 || password.Length == 0)
            throw new NexusException("Informe e-mail e senha.", statusCode: 400);

        var user = await _db.AdminUsers.FirstOrDefaultAsync(u => u.Email == email, ct);
        if (user is null)
        {
            _hasher.Verify(password, DummyHash);
            throw new NexusException("E-mail ou senha inválidos.", statusCode: 401);
        }
        if (!user.IsActive || !_hasher.Verify(password, user.PasswordHash))
            throw new NexusException("E-mail ou senha inválidos.", statusCode: 401);

        var now = _clock.UtcNow;
        user.LastLoginAt = now;
        _db.SystemLogs.Add(new SystemLog { Timestamp = now, Level = "Information", Category = "Auth", Message = $"Login de administrador: {user.Email}." });
        await _db.SaveChangesAsync(ct);

        var (token, expiresAt) = JwtTokenService.CreateToken(user, _key.Value);
        return Ok(new
        {
            token,
            expiresAt,
            user = new { id = user.Id, name = user.Name, email = user.Email, role = user.Role }
        });
    }

    [HttpGet("me")]
    [Authorize]
    public async Task<IActionResult> Me(CancellationToken ct)
    {
        var id = User.UserId();
        var user = await _db.AdminUsers.AsNoTracking().FirstOrDefaultAsync(u => u.Id == id, ct);
        if (user is null || !user.IsActive) throw new NexusException("Sessão inválida. Entre novamente.", statusCode: 401);
        return Ok(new { user = new { id = user.Id, name = user.Name, email = user.Email, role = user.Role, lastLoginAt = user.LastLoginAt, createdAt = user.CreatedAt } });
    }

    [HttpPost("change-password")]
    [Authorize]
    public async Task<IActionResult> ChangePassword([FromBody] ChangePasswordRequest request, CancellationToken ct)
    {
        var id = User.UserId();
        var user = await _db.AdminUsers.FirstOrDefaultAsync(u => u.Id == id, ct);
        if (user is null || !user.IsActive) throw new NexusException("Sessão inválida. Entre novamente.", statusCode: 401);
        if (!_hasher.Verify(request.CurrentPassword ?? string.Empty, user.PasswordHash))
            throw new ValidationException("A senha atual está incorreta.");
        var newPassword = request.NewPassword ?? string.Empty;
        if (newPassword.Length < 10) throw new ValidationException("A nova senha deve ter pelo menos 10 caracteres.");
        if (newPassword.Length > 200) throw new ValidationException("A nova senha é muito longa.");
        user.PasswordHash = _hasher.Hash(newPassword);
        _db.SystemLogs.Add(new SystemLog { Timestamp = _clock.UtcNow, Level = "Information", Category = "Auth", Message = $"Senha alterada pelo administrador {user.Email}." });
        await _db.SaveChangesAsync(ct);
        return Ok(new { message = "Senha alterada com sucesso." });
    }
}
