using Microsoft.Extensions.Hosting;

namespace AcceptanceSpecSystem.Api.Services;

/// <summary>
/// 迁移就绪网关：存在未批准的受控迁移（<see cref="MigrationReadinessState.IsReady"/> 为 false）时，
/// 数据库仍是旧 schema，后台任务若照常启动会反复访问缺失的表/列并刷错误日志，
/// 因此在未就绪时整体不启动内部后台服务。
/// </summary>
/// <typeparam name="THostedService">被包装的后台服务类型。</typeparam>
public sealed class MigrationGatedHostedService<THostedService> : IHostedService, IDisposable
    where THostedService : class, IHostedService
{
    private readonly IServiceProvider _serviceProvider;
    private readonly MigrationReadinessState _readinessState;
    private readonly ILogger<MigrationGatedHostedService<THostedService>> _logger;
    private THostedService? _inner;

    public MigrationGatedHostedService(
        IServiceProvider serviceProvider,
        MigrationReadinessState readinessState,
        ILogger<MigrationGatedHostedService<THostedService>> logger)
    {
        _serviceProvider = serviceProvider;
        _readinessState = readinessState;
        _logger = logger;
    }

    public Task StartAsync(CancellationToken cancellationToken)
    {
        if (!_readinessState.IsReady)
        {
            _logger.LogWarning(
                "数据库迁移未就绪，已跳过后台服务启动: {Service}",
                typeof(THostedService).Name);
            return Task.CompletedTask;
        }

        _inner = ActivatorUtilities.CreateInstance<THostedService>(_serviceProvider);
        return _inner.StartAsync(cancellationToken);
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        return _inner?.StopAsync(cancellationToken) ?? Task.CompletedTask;
    }

    public void Dispose()
    {
        (_inner as IDisposable)?.Dispose();
    }
}
