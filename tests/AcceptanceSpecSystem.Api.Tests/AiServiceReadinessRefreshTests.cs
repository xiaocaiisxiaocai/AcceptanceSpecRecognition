using AcceptanceSpecSystem.Api.Tests.Infrastructure;
using AcceptanceSpecSystem.Application.Contracts;
using AcceptanceSpecSystem.Application.Options;
using AcceptanceSpecSystem.Application.Services;
using AcceptanceSpecSystem.Data.Context;
using AcceptanceSpecSystem.Data.Entities;
using AcceptanceSpecSystem.Data.Repositories;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using CoreAiServicePurpose = AcceptanceSpecSystem.Core.AI.Models.AiServicePurpose;

namespace AcceptanceSpecSystem.Api.Tests;

/// <summary>
/// 已可用的 AI 服务不应因状态 TTL 到期而退回"检测中"（前端表现为反复重连），
/// 且单次失败不应立即判为不可用。
/// </summary>
public sealed class AiServiceReadinessRefreshTests
{
    private static readonly DateTimeOffset Start = DateTimeOffset.Parse("2026-12-12T00:00:00Z");

    [Fact]
    public async Task Selection_AfterStatusTtl_ShouldStayAvailableAndRefreshOnceInBackground()
    {
        await using var factory = new DeterministicReadinessApiWebApplicationFactory();
        var configId = await SeedEmbeddingConfigAsync(factory);
        var clock = new MutableClock(Start);
        var registry = CreateRegistry(clock);
        var scheduler = new RecordingScheduler();
        using var scope = factory.Services.CreateScope();
        var service = new AiServiceSelectionAppService(
            scope.ServiceProvider.GetRequiredService<IUnitOfWork>(),
            registry,
            scheduler);

        registry.ReportAvailable(configId, CoreAiServicePurpose.Embedding);
        (await service.GetSelectionAsync(AiServicePurpose.Embedding)).Status.Should().Be("available");
        scheduler.Count.Should().Be(0, "状态未到期时不应触发真实探测");

        clock.Advance(TimeSpan.FromSeconds(31));
        for (var i = 0; i < 5; i++)
        {
            (await service.GetSelectionAsync(AiServicePurpose.Embedding)).Status
                .Should().Be("available", "到期后应继续返回可用，而不是退回检测中");
        }

        scheduler.Count.Should().Be(1, "到期后只登记一次后台复检");

        registry.ReportAvailableIfCurrent(configId, CoreAiServicePurpose.Embedding, scheduler.LastGeneration);
        (await service.GetSelectionAsync(AiServicePurpose.Embedding)).Status.Should().Be("available");
        scheduler.Count.Should().Be(1, "复检成功后重新进入有效期");
    }

    [Fact]
    public void Registry_AvailableStatus_ShouldNotExpireButBecomeDueForRefresh()
    {
        var clock = new MutableClock(Start);
        var registry = CreateRegistry(clock);
        registry.ReportAvailable(1, CoreAiServicePurpose.Llm);
        registry.IsRefreshDue(registry.GetSnapshot(1, CoreAiServicePurpose.Llm)).Should().BeFalse();

        clock.Advance(TimeSpan.FromHours(6));

        var snapshot = registry.GetSnapshot(1, CoreAiServicePurpose.Llm);
        snapshot.State.Should().Be(AiServiceReadinessState.Available);
        registry.IsRefreshDue(snapshot).Should().BeTrue();
        registry.IsAvailable(1, CoreAiServicePurpose.Llm).Should().BeTrue();
        registry.TryBeginRefresh(1, CoreAiServicePurpose.Llm, out _).Should().BeTrue();
        registry.TryBeginRefresh(1, CoreAiServicePurpose.Llm, out _).Should().BeFalse("同一服务同时只允许一个复检");
    }

