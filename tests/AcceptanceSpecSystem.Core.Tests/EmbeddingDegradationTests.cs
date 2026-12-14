using AcceptanceSpecSystem.Core.AI.Models;
using AcceptanceSpecSystem.Core.AI.SemanticKernel;
using AcceptanceSpecSystem.Core.Matching.Interfaces;
using AcceptanceSpecSystem.Core.Matching.Models;
using AcceptanceSpecSystem.Core.Matching.Services;
using FluentAssertions;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.SemanticKernel.ChatCompletion;

namespace AcceptanceSpecSystem.Core.Tests;

/// <summary>
/// Embedding 失败行为测试：Embedding 不可用时应直接抛出异常
/// </summary>
public class EmbeddingDegradationTests
{
    [Fact]
    public async Task FindMatches_WhenEmbeddingFails_ShouldThrowUnavailableException()
    {
        // 使用会抛异常的 Embedding 服务
        var failingEmbedding = new FailingEmbeddingService();
        var logger = NullLogger<SemanticKernelMatchingService>.Instance;

        var service = new SemanticKernelMatchingService(failingEmbedding, logger);

        var candidates = new List<MatchCandidate>
        {
            new()
            {
                SpecId = 1,
                Project = "项目A",
                Specification = "规格A-候选",
                Acceptance = "OK"
            }
        };

        var config = new MatchingConfig { MinScoreThreshold = 0.0 };
        var act = async () => await service.FindMatchesAsync(
            new MatchSource
            {
                Project = "项目A",
                Specification = "规格A"
            },
            candidates,
            config);

        // 不再降级，直接抛出 Embedding 不可用异常
        await act.Should().ThrowAsync<AiServiceUnavailableException>()
            .WithMessage("*Embedding*不可用*");
    }

    [Fact]
    public async Task GenerateEmbeddingAsync_WhenRequestCancelled_ShouldPropagateOperationCanceledException()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        var service = new SemanticKernelEmbeddingService(
            new StaticAiServiceSelector(),
            new CancelOnRequestEmbeddingFactory(),
            NullLogger<SemanticKernelEmbeddingService>.Instance);

        var act = async () => await service.GenerateEmbeddingAsync("项目A\n规格A", cancellationToken: cts.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
    }

    [Fact]
    public async Task GenerateEmbeddingsAsync_WhenRequestCancelled_ShouldPropagateOperationCanceledException()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        var service = new SemanticKernelEmbeddingService(
            new StaticAiServiceSelector(),
            new CancelOnRequestEmbeddingFactory(),
            NullLogger<SemanticKernelEmbeddingService>.Instance);

        var act = async () => await service.GenerateEmbeddingsAsync(["项目A\n规格A"], cancellationToken: cts.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
    }

    [Fact]
    public async Task GenerateEmbeddingAsync_ShouldRefreshRuntimeReadinessFromRealCallResult()
    {
        var reporter = new RecordingRuntimeStatusReporter();
        var success = new SemanticKernelEmbeddingService(
            new StaticAiServiceSelector(),
            new SuccessEmbeddingFactory(),
            NullLogger<SemanticKernelEmbeddingService>.Instance,
            reporter);

        (await success.GenerateEmbeddingAsync("ping")).Should().Equal(0.1f, 0.2f);
        reporter.Available.Should().Contain((1, AiServicePurpose.Embedding));

        var failure = new SemanticKernelEmbeddingService(
            new StaticAiServiceSelector(),
            new FailingEmbeddingFactory(),
            NullLogger<SemanticKernelEmbeddingService>.Instance,
            reporter);
        var action = () => failure.GenerateEmbeddingAsync("ping");
        await action.Should().ThrowAsync<AiServiceUnavailableException>();
        reporter.Unavailable.Should().Contain((1, AiServicePurpose.Embedding));
    }

    [Fact]
    public async Task GenerateEmbeddingAsync_WhenRuntimeStatusIsUnknown_ShouldNotCallExternalService()
    {
        var factory = new CountingEmbeddingFactory();
        var selector = new AiServiceSelector(
            new StaticAiServiceConfigProvider(),
            new NeverAvailableRuntimeStatus());
        var service = new SemanticKernelEmbeddingService(
            selector,
            factory,
            NullLogger<SemanticKernelEmbeddingService>.Instance);

        var action = () => service.GenerateEmbeddingAsync("ping");

        await action.Should().ThrowAsync<AiServiceUnavailableException>();
        factory.CreateCount.Should().Be(0);
    }

