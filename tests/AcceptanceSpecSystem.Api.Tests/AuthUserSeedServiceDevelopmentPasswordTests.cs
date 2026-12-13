using AcceptanceSpecSystem.Api.Options;
using AcceptanceSpecSystem.Api.Services;
using AcceptanceSpecSystem.Data.Context;
using AcceptanceSpecSystem.Data.Entities;
using FluentAssertions;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace AcceptanceSpecSystem.Api.Tests;

public class AuthUserSeedServiceDevelopmentPasswordTests
{
    [Fact]
    public async Task EnsureSeedUsersAsync_WhenDevelopmentAdminPasswordMissing_ShouldSeedAdminPasswordAsAdmin()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();

        var services = new ServiceCollection();
        services.AddDbContext<AppDbContext>(options => options.UseSqlite(connection));
        services.AddSingleton<IAuthPasswordService, AuthPasswordService>();
        services.AddSingleton<IAuthPermissionSeedCatalog, DeterministicPermissionSeedCatalog>();
        services.AddSingleton<IHostEnvironment>(new FakeHostEnvironment
        {
            EnvironmentName = Environments.Development
        });
        services.AddSingleton<IOptions<AuthSeedOptions>>(Microsoft.Extensions.Options.Options.Create(new AuthSeedOptions()));

        await using var serviceProvider = services.BuildServiceProvider();

        await using (var scope = serviceProvider.CreateAsyncScope())
        {
            var dbContext = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            await dbContext.Database.EnsureCreatedAsync();
        }

        await AuthUserSeedService.EnsureSeedUsersAsync(serviceProvider, NullLogger.Instance);

        await using var verificationScope = serviceProvider.CreateAsyncScope();
        var verificationDbContext = verificationScope.ServiceProvider.GetRequiredService<AppDbContext>();
        var passwordService = verificationScope.ServiceProvider.GetRequiredService<IAuthPasswordService>();
        var admin = await verificationDbContext.SystemUsers
            .SingleAsync(user => user.Username == AuthUserSeedService.DefaultAdminUsername);