    [Fact]
    public void Registry_StaleRefreshTicket_ShouldAllowNewRefreshAfterCheckingTtl()
    {
        var clock = new MutableClock(Start);
        var registry = CreateRegistry(clock);
        registry.ReportAvailable(2, CoreAiServicePurpose.Llm);
        clock.Advance(TimeSpan.FromSeconds(31));
        registry.TryBeginRefresh(2, CoreAiServicePurpose.Llm, out _).Should().BeTrue();

        clock.Advance(TimeSpan.FromSeconds(41));

        registry.TryBeginRefresh(2, CoreAiServicePurpose.Llm, out _)
            .Should().BeTrue("复检登记超过检测 TTL 未回写时视为失效，允许重新复检");
    }

    [Fact]
    public void Registry_RequestConfirmation_ShouldScheduleRecheckWithoutCountingFailure()
    {
        var registry = CreateRegistry(new MutableClock(Start));
        registry.ReportAvailable(7, CoreAiServicePurpose.Llm);
        var generation = registry.GetSnapshot(7, CoreAiServicePurpose.Llm).Generation;

        // 超时等无法判断的失败：不计入连续失败，只请求一次确认探测。
        registry.RequestConfirmationIfCurrent(7, CoreAiServicePurpose.Llm, generation);
        registry.RequestConfirmationIfCurrent(7, CoreAiServicePurpose.Llm, generation);

        var snapshot = registry.GetSnapshot(7, CoreAiServicePurpose.Llm);
        snapshot.State.Should().Be(AiServiceReadinessState.Available);
        snapshot.ConsecutiveFailures.Should().Be(0);
        snapshot.NeedsConfirmation.Should().BeTrue();
        registry.IsRefreshDue(snapshot).Should().BeTrue();

        // 过期代次（配置已变更）的确认请求应被忽略。
        registry.ReportAvailable(8, CoreAiServicePurpose.Llm);
        var stale = registry.GetSnapshot(8, CoreAiServicePurpose.Llm).Generation;
        registry.Invalidate(8);
        registry.ReportAvailable(8, CoreAiServicePurpose.Llm);
        registry.RequestConfirmationIfCurrent(8, CoreAiServicePurpose.Llm, stale);
        registry.GetSnapshot(8, CoreAiServicePurpose.Llm).NeedsConfirmation.Should().BeFalse();
    }

    [Fact]
    public void Registry_PreviouslyAvailableService_ShouldNeedTwoConsecutiveFailuresBeforeUnavailable()
    {
        var registry = CreateRegistry(new MutableClock(Start));
        registry.ReportAvailable(3, CoreAiServicePurpose.Embedding);

        registry.ReportUnavailable(3, CoreAiServicePurpose.Embedding);
        var afterFirst = registry.GetSnapshot(3, CoreAiServicePurpose.Embedding);
        afterFirst.State.Should().Be(AiServiceReadinessState.Available);
        afterFirst.NeedsConfirmation.Should().BeTrue();
        afterFirst.ConsecutiveFailures.Should().Be(1);
        registry.CanAttempt(3, CoreAiServicePurpose.Embedding).Should().BeTrue("单次失败不应让匹配跳过该服务");
        registry.IsRefreshDue(afterFirst).Should().BeTrue("首次失败后应立即可被复检确认");

        registry.ReportUnavailable(3, CoreAiServicePurpose.Embedding);
        var afterSecond = registry.GetSnapshot(3, CoreAiServicePurpose.Embedding);
        afterSecond.State.Should().Be(AiServiceReadinessState.Unavailable);
        afterSecond.ConsecutiveFailures.Should().Be(2);
        registry.CanAttempt(3, CoreAiServicePurpose.Embedding).Should().BeFalse();
    }

