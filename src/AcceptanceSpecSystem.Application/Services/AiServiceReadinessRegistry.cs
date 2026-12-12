using System.Collections.Concurrent;
using AcceptanceSpecSystem.Application.Options;
using AcceptanceSpecSystem.Core.AI.SemanticKernel;
using Microsoft.Extensions.Options;
using CoreAiServicePurpose = AcceptanceSpecSystem.Core.AI.Models.AiServicePurpose;

namespace AcceptanceSpecSystem.Application.Services;

public enum AiServiceReadinessState
{
    Unknown,
    Checking,
    Available,
    Unavailable
}

/// <summary>
/// 某服务某用途的运行状态快照。
/// </summary>
/// <param name="ServiceId">AI 服务配置 ID。</param>
/// <param name="Purpose">用途（LLM / Embedding）。</param>
/// <param name="State">当前状态。</param>
/// <param name="CheckedAt">最近一次得出该状态的时间（可用即最近一次成功）。</param>
/// <param name="ExpiresAt">状态过期时间；可用状态不过期，到期复检由 CheckedAt 与 TTL 决定。</param>
/// <param name="Message">面向客户端的状态说明（不含外部异常正文）。</param>
/// <param name="Generation">配置代次，配置变更后旧代次的结果作废。</param>
/// <param name="ConsecutiveFailures">自上次成功以来的连续失败次数。</param>
/// <param name="NeedsConfirmation">曾可用的服务出现首次失败，待后台复检确认。</param>
public sealed record AiServiceReadinessSnapshot(
    int ServiceId,
    CoreAiServicePurpose Purpose,
    AiServiceReadinessState State,
    DateTime? CheckedAt,
    DateTime ExpiresAt,
    string Message,
    long Generation,
    int ConsecutiveFailures = 0,
    bool NeedsConfirmation = false);

/// <summary>
/// 进程内、按服务和用途隔离的运行状态注册表。
/// <para>
/// 已确认可用的服务不随时间过期：超过 <see cref="AiServiceReadinessOptions.AvailableRefreshSeconds"/> 后仅标记为
/// "到期待复检"，查询方继续得到可用并在后台静默复检，避免界面在可用与检测中之间反复跳动。
/// 曾可用的服务首次失败只标记待确认并保持可用，连续两次失败才判为不可用；任何一次成功都会清零。
/// 不可用与检测中状态仍按短期 TTL 过期，以便重新探测。
/// </para>
/// </summary>
public sealed class AiServiceReadinessRegistry : IAiServiceRuntimeStatusReporter, IAiServiceRuntimeAvailability
{
    private readonly ConcurrentDictionary<ReadinessKey, AiServiceReadinessSnapshot> _entries = new();
    private readonly ConcurrentDictionary<int, long> _serviceGenerations = new();
    private readonly ConcurrentDictionary<ReadinessKey, RefreshTicket> _refreshing = new();
    private readonly object _terminalGate = new();

    /// <summary>
    /// 曾可用的服务连续失败达到该次数才判为不可用。
    /// </summary>
    public const int FailuresBeforeUnavailable = 2;
    private readonly TimeProvider _timeProvider;
    private readonly TimeSpan _statusTtl;
    private readonly TimeSpan _availableRefreshInterval;
    private readonly TimeSpan _checkingTtl;
    private long _configurationVersion;

    public AiServiceReadinessRegistry(
        TimeProvider timeProvider,
        IOptions<AiServiceReadinessOptions> options)
    {
        _timeProvider = timeProvider;
        _statusTtl = TimeSpan.FromSeconds(Math.Clamp(options.Value.StatusTtlSeconds, 1, 3600));
        _availableRefreshInterval = TimeSpan.FromSeconds(
            Math.Clamp(options.Value.AvailableRefreshSeconds, 1, 86400));
        _checkingTtl = TimeSpan.FromSeconds(Math.Clamp(options.Value.ProbeTimeoutSeconds * 2, 2, 600));
    }

    public AiServiceReadinessSnapshot GetSnapshot(int serviceId, CoreAiServicePurpose purpose)
    {
        var key = new ReadinessKey(serviceId, purpose);
        if (!_entries.TryGetValue(key, out var snapshot))
            return Unknown(serviceId, purpose);

        if (snapshot.Generation != CaptureGeneration(serviceId))
        {
            _entries.TryRemove(new KeyValuePair<ReadinessKey, AiServiceReadinessSnapshot>(key, snapshot));
            return Unknown(serviceId, purpose);
        }

        if (snapshot.ExpiresAt > _timeProvider.GetUtcNow().UtcDateTime)
            return snapshot;

        _entries.TryRemove(new KeyValuePair<ReadinessKey, AiServiceReadinessSnapshot>(key, snapshot));
        return Unknown(serviceId, purpose);
    }

