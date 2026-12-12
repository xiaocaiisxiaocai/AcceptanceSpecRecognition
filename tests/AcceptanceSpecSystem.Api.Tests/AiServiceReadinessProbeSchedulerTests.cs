using AcceptanceSpecSystem.Api.Services;
using AcceptanceSpecSystem.Application.Contracts;
using AcceptanceSpecSystem.Application.Options;
using AcceptanceSpecSystem.Application.Services;
using AcceptanceSpecSystem.Core.AI.SemanticKernel;
using FluentAssertions;
using System.Net;
using System.Text;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.SemanticKernel;
using Microsoft.SemanticKernel.ChatCompletion;
using Microsoft.SemanticKernel.Connectors.OpenAI;
using CoreAiServiceConfig = AcceptanceSpecSystem.Core.AI.Models.AiServiceConfigModel;
using CoreAiServicePurpose = AcceptanceSpecSystem.Core.AI.Models.AiServicePurpose;
using DataAiServicePurpose = AcceptanceSpecSystem.Data.Entities.AiServicePurpose;
using DataAiServiceType = AcceptanceSpecSystem.Data.Entities.AiServiceType;

namespace AcceptanceSpecSystem.Api.Tests;

public sealed class AiServiceReadinessProbeSchedulerTests
{
    [Fact]
    public async Task RequestProbe_WhenWorkersAndQueueAreFull_ShouldLeaveOverflowRetryable()
    {
        var options = Microsoft.Extensions.Options.Options.Create(new AiServiceReadinessOptions
        {
            MaxConcurrentProbes = 1,
            ProbeTimeoutSeconds = 30,
            StatusTtlSeconds = 60,
            AvailableRefreshSeconds = 60
        });
        var registry = new AiServiceReadinessRegistry(TimeProvider.System, options);
        var chat = new BlockingChatCompletionService();
        var lifetime = new TestHostApplicationLifetime();
        await using var scheduler = new AiServiceReadinessProbeScheduler(
            registry,
            new BlockingSemanticKernelServiceFactory(chat),
            new StubSafeAiHttpClientFactory(),
            lifetime,
            options,
            NullLogger<AiServiceReadinessProbeScheduler>.Instance);
        await scheduler.StartAsync(CancellationToken.None);

        RequestProbe(1);
        await chat.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        for (var serviceId = 2; serviceId <= 20; serviceId++)
        {
            RequestProbe(serviceId);
        }

        Enumerable.Range(1, 20)
            .Count(serviceId => registry.GetSnapshot(serviceId, CoreAiServicePurpose.Llm).State ==
                                AiServiceReadinessState.Checking)
            .Should().Be(5, "一个工作线程加四个有界队列槽位只能接纳五个探测");
        Enumerable.Range(1, 20)
            .Count(serviceId => registry.GetSnapshot(serviceId, CoreAiServicePurpose.Llm).State ==
                                AiServiceReadinessState.Unknown)
            .Should().Be(15, "调度拥塞不是服务故障，溢出的探测必须保持可重试");
        registry.TryMarkChecking(20, CoreAiServicePurpose.Llm, out var retryGeneration)
            .Should().BeTrue();
        registry.ResetCheckingIfCurrent(20, CoreAiServicePurpose.Llm, retryGeneration)
            .Should().BeTrue();
        chat.MaxConcurrentCalls.Should().Be(1);

        await scheduler.StopAsync(CancellationToken.None);
        return;

        void RequestProbe(int serviceId)
        {
            registry.TryMarkChecking(serviceId, CoreAiServicePurpose.Llm, out var generation)
                .Should().BeTrue();
            scheduler.RequestProbe(CreateConfig(serviceId), CoreAiServicePurpose.Llm, generation);
        }
    }