        passwordService.VerifyPassword(admin.PasswordHash, "admin").Should().BeTrue();
    }

    [Fact]
    public async Task EnsureSeedUsersAsync_WhenUsingDevelopmentFallbackPasswords_ShouldNotLogPlaintextPasswords()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();

        var services = new ServiceCollection();
        services.AddDbContext<AppDbContext>(options => options.UseSqlite(connection));
        services.AddSingleton<IAuthPasswordService, AuthPasswordService>();
        services.AddSingleton<IAuthPermissionSeedCatalog, DeterministicPermissionSeedCatalog>();
        services.AddSingleton<IHostEnvironment>(new FakeHostEnvironment
        {
            EnvironmentName = Environments.Development
        });
        services.AddSingleton<IOptions<AuthSeedOptions>>(Microsoft.Extensions.Options.Options.Create(new AuthSeedOptions()));

        await using var serviceProvider = services.BuildServiceProvider();

        await using (var scope = serviceProvider.CreateAsyncScope())
        {
            var dbContext = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            await dbContext.Database.EnsureCreatedAsync();
        }

        var logger = new CollectingLogger();
        await AuthUserSeedService.EnsureSeedUsersAsync(serviceProvider, logger);

        logger.Messages.Should().Contain(message => message.Contains("临时开发口令", StringComparison.Ordinal));
        logger.Messages.Should().NotContain(message => message.Contains("admin=", StringComparison.OrdinalIgnoreCase),
            "日志不应输出管理员明文口令");
        logger.Messages.Should().NotContain(message => message.Contains("common=", StringComparison.OrdinalIgnoreCase),
            "日志不应输出普通用户明文口令");
    }

    [Fact]
    public async Task EnsureSeedUsersAsync_WhenSeedAccountRoleWasChanged_ShouldKeepAdminChoiceAndStartAgain()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();

        var services = new ServiceCollection();
        services.AddDbContext<AppDbContext>(options => options.UseSqlite(connection));
        services.AddSingleton<IAuthPasswordService, AuthPasswordService>();
        services.AddSingleton<IAuthPermissionSeedCatalog, DeterministicPermissionSeedCatalog>();
        services.AddSingleton<IHostEnvironment>(new FakeHostEnvironment
        {
            EnvironmentName = Environments.Development
        });
        services.AddSingleton<IOptions<AuthSeedOptions>>(Microsoft.Extensions.Options.Options.Create(new AuthSeedOptions()));

        await using var serviceProvider = services.BuildServiceProvider();

        await using (var scope = serviceProvider.CreateAsyncScope())
        {
            var dbContext = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            await dbContext.Database.EnsureCreatedAsync();
        }

        await AuthUserSeedService.EnsureSeedUsersAsync(serviceProvider, NullLogger.Instance);

        int customRoleId;
        await using (var scope = serviceProvider.CreateAsyncScope())
        {
            var dbContext = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var common = await dbContext.SystemUsers.SingleAsync(user => user.Username == AuthUserSeedService.DefaultCommonUsername);
            var customRole = new AuthRole
            {
                CompanyId = common.CompanyId,
                Code = "supervisor",
                Name = "主管",
                Description = "管理员自定义角色",
                IsBuiltIn = false,
                IsActive = true
            };
            dbContext.AuthRoles.Add(customRole);
            await dbContext.SaveChangesAsync();
            customRoleId = customRole.Id;

            // 一个用户只允许一条角色记录：管理员把 common 改成自定义角色。
            var commonRole = await dbContext.AuthUserRoles.SingleAsync(link => link.UserId == common.Id);
            commonRole.RoleId = customRoleId;
            await dbContext.SaveChangesAsync();
        }

        // 重启：此前会因为再插入一条 common 角色记录而违反唯一索引，导致 API 无法启动。
        var restart = async () => await AuthUserSeedService.EnsureSeedUsersAsync(serviceProvider, NullLogger.Instance);
        await restart.Should().NotThrowAsync();

        await using var verificationScope = serviceProvider.CreateAsyncScope();
        var verificationDbContext = verificationScope.ServiceProvider.GetRequiredService<AppDbContext>();
        var commonUser = await verificationDbContext.SystemUsers.SingleAsync(user => user.Username == AuthUserSeedService.DefaultCommonUsername);
        (await verificationDbContext.AuthUserRoles.Where(link => link.UserId == commonUser.Id).Select(link => link.RoleId).ToListAsync())
            .Should().Equal(customRoleId);
    }

    [Fact]
    public async Task EnsureSeedUsersAsync_WhenSeedCommonWasDeleted_ShouldNotRecreateIt()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();

        var services = new ServiceCollection();
        services.AddDbContext<AppDbContext>(options => options.UseSqlite(connection));
        services.AddSingleton<IAuthPasswordService, AuthPasswordService>();
        services.AddSingleton<IAuthPermissionSeedCatalog, DeterministicPermissionSeedCatalog>();
        services.AddSingleton<IHostEnvironment>(new FakeHostEnvironment
        {
            EnvironmentName = Environments.Development
        });
        services.AddSingleton<IOptions<AuthSeedOptions>>(Microsoft.Extensions.Options.Options.Create(new AuthSeedOptions()));

        await using var serviceProvider = services.BuildServiceProvider();

        await using (var scope = serviceProvider.CreateAsyncScope())
        {
            var dbContext = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            await dbContext.Database.EnsureCreatedAsync();
        }

        await AuthUserSeedService.EnsureSeedUsersAsync(serviceProvider, NullLogger.Instance);

        await using (var scope = serviceProvider.CreateAsyncScope())
        {
            var dbContext = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var common = await dbContext.SystemUsers.SingleAsync(user => user.Username == AuthUserSeedService.DefaultCommonUsername);
            dbContext.AuthUserRoles.RemoveRange(dbContext.AuthUserRoles.Where(link => link.UserId == common.Id));
            dbContext.AuthUserOrgUnits.RemoveRange(dbContext.AuthUserOrgUnits.Where(link => link.UserId == common.Id));
            dbContext.SystemUsers.Remove(common);
            await dbContext.SaveChangesAsync();
        }

        await AuthUserSeedService.EnsureSeedUsersAsync(serviceProvider, NullLogger.Instance);

        await using var verificationScope = serviceProvider.CreateAsyncScope();
        var verificationDbContext = verificationScope.ServiceProvider.GetRequiredService<AppDbContext>();
        (await verificationDbContext.SystemUsers.AnyAsync(user => user.Username == AuthUserSeedService.DefaultCommonUsername))
            .Should().BeFalse("管理员删除默认账号后，重启不应以配置口令重建");
    }

    private sealed class FakeHostEnvironment : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = Environments.Production;

        public string ApplicationName { get; set; } = "AcceptanceSpecSystem.Api.Tests";

        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;

        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }

    private sealed class DeterministicPermissionSeedCatalog : IAuthPermissionSeedCatalog
    {
        public IReadOnlyCollection<AuthPermissionSeedDefinition> GetSeeds() =>
        [
            new("page:test:index", "测试页面", PermissionType.Page, "test", "read", RoutePath: "/test")
        ];
    }

    private sealed class CollectingLogger : ILogger
    {
        public List<string> Messages { get; } = [];

        public IDisposable BeginScope<TState>(TState state) where TState : notnull
        {
            return NullScope.Instance;
        }

        public bool IsEnabled(LogLevel logLevel)
        {
            return true;
        }

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            Messages.Add(formatter(state, exception));
        }

        private sealed class NullScope : IDisposable
        {
            public static readonly NullScope Instance = new();

            public void Dispose()
            {
            }
        }
    }
}