    public bool TryMarkChecking(
        int serviceId,
        CoreAiServicePurpose purpose,
        out long generation)
    {
        generation = CaptureGeneration(serviceId);
        var key = new ReadinessKey(serviceId, purpose);
        while (true)
        {
            var current = GetSnapshot(serviceId, purpose);
            if (current.State != AiServiceReadinessState.Unknown)
                return false;

            var now = _timeProvider.GetUtcNow().UtcDateTime;
            var next = new AiServiceReadinessSnapshot(
                serviceId,
                purpose,
                AiServiceReadinessState.Checking,
                null,
                now.Add(_checkingTtl),
                "正在检测 AI 服务可用性",
                generation);
            if (_entries.TryAdd(key, next))
            {
                if (generation == CaptureGeneration(serviceId))
                    return true;

                _entries.TryRemove(new KeyValuePair<ReadinessKey, AiServiceReadinessSnapshot>(key, next));
                return false;
            }
        }
    }

    public bool TryMarkChecking(int serviceId, CoreAiServicePurpose purpose) =>
        TryMarkChecking(serviceId, purpose, out _);

    /// <summary>
    /// 可用状态是否已到期需要复检（超过状态 TTL，或首次失败后待确认）。
    /// </summary>
    public bool IsRefreshDue(AiServiceReadinessSnapshot snapshot) =>
        snapshot.State == AiServiceReadinessState.Available &&
        (snapshot.NeedsConfirmation ||
         snapshot.CheckedAt is null ||
         _timeProvider.GetUtcNow().UtcDateTime >= snapshot.CheckedAt.Value.Add(_availableRefreshInterval));

    /// <summary>
    /// 为到期的可用状态登记一次后台复检；同一服务/用途同时只允许一个复检。
    /// 复检期间状态保持可用，结果通过 Report*IfCurrent 回写。
    /// </summary>
    public bool TryBeginRefresh(int serviceId, CoreAiServicePurpose purpose, out long generation)
    {
        generation = CaptureGeneration(serviceId);
        if (!IsRefreshDue(GetSnapshot(serviceId, purpose)))
            return false;

        var key = new ReadinessKey(serviceId, purpose);
        var now = _timeProvider.GetUtcNow().UtcDateTime;
        var ticket = new RefreshTicket(generation, now);
        while (true)
        {
            if (_refreshing.TryGetValue(key, out var existing))
            {
                // 复检结果总会回写或被重置；超过检测 TTL 仍未结束的登记视为失效，允许重新复检。
                if (existing.Generation == generation && now - existing.StartedAt < _checkingTtl)
                    return false;
                if (!_refreshing.TryUpdate(key, ticket, existing))
                    continue;
            }
            else if (!_refreshing.TryAdd(key, ticket))
            {
                continue;
            }

            if (generation == CaptureGeneration(serviceId))
                return true;

            _refreshing.TryRemove(new KeyValuePair<ReadinessKey, RefreshTicket>(key, ticket));
            return false;
        }
    }

    public bool ResetCheckingIfCurrent(
        int serviceId,
        CoreAiServicePurpose purpose,
        long expectedGeneration)
    {
        if (expectedGeneration != CaptureGeneration(serviceId))
            return false;

        var key = new ReadinessKey(serviceId, purpose);
        EndRefresh(key, expectedGeneration);
        while (_entries.TryGetValue(key, out var snapshot))
        {
            if (snapshot.Generation != expectedGeneration ||
                snapshot.State != AiServiceReadinessState.Checking)
            {
                return false;
            }

            if (_entries.TryRemove(
                    new KeyValuePair<ReadinessKey, AiServiceReadinessSnapshot>(key, snapshot)))
            {
                return true;
            }
        }

        return false;
    }

    public long CaptureGeneration(int serviceId) =>
        _serviceGenerations.GetOrAdd(serviceId, 0);

    public void ReportAvailable(int serviceId, CoreAiServicePurpose purpose) =>
        RecordOutcome(serviceId, purpose, succeeded: true, CaptureGeneration(serviceId));

    public void ReportUnavailable(int serviceId, CoreAiServicePurpose purpose, string? message = null) =>
        // 外部异常正文不得进入面向客户端的 readiness 缓存，message 仅为接口兼容保留。
        RecordOutcome(serviceId, purpose, succeeded: false, CaptureGeneration(serviceId));

    public void ReportAvailableIfCurrent(
        int serviceId,
        CoreAiServicePurpose purpose,
        long expectedGeneration) =>
        RecordOutcome(serviceId, purpose, succeeded: true, expectedGeneration);

    public void ReportUnavailableIfCurrent(
        int serviceId,
        CoreAiServicePurpose purpose,
        long expectedGeneration,
        string? message = null) =>
        RecordOutcome(serviceId, purpose, succeeded: false, expectedGeneration);