    [Fact]
    public async Task StopAsync_RacingWithProbeRequests_ShouldCompleteAndClearCheckingStates()
    {
        var options = Microsoft.Extensions.Options.Options.Create(new AiServiceReadinessOptions
        {
            MaxConcurrentProbes = 1,
            ProbeTimeoutSeconds = 30,
            StatusTtlSeconds = 60,
            AvailableRefreshSeconds = 60
        });
        var registry = new AiServiceReadinessRegistry(TimeProvider.System, options);
        var lifetime = new TestHostApplicationLifetime();
        await using var scheduler = new AiServiceReadinessProbeScheduler(
            registry,
            new BlockingSemanticKernelServiceFactory(new BlockingChatCompletionService()),
            new StubSafeAiHttpClientFactory(),
            lifetime,
            options,
            NullLogger<AiServiceReadinessProbeScheduler>.Instance);
        await scheduler.StartAsync(CancellationToken.None);

        var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var requestTasks = Enumerable.Range(1, 64)
            .Select(serviceId => Task.Run(async () =>
            {
                await start.Task;
                if (registry.TryMarkChecking(
                        serviceId,
                        CoreAiServicePurpose.Llm,
                        out var generation))
                {
                    scheduler.RequestProbe(
                        CreateConfig(serviceId),
                        CoreAiServicePurpose.Llm,
                        generation);
                }
            }))
            .ToArray();
        var stopTask = Task.Run(async () =>
        {
            await start.Task;
            await scheduler.StopAsync(CancellationToken.None);
        });

        start.TrySetResult();
        await Task.WhenAll(requestTasks.Append(stopTask)).WaitAsync(TimeSpan.FromSeconds(10));

        Enumerable.Range(1, 64)
            .Select(serviceId => registry.GetSnapshot(serviceId, CoreAiServicePurpose.Llm).State)
            .Should().OnlyContain(state => state != AiServiceReadinessState.Checking);
    }

    [Fact]
    public async Task RequestProbe_ForOllamaLlm_ShouldRequireModelListAndRealGeneration()
    {
        var options = Microsoft.Extensions.Options.Options.Create(new AiServiceReadinessOptions
        {
            MaxConcurrentProbes = 1,
            ProbeTimeoutSeconds = 2,
            StatusTtlSeconds = 60,
            AvailableRefreshSeconds = 60
        });
        var registry = new AiServiceReadinessRegistry(TimeProvider.System, options);
        var chat = new RecordingChatCompletionService();
        var lifetime = new TestHostApplicationLifetime();
        var safeClientFactory = new StubSafeAiHttpClientFactory(
            "{\"models\":[{\"name\":\"qwen2.5:14b\"}]}");
        await using var scheduler = new AiServiceReadinessProbeScheduler(
            registry,
            new BlockingSemanticKernelServiceFactory(chat),
            safeClientFactory,
            lifetime,
            options,
            NullLogger<AiServiceReadinessProbeScheduler>.Instance);
        await scheduler.StartAsync(CancellationToken.None);

        registry.TryMarkChecking(101, CoreAiServicePurpose.Llm, out var generation)
            .Should().BeTrue();
        scheduler.RequestProbe(CreateOllamaConfig(101), CoreAiServicePurpose.Llm, generation);

        await WaitForStateAsync(registry, 101, AiServiceReadinessState.Available);
        chat.CallCount.Should().Be(1, "模型可见后仍必须完成最小真实调用才能报告 available");
        chat.LastUserMessage.Should().Be("ping");
        safeClientFactory.Calls.Should().ContainSingle();
        safeClientFactory.Calls[0].ServiceType.Should().Be(
            AcceptanceSpecSystem.Core.AI.Models.AiServiceType.Ollama);
        safeClientFactory.Calls[0].Endpoint.Should().Be("http://192.168.1.20:11434");
    }

