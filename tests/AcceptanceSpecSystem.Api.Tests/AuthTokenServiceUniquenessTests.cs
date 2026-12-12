using System.IdentityModel.Tokens.Jwt;
using AcceptanceSpecSystem.Api.Services;
using AcceptanceSpecSystem.Application.Options;
using FluentAssertions;

namespace AcceptanceSpecSystem.Api.Tests;

/// <summary>
/// JWT 时间声明只精确到秒：同一秒内为同一用户签发的 access token 必须仍然互不相同，
/// 否则刷新后的新令牌与旧令牌无法区分（E2E 并发 401 单飞刷新用例即依赖这一点）。
/// </summary>
public sealed class AuthTokenServiceUniquenessTests
{
    [Fact]
    public void CreateTokenPair_SameUserWithinSameSecond_ShouldIssueDistinctAccessTokensWithJti()
    {
        var service = new AuthTokenService(Microsoft.Extensions.Options.Options.Create(new JwtAuthOptions
        {
            SigningKey = "UnitTestSigningKey_ForUniqueness_0123456789"
        }));
        var user = new AuthTokenUser
        {
            UserId = 1,
            CompanyId = 1,
            Username = "admin",
            PermissionVersion = 3,
            RoleCode = "admin",
            Permissions = ["api:customer:read"]
        };

        var first = service.CreateTokenPair(user);
        var second = service.CreateTokenPair(user);

        second.AccessToken.Should().NotBe(first.AccessToken);
        var handler = new JwtSecurityTokenHandler();
        var firstJti = handler.ReadJwtToken(first.AccessToken).Id;
        var secondJti = handler.ReadJwtToken(second.AccessToken).Id;
        firstJti.Should().NotBeNullOrWhiteSpace();
        secondJti.Should().NotBeNullOrWhiteSpace().And.NotBe(firstJti);
    }
}