    /// <summary>
    /// 模拟 Embedding 不可用的服务
    /// </summary>
    private class FailingEmbeddingService : IEmbeddingService
    {
        public bool IsAvailable => false;

        public Task<float[]> GenerateEmbeddingAsync(string text, int? serviceId = null, CancellationToken cancellationToken = default)
        {
            throw new AiServiceUnavailableException("Embedding 测试模拟不可用");
        }

        public Task<List<float[]>> GenerateEmbeddingsAsync(IEnumerable<string> texts, int? serviceId = null, CancellationToken cancellationToken = default)
        {
            throw new AiServiceUnavailableException("Embedding 测试模拟不可用");
        }

        public double ComputeSimilarity(float[] embedding1, float[] embedding2)
        {
            return 0.0;
        }
    }

    [Fact]
    public async Task GenerateEmbeddingsAsync_WhenPrimaryFails_ShouldNotFailOverToDifferentModel()
    {
        var service = new SemanticKernelEmbeddingService(
            new TwoServiceSelector(primaryModel: "model-a", fallbackModel: "model-b"),
            new PrimaryFailsFactory(),
            NullLogger<SemanticKernelEmbeddingService>.Instance);

        // 备用服务模型不同，向量不可与主模型混用；必须直接失败而不是静默换模型。
        var act = async () => await service.GenerateEmbeddingsAsync(["项目A\n规格A"]);

        await act.Should().ThrowAsync<AiServiceUnavailableException>();
    }

    [Fact]
    public async Task GenerateEmbeddingsAsync_WhenPrimaryFails_ShouldFailOverToSameModel()
    {
        var service = new SemanticKernelEmbeddingService(
            new TwoServiceSelector(primaryModel: "model-a", fallbackModel: "MODEL-A "),
            new PrimaryFailsFactory(),
            NullLogger<SemanticKernelEmbeddingService>.Instance);

        var result = await service.GenerateEmbeddingsAsync(["项目A\n规格A"]);

        result.Should().ContainSingle().Which.Should().Equal(0.1f, 0.2f);
    }

    private sealed class TwoServiceSelector(string primaryModel, string fallbackModel) : IAiServiceSelector
    {
        public Task<IReadOnlyList<AiServiceConfigModel>> GetCandidatesAsync(
            AiServicePurpose purpose,
            int? preferredId = null,
            CancellationToken cancellationToken = default)
        {
            IReadOnlyList<AiServiceConfigModel> result =
            [
                new AiServiceConfigModel
                {
                    Id = 1,
                    Name = "primary",
                    ServiceType = AiServiceType.OpenAI,
                    Purpose = AiServicePurpose.Embedding,
                    EmbeddingModel = primaryModel
                },
                new AiServiceConfigModel
                {
                    Id = 2,
                    Name = "fallback",
                    ServiceType = AiServiceType.OpenAI,
                    Purpose = AiServicePurpose.Embedding,
                    EmbeddingModel = fallbackModel
                }
            ];
            return Task.FromResult(result);
        }
    }

    private sealed class PrimaryFailsFactory : ISemanticKernelServiceFactory
    {
        public IChatCompletionService CreateChatCompletionService(AiServiceConfigModel config) => throw new NotSupportedException();

        public IEmbeddingGenerator<string, Embedding<float>> CreateEmbeddingGenerator(AiServiceConfigModel config) =>
            config.Id == 1
                ? new ThrowingEmbeddingGenerator()
                : new FixedEmbeddingGenerator([0.1f, 0.2f]);
    }

    private sealed class StaticAiServiceSelector : IAiServiceSelector
    {
        public Task<IReadOnlyList<AiServiceConfigModel>> GetCandidatesAsync(
            AiServicePurpose purpose,
            int? preferredId = null,
            CancellationToken cancellationToken = default)
        {
            IReadOnlyList<AiServiceConfigModel> result =
            [
                new AiServiceConfigModel
                {
                    Id = 1,
                    Name = "Embedding-1",
                    ServiceType = AiServiceType.OpenAI,
                    Purpose = AiServicePurpose.Embedding,
                    EmbeddingModel = "text-embedding-3-small"
                }
            ];
            return Task.FromResult(result);
        }
    }