    [Fact]
    public async Task RequestProbe_ForOllamaEmbedding_ShouldRequireNonEmptyRealVector()
    {
        var options = Microsoft.Extensions.Options.Options.Create(new AiServiceReadinessOptions
        {
            MaxConcurrentProbes = 1,
            ProbeTimeoutSeconds = 2,
            StatusTtlSeconds = 60,
            AvailableRefreshSeconds = 60
        });
        var registry = new AiServiceReadinessRegistry(TimeProvider.System, options);
        var embedding = new RecordingEmbeddingGenerator([0.1f, 0.2f, 0.3f]);
        var lifetime = new TestHostApplicationLifetime();
        var safeClientFactory = new StubSafeAiHttpClientFactory(
            "{\"models\":[{\"name\":\"qwen3-embedding:4b-q4_K_M\"}]}");
        await using var scheduler = new AiServiceReadinessProbeScheduler(
            registry,
            new BlockingSemanticKernelServiceFactory(
                new RecordingChatCompletionService(),
                embedding),
            safeClientFactory,
            lifetime,
            options,
            NullLogger<AiServiceReadinessProbeScheduler>.Instance);
        await scheduler.StartAsync(CancellationToken.None);

        registry.TryMarkChecking(103, CoreAiServicePurpose.Embedding, out var generation)
            .Should().BeTrue();
        scheduler.RequestProbe(
            CreateOllamaEmbeddingConfig(103),
            CoreAiServicePurpose.Embedding,
            generation);

        await WaitForStateAsync(
            registry,
            103,
            AiServiceReadinessState.Available,
            CoreAiServicePurpose.Embedding);
        embedding.CallCount.Should().Be(1);
        embedding.LastInput.Should().Be("ping");
    }

    [Fact]
    public async Task RequestProbe_ForOllamaLlmWithoutConfiguredModel_ShouldReportUnavailable()
    {
        var options = Microsoft.Extensions.Options.Options.Create(new AiServiceReadinessOptions
        {
            MaxConcurrentProbes = 1,
            ProbeTimeoutSeconds = 2,
            StatusTtlSeconds = 60,
            AvailableRefreshSeconds = 60
        });
        var registry = new AiServiceReadinessRegistry(TimeProvider.System, options);
        var lifetime = new TestHostApplicationLifetime();
        await using var scheduler = new AiServiceReadinessProbeScheduler(
            registry,
            new BlockingSemanticKernelServiceFactory(new BlockingChatCompletionService()),
            new StubSafeAiHttpClientFactory("{\"models\":[{\"name\":\"another-model\"}]}"),
            lifetime,
            options,
            NullLogger<AiServiceReadinessProbeScheduler>.Instance);
        await scheduler.StartAsync(CancellationToken.None);

        registry.TryMarkChecking(102, CoreAiServicePurpose.Llm, out var generation)
            .Should().BeTrue();
        scheduler.RequestProbe(CreateOllamaConfig(102), CoreAiServicePurpose.Llm, generation);

        await WaitForStateAsync(registry, 102, AiServiceReadinessState.Unavailable);
    }

