using AcceptanceSpecSystem.Data.Repositories;

namespace AcceptanceSpecSystem.Application.Services;

public interface IAuthLoginAppService
{
    Task<AuthLoginResult> AuthenticateAsync(
        string username,
        string password,
        CancellationToken cancellationToken = default);
}

public sealed record AuthLoginResult(
    AuthLoginStatus Status,
    AuthAccessContext? Access = null);

public enum AuthLoginStatus
{
    Success,
    InvalidCredentials,
    AccessDenied
}

/// <summary>
/// 登录凭据校验与访问上下文装配用例。HTTP Cookie/JWT 映射仍由 Api 适配器负责。
/// </summary>
public sealed class AuthLoginAppService : IAuthLoginAppService
{
    private readonly ISystemUserRepository _users;
    private readonly IAuthPasswordService _passwords;
    private readonly IAuthAccessService _access;
    private readonly Lazy<string> _dummyHash;

    public AuthLoginAppService(
        ISystemUserRepository users,
        IAuthPasswordService passwords,
        IAuthAccessService access)
    {
        _users = users;
        _passwords = passwords;
        _access = access;
        _dummyHash = new Lazy<string>(() => passwords.HashPassword(Guid.NewGuid().ToString("N")));
    }

    public async Task<AuthLoginResult> AuthenticateAsync(
        string username,
        string password,
        CancellationToken cancellationToken = default)
    {
        var user = await _users.GetByUsernameAsync(username, cancellationToken);
        // 无论用户是否存在/启用都执行一次哈希校验，避免通过响应耗时枚举有效用户名。
        var passwordHash = user?.PasswordHash ?? _dummyHash.Value;
        var passwordOk = _passwords.VerifyPassword(passwordHash, password);
        if (user == null || !user.IsActive || !passwordOk)
            return new(AuthLoginStatus.InvalidCredentials);

        var access = await _access.GetByUsernameAsync(username, cancellationToken);
        return access == null || !access.IsActive ||
               string.IsNullOrWhiteSpace(access.RoleCode) || !access.OrgUnitId.HasValue ||
               (access.AuthorizationValidUntil.HasValue &&
                access.AuthorizationValidUntil.Value <= DateTime.UtcNow)
            ? new(AuthLoginStatus.AccessDenied)
            : new(AuthLoginStatus.Success, access);
    }
}