    /// <summary>
    /// 调用失败但无法判断服务是否可用：可用状态标记待确认（不计入连续失败），由下一次查询触发复检裁决；
    /// 其他状态不变。
    /// </summary>
    public void RequestConfirmationIfCurrent(
        int serviceId,
        CoreAiServicePurpose purpose,
        long expectedGeneration)
    {
        lock (_terminalGate)
        {
            if (expectedGeneration != CaptureGeneration(serviceId))
                return;

            var current = GetSnapshot(serviceId, purpose);
            if (current.State != AiServiceReadinessState.Available || current.NeedsConfirmation)
                return;

            _entries[new ReadinessKey(serviceId, purpose)] = current with { NeedsConfirmation = true };
        }
    }

    public bool IsAvailable(int serviceId, CoreAiServicePurpose purpose) =>
        GetSnapshot(serviceId, purpose).State == AiServiceReadinessState.Available;

    public bool CanAttempt(int serviceId, CoreAiServicePurpose purpose) =>
        GetSnapshot(serviceId, purpose).State != AiServiceReadinessState.Unavailable;

    public long ConfigurationVersion => Interlocked.Read(ref _configurationVersion);

    public void Invalidate(int serviceId)
    {
        Interlocked.Increment(ref _configurationVersion);
        _serviceGenerations.AddOrUpdate(serviceId, 1, static (_, generation) => generation + 1);
        foreach (var key in _entries.Keys.Where(key => key.ServiceId == serviceId))
            _entries.TryRemove(key, out _);
        foreach (var key in _refreshing.Keys.Where(key => key.ServiceId == serviceId))
            _refreshing.TryRemove(key, out _);
    }

    public IReadOnlyList<AiServiceReadinessSnapshot> GetCurrentSnapshots()
    {
        return _entries.Keys
            .Select(key => GetSnapshot(key.ServiceId, key.Purpose))
            .Where(snapshot => snapshot.State != AiServiceReadinessState.Unknown)
            .OrderBy(snapshot => snapshot.ServiceId)
            .ThenBy(snapshot => snapshot.Purpose)
            .ToList();
    }

    private void RecordOutcome(
        int serviceId,
        CoreAiServicePurpose purpose,
        bool succeeded,
        long expectedGeneration)
    {
        var key = new ReadinessKey(serviceId, purpose);
        lock (_terminalGate)
        {
            if (expectedGeneration != CaptureGeneration(serviceId))
                return;

            EndRefresh(key, expectedGeneration);
            var now = _timeProvider.GetUtcNow().UtcDateTime;
            if (succeeded)
            {
                // 可用状态不随时间过期，到期后由 IsRefreshDue 触发后台复检。
                _entries[key] = new AiServiceReadinessSnapshot(
                    serviceId,
                    purpose,
                    AiServiceReadinessState.Available,
                    now,
                    DateTime.MaxValue,
                    "AI 服务当前可用",
                    expectedGeneration);
                return;
            }

            var current = GetSnapshot(serviceId, purpose);
            var failures = current.State is AiServiceReadinessState.Available or AiServiceReadinessState.Unavailable
                ? current.ConsecutiveFailures + 1
                : FailuresBeforeUnavailable;
            if (current.State == AiServiceReadinessState.Available && failures < FailuresBeforeUnavailable)
            {
                // 曾可用的服务首次失败：保持可用并标记待确认，由复检或下一次真实调用决定是否判为不可用。
                _entries[key] = current with
                {
                    ConsecutiveFailures = failures,
                    NeedsConfirmation = true
                };
                return;
            }

            _entries[key] = new AiServiceReadinessSnapshot(
                serviceId,
                purpose,
                AiServiceReadinessState.Unavailable,
                now,
                now.Add(_statusTtl),
                "AI 服务暂时不可用，请稍后重试或检查配置",
                expectedGeneration,
                failures);
        }
    }

    private void EndRefresh(ReadinessKey key, long generation)
    {
        if (_refreshing.TryGetValue(key, out var ticket) && ticket.Generation <= generation)
            _refreshing.TryRemove(new KeyValuePair<ReadinessKey, RefreshTicket>(key, ticket));
    }

    private AiServiceReadinessSnapshot Unknown(int serviceId, CoreAiServicePurpose purpose)
    {
        var now = _timeProvider.GetUtcNow().UtcDateTime;
        return new AiServiceReadinessSnapshot(
            serviceId,
            purpose,
            AiServiceReadinessState.Unknown,
            null,
            now,
            "尚未检测 AI 服务可用性",
            CaptureGeneration(serviceId));
    }

    private sealed record ReadinessKey(int ServiceId, CoreAiServicePurpose Purpose);

    private sealed record RefreshTicket(long Generation, DateTime StartedAt);
}