    [Fact]
    public async Task RefreshProbe_WhenPreviouslyAvailableServiceFailsOnce_ShouldConfirmAndStayAvailable()
    {
        var (registry, clock, options) = CreateRefreshRegistry();
        var chat = new ScriptedChatCompletionService(false, true);
        await using var scheduler = CreateScheduler(registry, chat, options);
        await scheduler.StartAsync(CancellationToken.None);

        registry.ReportAvailable(301, CoreAiServicePurpose.Llm);
        clock.Advance(TimeSpan.FromSeconds(61));
        registry.TryBeginRefresh(301, CoreAiServicePurpose.Llm, out var generation).Should().BeTrue();
        scheduler.RequestProbe(CreateConfig(301), CoreAiServicePurpose.Llm, generation);

        await chat.WaitForCallsAsync(2);
        await WaitForAsync(() => !registry.IsRefreshDue(registry.GetSnapshot(301, CoreAiServicePurpose.Llm)));

        var snapshot = registry.GetSnapshot(301, CoreAiServicePurpose.Llm);
        snapshot.State.Should().Be(AiServiceReadinessState.Available, "单次复检失败只触发确认，确认成功后保持可用");
        snapshot.ConsecutiveFailures.Should().Be(0);
        snapshot.NeedsConfirmation.Should().BeFalse();
        chat.CallCount.Should().Be(2);
        await scheduler.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task RefreshProbe_WhenPreviouslyAvailableServiceFailsTwice_ShouldBecomeUnavailableWithoutRetryLoop()
    {
        var (registry, clock, options) = CreateRefreshRegistry();
        var chat = new ScriptedChatCompletionService(false, false, false);
        await using var scheduler = CreateScheduler(registry, chat, options);
        await scheduler.StartAsync(CancellationToken.None);

        registry.ReportAvailable(302, CoreAiServicePurpose.Llm);
        clock.Advance(TimeSpan.FromSeconds(61));
        registry.TryBeginRefresh(302, CoreAiServicePurpose.Llm, out var generation).Should().BeTrue();
        scheduler.RequestProbe(CreateConfig(302), CoreAiServicePurpose.Llm, generation);

        await WaitForStateAsync(registry, 302, AiServiceReadinessState.Unavailable);
        await Task.Delay(200);

        chat.CallCount.Should().Be(2, "确认探测失败后不再继续排队重试");
        registry.CanAttempt(302, CoreAiServicePurpose.Llm).Should().BeFalse();
        await scheduler.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task LlmProbe_ShouldLimitOutputToOneToken()
    {
        var (registry, _, options) = CreateRefreshRegistry();
        var chat = new SettingsRecordingChatCompletionService(rejectLimitedRequest: false);
        await using var scheduler = CreateScheduler(registry, chat, options);
        await scheduler.StartAsync(CancellationToken.None);

        registry.TryMarkChecking(401, CoreAiServicePurpose.Llm, out var generation).Should().BeTrue();
        scheduler.RequestProbe(CreateConfig(401), CoreAiServicePurpose.Llm, generation);

        await WaitForStateAsync(registry, 401, AiServiceReadinessState.Available);
        chat.Settings.Should().ContainSingle();
        chat.Settings[0].Should().BeOfType<OpenAIPromptExecutionSettings>()
            .Which.MaxTokens.Should().Be(1);
        await scheduler.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task LlmProbe_WhenOutputLimitRejected_ShouldFallbackToUnlimitedProbe()
    {
        var (registry, _, options) = CreateRefreshRegistry();
        var chat = new SettingsRecordingChatCompletionService(rejectLimitedRequest: true);
        await using var scheduler = CreateScheduler(registry, chat, options);
        await scheduler.StartAsync(CancellationToken.None);

        registry.TryMarkChecking(402, CoreAiServicePurpose.Llm, out var generation).Should().BeTrue();
        scheduler.RequestProbe(CreateConfig(402), CoreAiServicePurpose.Llm, generation);

        await WaitForStateAsync(registry, 402, AiServiceReadinessState.Available);
        chat.Settings.Should().HaveCount(2, "输出上限被拒绝（400）时退回一次不限输出的探测");
        chat.Settings[1].Should().BeNull();
        await scheduler.StopAsync(CancellationToken.None);
    }

    private static (AiServiceReadinessRegistry Registry, MutableClock Clock, IOptions<AiServiceReadinessOptions> Options)
        CreateRefreshRegistry()
    {
        var options = Microsoft.Extensions.Options.Options.Create(new AiServiceReadinessOptions
        {
            MaxConcurrentProbes = 1,
            ProbeTimeoutSeconds = 5,
            StatusTtlSeconds = 60,
            AvailableRefreshSeconds = 60
        });
        var clock = new MutableClock(DateTimeOffset.Parse("2026-12-12T00:00:00Z"));
        return (new AiServiceReadinessRegistry(clock, options), clock, options);
    }

    private static AiServiceReadinessProbeScheduler CreateScheduler(
        AiServiceReadinessRegistry registry,
        IChatCompletionService chat,
        IOptions<AiServiceReadinessOptions> options) =>
        new(
            registry,
            new BlockingSemanticKernelServiceFactory(chat),
            new StubSafeAiHttpClientFactory(),
            new TestHostApplicationLifetime(),
            options,
            NullLogger<AiServiceReadinessProbeScheduler>.Instance);

    private static async Task WaitForAsync(Func<bool> condition)
    {
        var timeoutAt = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < timeoutAt && !condition())
            await Task.Delay(20);
        condition().Should().BeTrue();
    }

    private static AiServiceProbeConfig CreateConfig(int serviceId) => new(
        serviceId,
        $"probe-{serviceId}",
        DataAiServiceType.OpenAI,
        DataAiServicePurpose.Llm,
        0,
        "secret",
        "https://example.invalid/v1",
        null,
        "test-model",
        false,
        false,
        DateTime.UtcNow,
        null);

    private static AiServiceProbeConfig CreateOllamaConfig(int serviceId) => new(
        serviceId,
        $"ollama-{serviceId}",
        DataAiServiceType.Ollama,
        DataAiServicePurpose.Llm,
        0,
        null,
        "http://192.168.1.20:11434/api",
        null,
        "qwen2.5:14b",
        true,
        false,
        DateTime.UtcNow,
        null);

    private static AiServiceProbeConfig CreateOllamaEmbeddingConfig(int serviceId) => new(
        serviceId,
        $"ollama-embedding-{serviceId}",
        DataAiServiceType.Ollama,
        DataAiServicePurpose.Embedding,
        0,
        null,
        "http://192.168.1.20:11434/api",
        "qwen3-embedding:4b-q4_K_M",
        null,
        false,
        false,
        DateTime.UtcNow,
        null);

    private static async Task WaitForStateAsync(
        AiServiceReadinessRegistry registry,
        int serviceId,
        AiServiceReadinessState expected,
        CoreAiServicePurpose purpose = CoreAiServicePurpose.Llm)
    {
        var timeoutAt = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < timeoutAt)
        {
            if (registry.GetSnapshot(serviceId, purpose).State == expected)
                return;
            await Task.Delay(20);
        }

        registry.GetSnapshot(serviceId, purpose).State.Should().Be(expected);
    }

    private sealed class StubSafeAiHttpClientFactory(string modelsJson = "{\"models\":[]}")
        : ISafeAiHttpClientFactory
    {
        public List<(AcceptanceSpecSystem.Core.AI.Models.AiServiceType ServiceType, string Endpoint)> Calls { get; } = [];

        public HttpClient CreateClient(
            AcceptanceSpecSystem.Core.AI.Models.AiServiceType serviceType,
            string endpoint,
            TimeSpan? timeout = null)
        {
            Calls.Add((serviceType, endpoint));
            return new HttpClient(new StubHandler(modelsJson));
        }

        private sealed class StubHandler(string modelsJson) : HttpMessageHandler
        {
            protected override Task<HttpResponseMessage> SendAsync(
                HttpRequestMessage request,
                CancellationToken cancellationToken)
            {
                request.RequestUri!.AbsolutePath.Should().Be("/api/tags");
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(modelsJson, Encoding.UTF8, "application/json")
                });
            }
        }
    }

    private sealed class BlockingSemanticKernelServiceFactory(
        IChatCompletionService chat,
        IEmbeddingGenerator<string, Embedding<float>>? embedding = null)
        : ISemanticKernelServiceFactory
    {
        public IChatCompletionService CreateChatCompletionService(CoreAiServiceConfig config) => chat;

        public IEmbeddingGenerator<string, Embedding<float>> CreateEmbeddingGenerator(CoreAiServiceConfig config) =>
            embedding ?? throw new NotSupportedException();
    }

    private sealed class RecordingChatCompletionService : IChatCompletionService
    {
        public int CallCount { get; private set; }
        public string? LastUserMessage { get; private set; }
        public IReadOnlyDictionary<string, object?> Attributes { get; } =
            new Dictionary<string, object?>();

        public Task<IReadOnlyList<ChatMessageContent>> GetChatMessageContentsAsync(
            ChatHistory chatHistory,
            PromptExecutionSettings? executionSettings = null,
            Kernel? kernel = null,
            CancellationToken cancellationToken = default)
        {
            CallCount++;
            LastUserMessage = chatHistory.LastOrDefault()?.Content;
            IReadOnlyList<ChatMessageContent> result =
                [new ChatMessageContent(AuthorRole.Assistant, "pong")];
            return Task.FromResult(result);
        }

        public async IAsyncEnumerable<StreamingChatMessageContent> GetStreamingChatMessageContentsAsync(
            ChatHistory chatHistory,
            PromptExecutionSettings? executionSettings = null,
            Kernel? kernel = null,
            [System.Runtime.CompilerServices.EnumeratorCancellation]
            CancellationToken cancellationToken = default)
        {
            yield return new StreamingChatMessageContent(AuthorRole.Assistant, "pong");
            await Task.CompletedTask;
        }
    }

    private sealed class RecordingEmbeddingGenerator(float[] vector)
        : IEmbeddingGenerator<string, Embedding<float>>
    {
        public int CallCount { get; private set; }
        public string? LastInput { get; private set; }

        public object? GetService(Type serviceType, object? serviceKey = null) => null;

        public Task<GeneratedEmbeddings<Embedding<float>>> GenerateAsync(
            IEnumerable<string> values,
            EmbeddingGenerationOptions? options = null,
            CancellationToken cancellationToken = default)
        {
            CallCount++;
            LastInput = values.Single();
            return Task.FromResult(
                new GeneratedEmbeddings<Embedding<float>>([new Embedding<float>(vector)]));
        }

        public void Dispose()
        {
        }
    }

    private sealed class BlockingChatCompletionService : IChatCompletionService
    {
        private int _activeCalls;
        private int _maxConcurrentCalls;

        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int MaxConcurrentCalls => Volatile.Read(ref _maxConcurrentCalls);
        public IReadOnlyDictionary<string, object?> Attributes { get; } =
            new Dictionary<string, object?>();

        public async Task<IReadOnlyList<ChatMessageContent>> GetChatMessageContentsAsync(
            ChatHistory chatHistory,
            PromptExecutionSettings? executionSettings = null,
            Kernel? kernel = null,
            CancellationToken cancellationToken = default)
        {
            var active = Interlocked.Increment(ref _activeCalls);
            UpdateMaximum(active);
            Started.TrySetResult();
            try
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
                return [];
            }
            finally
            {
                Interlocked.Decrement(ref _activeCalls);
            }
        }

        public async IAsyncEnumerable<StreamingChatMessageContent> GetStreamingChatMessageContentsAsync(
            ChatHistory chatHistory,
            PromptExecutionSettings? executionSettings = null,
            Kernel? kernel = null,
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            yield break;
        }

        private void UpdateMaximum(int active)
        {
            var observed = Volatile.Read(ref _maxConcurrentCalls);
            while (active > observed)
            {
                var previous = Interlocked.CompareExchange(ref _maxConcurrentCalls, active, observed);
                if (previous == observed)
                    return;
                observed = previous;
            }
        }
    }

    private sealed class MutableClock(DateTimeOffset now) : TimeProvider
    {
        private DateTimeOffset _now = now;

        public override DateTimeOffset GetUtcNow() => _now;

        public void Advance(TimeSpan duration) => _now = _now.Add(duration);
    }

    /// <summary>按脚本依次成功或失败的聊天服务，用于复检/确认探测测试。</summary>
    private sealed class ScriptedChatCompletionService(params bool[] succeed) : IChatCompletionService
    {
        private int _calls;

        public int CallCount => Volatile.Read(ref _calls);
        public IReadOnlyDictionary<string, object?> Attributes { get; } =
            new Dictionary<string, object?>();

        public Task<IReadOnlyList<ChatMessageContent>> GetChatMessageContentsAsync(
            ChatHistory chatHistory,
            PromptExecutionSettings? executionSettings = null,
            Kernel? kernel = null,
            CancellationToken cancellationToken = default)
        {
            var index = Interlocked.Increment(ref _calls) - 1;
            if (index >= succeed.Length || !succeed[index])
                throw new HttpRequestException("scripted probe failure");

            IReadOnlyList<ChatMessageContent> result =
                [new ChatMessageContent(AuthorRole.Assistant, "pong")];
            return Task.FromResult(result);
        }

        public async IAsyncEnumerable<StreamingChatMessageContent> GetStreamingChatMessageContentsAsync(
            ChatHistory chatHistory,
            PromptExecutionSettings? executionSettings = null,
            Kernel? kernel = null,
            [System.Runtime.CompilerServices.EnumeratorCancellation]
            CancellationToken cancellationToken = default)
        {
            yield return new StreamingChatMessageContent(AuthorRole.Assistant, "pong");
            await Task.CompletedTask;
        }

        public async Task WaitForCallsAsync(int expected)
        {
            var timeoutAt = DateTime.UtcNow.AddSeconds(5);
            while (DateTime.UtcNow < timeoutAt && CallCount < expected)
                await Task.Delay(20);
            CallCount.Should().BeGreaterThanOrEqualTo(expected);
        }
    }

    private sealed class SettingsRecordingChatCompletionService(bool rejectLimitedRequest) : IChatCompletionService
    {
        private readonly object _gate = new();
        private readonly List<PromptExecutionSettings?> _settings = [];

        public IReadOnlyList<PromptExecutionSettings?> Settings
        {
            get { lock (_gate) return [.. _settings]; }
        }

        public IReadOnlyDictionary<string, object?> Attributes { get; } =
            new Dictionary<string, object?>();

        public Task<IReadOnlyList<ChatMessageContent>> GetChatMessageContentsAsync(
            ChatHistory chatHistory,
            PromptExecutionSettings? executionSettings = null,
            Kernel? kernel = null,
            CancellationToken cancellationToken = default)
        {
            lock (_gate) _settings.Add(executionSettings);
            if (rejectLimitedRequest && executionSettings is OpenAIPromptExecutionSettings { MaxTokens: not null })
                throw new HttpOperationException(HttpStatusCode.BadRequest, null, "max_tokens unsupported", null);

            IReadOnlyList<ChatMessageContent> result =
                [new ChatMessageContent(AuthorRole.Assistant, "p")];
            return Task.FromResult(result);
        }

        public async IAsyncEnumerable<StreamingChatMessageContent> GetStreamingChatMessageContentsAsync(
            ChatHistory chatHistory,
            PromptExecutionSettings? executionSettings = null,
            Kernel? kernel = null,
            [System.Runtime.CompilerServices.EnumeratorCancellation]
            CancellationToken cancellationToken = default)
        {
            yield return new StreamingChatMessageContent(AuthorRole.Assistant, "p");
            await Task.CompletedTask;
        }
    }

    private sealed class TestHostApplicationLifetime : IHostApplicationLifetime
    {
        private readonly CancellationTokenSource _started = new();
        private readonly CancellationTokenSource _stopping = new();
        private readonly CancellationTokenSource _stopped = new();

        public CancellationToken ApplicationStarted => _started.Token;
        public CancellationToken ApplicationStopping => _stopping.Token;
        public CancellationToken ApplicationStopped => _stopped.Token;
        public void StopApplication() => _stopping.Cancel();
    }
}