    [Fact]
    public void Registry_SuccessBetweenFailures_ShouldResetConsecutiveFailures()
    {
        var registry = CreateRegistry(new MutableClock(Start));
        registry.ReportAvailable(4, CoreAiServicePurpose.Llm);
        registry.ReportUnavailable(4, CoreAiServicePurpose.Llm);
        registry.ReportAvailable(4, CoreAiServicePurpose.Llm);
        registry.ReportUnavailable(4, CoreAiServicePurpose.Llm);

        var snapshot = registry.GetSnapshot(4, CoreAiServicePurpose.Llm);
        snapshot.State.Should().Be(AiServiceReadinessState.Available);
        snapshot.ConsecutiveFailures.Should().Be(1);
    }

    [Fact]
    public void Registry_FailureBeforeAnySuccess_ShouldStillBeUnavailableImmediatelyAndExpire()
    {
        var clock = new MutableClock(Start);
        var registry = CreateRegistry(clock);
        registry.TryMarkChecking(5, CoreAiServicePurpose.Llm, out var generation).Should().BeTrue();

        registry.ReportUnavailableIfCurrent(5, CoreAiServicePurpose.Llm, generation);

        registry.GetSnapshot(5, CoreAiServicePurpose.Llm).State.Should().Be(AiServiceReadinessState.Unavailable);
        clock.Advance(TimeSpan.FromSeconds(31));
        registry.GetSnapshot(5, CoreAiServicePurpose.Llm).State
            .Should().Be(AiServiceReadinessState.Unknown, "不可用状态仍按 TTL 过期以便重新探测");
    }

    [Fact]
    public void Registry_ConfigurationInvalidation_ShouldClearAvailabilityFailuresAndRefreshTickets()
    {
        var clock = new MutableClock(Start);
        var registry = CreateRegistry(clock);
        registry.ReportAvailable(6, CoreAiServicePurpose.Llm);
        registry.ReportUnavailable(6, CoreAiServicePurpose.Llm);
        registry.TryBeginRefresh(6, CoreAiServicePurpose.Llm, out var staleGeneration).Should().BeTrue();

        registry.Invalidate(6);
        registry.ReportAvailableIfCurrent(6, CoreAiServicePurpose.Llm, staleGeneration);

        registry.GetSnapshot(6, CoreAiServicePurpose.Llm).State.Should().Be(AiServiceReadinessState.Unknown);
        registry.TryMarkChecking(6, CoreAiServicePurpose.Llm, out _).Should().BeTrue();
    }

    private static AiServiceReadinessRegistry CreateRegistry(TimeProvider clock) =>
        new(clock, Microsoft.Extensions.Options.Options.Create(new AiServiceReadinessOptions
        {
            StatusTtlSeconds = 30,
            AvailableRefreshSeconds = 30,
            ProbeTimeoutSeconds = 20
        }));

    private static async Task<int> SeedEmbeddingConfigAsync(ApiWebApplicationFactory factory)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var entity = new AiServiceConfig
        {
            Name = $"refresh-{Guid.NewGuid():N}",
            ServiceType = AiServiceType.OpenAI,
            Purpose = AiServicePurpose.Embedding,
            Priority = 1,
            Endpoint = "https://example.invalid/v1",
            ApiKey = "secret",
            EmbeddingModel = "embedding-refresh",
            CreatedAt = DateTime.UtcNow
        };
        db.AiServiceConfigs.Add(entity);
        await db.SaveChangesAsync();
        return entity.Id;
    }

    private sealed class RecordingScheduler : IAiServiceReadinessProbeScheduler
    {
        public int Count { get; private set; }
        public long LastGeneration { get; private set; }

        public void RequestProbe(AiServiceProbeConfig config, CoreAiServicePurpose purpose, long generation)
        {
            Count++;
            LastGeneration = generation;
        }
    }

    private sealed class MutableClock(DateTimeOffset now) : TimeProvider
    {
        private DateTimeOffset _now = now;

        public override DateTimeOffset GetUtcNow() => _now;

        public void Advance(TimeSpan duration) => _now = _now.Add(duration);
    }
}