    private sealed class StaticAiServiceConfigProvider : IAiServiceConfigProvider
    {
        public Task<IReadOnlyList<AiServiceConfigModel>> GetByPurposeAsync(
            AiServicePurpose purpose,
            CancellationToken cancellationToken = default)
        {
            IReadOnlyList<AiServiceConfigModel> result =
            [
                new AiServiceConfigModel
                {
                    Id = 1,
                    Name = "Embedding-Unknown",
                    Purpose = AiServicePurpose.Embedding,
                    EmbeddingModel = "embedding-unknown"
                }
            ];
            return Task.FromResult(result);
        }
    }

    private sealed class NeverAvailableRuntimeStatus : IAiServiceRuntimeAvailability
    {
        public bool IsAvailable(int serviceId, AiServicePurpose purpose) => false;
    }

    private sealed class CountingEmbeddingFactory : ISemanticKernelServiceFactory
    {
        public int CreateCount { get; private set; }

        public IChatCompletionService CreateChatCompletionService(AiServiceConfigModel config) => throw new NotSupportedException();

        public IEmbeddingGenerator<string, Embedding<float>> CreateEmbeddingGenerator(AiServiceConfigModel config)
        {
            CreateCount++;
            return new FixedEmbeddingGenerator([0.1f]);
        }
    }

    private sealed class CancelOnRequestEmbeddingFactory : ISemanticKernelServiceFactory
    {
        public Microsoft.SemanticKernel.ChatCompletion.IChatCompletionService CreateChatCompletionService(AiServiceConfigModel config)
        {
            throw new NotSupportedException();
        }

        public IEmbeddingGenerator<string, Embedding<float>> CreateEmbeddingGenerator(AiServiceConfigModel config)
        {
            return new CancelOnRequestEmbeddingGenerator();
        }
    }

    private sealed class SuccessEmbeddingFactory : ISemanticKernelServiceFactory
    {
        public IChatCompletionService CreateChatCompletionService(AiServiceConfigModel config) => throw new NotSupportedException();

        public IEmbeddingGenerator<string, Embedding<float>> CreateEmbeddingGenerator(AiServiceConfigModel config) =>
            new FixedEmbeddingGenerator([0.1f, 0.2f]);
    }

    private sealed class FailingEmbeddingFactory : ISemanticKernelServiceFactory
    {
        public IChatCompletionService CreateChatCompletionService(AiServiceConfigModel config) => throw new NotSupportedException();

        public IEmbeddingGenerator<string, Embedding<float>> CreateEmbeddingGenerator(AiServiceConfigModel config) =>
            new ThrowingEmbeddingGenerator();
    }

    private sealed class FixedEmbeddingGenerator(float[] vector) : IEmbeddingGenerator<string, Embedding<float>>
    {
        public void Dispose()
        {
        }

        public object? GetService(Type serviceType, object? serviceKey = null) => null;

        public Task<GeneratedEmbeddings<Embedding<float>>> GenerateAsync(
            IEnumerable<string> values,
            EmbeddingGenerationOptions? options = null,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(new GeneratedEmbeddings<Embedding<float>>([new Embedding<float>(vector)]));
    }

    private sealed class ThrowingEmbeddingGenerator : IEmbeddingGenerator<string, Embedding<float>>
    {
        public void Dispose()
        {
        }

        public object? GetService(Type serviceType, object? serviceKey = null) => null;

        public Task<GeneratedEmbeddings<Embedding<float>>> GenerateAsync(
            IEnumerable<string> values,
            EmbeddingGenerationOptions? options = null,
            CancellationToken cancellationToken = default) =>
            throw new HttpRequestException(HttpRequestError.ConnectionError, "unavailable");
    }

    private sealed class RecordingRuntimeStatusReporter : IAiServiceRuntimeStatusReporter
    {
        public List<(int ServiceId, AiServicePurpose Purpose)> Available { get; } = [];
        public List<(int ServiceId, AiServicePurpose Purpose)> Unavailable { get; } = [];

        public void ReportAvailable(int serviceId, AiServicePurpose purpose) => Available.Add((serviceId, purpose));

        public void ReportUnavailable(int serviceId, AiServicePurpose purpose, string? message = null) =>
            Unavailable.Add((serviceId, purpose));
    }

    private sealed class CancelOnRequestEmbeddingGenerator : IEmbeddingGenerator<string, Embedding<float>>
    {
        public void Dispose()
        {
        }

        public object? GetService(Type serviceType, object? serviceKey = null) => null;

        public async Task<GeneratedEmbeddings<Embedding<float>>> GenerateAsync(
            IEnumerable<string> values,
            EmbeddingGenerationOptions? options = null,
            CancellationToken cancellationToken = default)
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            return new GeneratedEmbeddings<Embedding<float>>([]);
        }
    }
}
