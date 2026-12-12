using System.ClientModel;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using AcceptanceSpecSystem.Core.AI.Models;
using AcceptanceSpecSystem.Core.AI.SemanticKernel;
using AcceptanceSpecSystem.Core.Matching.Services;
using FluentAssertions;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.SemanticKernel;
using Microsoft.SemanticKernel.ChatCompletion;
using Microsoft.SemanticKernel.Connectors.OpenAI;

namespace AcceptanceSpecSystem.Core.Tests.AI.SemanticKernel;

/// <summary>
/// 业务 AI 调用失败只有服务故障才计入连续失败；请求侧问题不改变状态，无法判断的交由探测确认。
/// </summary>
public sealed class AiServiceFailureClassifierTests
{
    [Theory]
    [InlineData(HttpStatusCode.InternalServerError, AiServiceFailureKind.ServiceFailure)]
    [InlineData(HttpStatusCode.BadGateway, AiServiceFailureKind.ServiceFailure)]
    [InlineData(HttpStatusCode.ServiceUnavailable, AiServiceFailureKind.ServiceFailure)]
    [InlineData(HttpStatusCode.Unauthorized, AiServiceFailureKind.ServiceFailure)]
    [InlineData(HttpStatusCode.Forbidden, AiServiceFailureKind.ServiceFailure)]
    [InlineData(HttpStatusCode.NotFound, AiServiceFailureKind.ServiceFailure)]
    [InlineData(HttpStatusCode.TooManyRequests, AiServiceFailureKind.RequestRejected)]
    [InlineData(HttpStatusCode.BadRequest, AiServiceFailureKind.RequestRejected)]
    [InlineData(HttpStatusCode.RequestEntityTooLarge, AiServiceFailureKind.RequestRejected)]
    [InlineData(HttpStatusCode.UnprocessableEntity, AiServiceFailureKind.RequestRejected)]
    [InlineData(HttpStatusCode.RequestTimeout, AiServiceFailureKind.Indeterminate)]
    public void Classify_ByHttpStatus(HttpStatusCode status, AiServiceFailureKind expected)
    {
        AiServiceFailureClassifier.Classify(new AiServiceHttpException(status, "ollama"))
            .Should().Be(expected);
        AiServiceFailureClassifier.Classify(new HttpOperationException(status, null, "sk", null))
            .Should().Be(expected);
        AiServiceFailureClassifier.Classify(new HttpRequestException("http", null, status))
            .Should().Be(expected);
    }

    [Theory]
    [InlineData(HttpRequestError.ConnectionError)]
    [InlineData(HttpRequestError.NameResolutionError)]
    [InlineData(HttpRequestError.SecureConnectionError)]
    [InlineData(HttpRequestError.ResponseEnded)]
    public void Classify_ConnectivityErrors_ShouldBeServiceFailure(HttpRequestError error)
    {
        AiServiceFailureClassifier.Classify(new HttpRequestException(error, "connect"))
            .Should().Be(AiServiceFailureKind.ServiceFailure);
    }

    [Fact]
    public void Classify_ShouldInspectWrappedAndAggregatedExceptions()
    {
        var wrapped = new ClientResultException(
            "openai",
            response: null,
            innerException: new HttpRequestException(HttpRequestError.ConnectionError, "refused"));
        AiServiceFailureClassifier.Classify(wrapped).Should().Be(AiServiceFailureKind.ServiceFailure);

        var aggregate = new AggregateException(
            new InvalidOperationException("other"),
            new AiServiceHttpException(HttpStatusCode.ServiceUnavailable, "down"));
        AiServiceFailureClassifier.Classify(aggregate).Should().Be(AiServiceFailureKind.ServiceFailure);

        AiServiceFailureClassifier.Classify(new SocketException((int)SocketError.ConnectionRefused))
            .Should().Be(AiServiceFailureKind.ServiceFailure);
        AiServiceFailureClassifier.Classify(new AiEndpointAccessException(
                AiEndpointAccessFailureCategory.RequestOriginMismatch,
                "blocked"))
            .Should().Be(AiServiceFailureKind.ServiceFailure);
    }

    [Fact]
    public void Classify_TimeoutsAndUnknownExceptions_ShouldOnlyRequestConfirmation()
    {
        AiServiceFailureClassifier.Classify(new TaskCanceledException("timeout", new TimeoutException()))
            .Should().Be(AiServiceFailureKind.Indeterminate);
        AiServiceFailureClassifier.Classify(new TimeoutException())
            .Should().Be(AiServiceFailureKind.Indeterminate);
        AiServiceFailureClassifier.Classify(new JsonException("bad json"))
            .Should().Be(AiServiceFailureKind.Indeterminate);
        AiServiceFailureClassifier.Classify(new InvalidOperationException("Ollama 返回内容为空"))
            .Should().Be(AiServiceFailureKind.Indeterminate);
    }

    [Fact]
    public void ReportCallFailureIfCurrent_ShouldDispatchByKind()
    {
        var reporter = new RecordingReporter();

        reporter.ReportCallFailureIfCurrent(1, AiServicePurpose.Llm, 7,
            new AiServiceHttpException(HttpStatusCode.ServiceUnavailable, "down"));
        reporter.ReportCallFailureIfCurrent(2, AiServicePurpose.Llm, 7,
            new AiServiceHttpException(HttpStatusCode.TooManyRequests, "busy"));
        reporter.ReportCallFailureIfCurrent(3, AiServicePurpose.Llm, 7, new TimeoutException());

        reporter.Calls.Should().Equal("unavailable:1:7", "confirm:3:7");
    }

    [Fact]
    public async Task OllamaChat_ShouldThrowStatusAwareExceptionAndSendNumPredictOnlyWhenLimited()
    {
        var handler = new CapturingHandler();
        var service = new OllamaNativeChatCompletionService(
            new AiServiceConfigModel
            {
                Id = 1,
                Name = "ollama",
                ServiceType = AiServiceType.Ollama,
                Endpoint = "http://127.0.0.1:11434",
                LlmModel = "qwen"
            },
            new HttpClient(handler),
            "-1",
            NullLogger<OllamaNativeChatCompletionService>.Instance);
        var history = new ChatHistory();
        history.AddUserMessage("ping");

        await service.GetChatMessageContentAsync(
            history,
            new OpenAIPromptExecutionSettings { MaxTokens = 1 });
        JsonDocument.Parse(handler.Bodies[0]).RootElement.GetProperty("options")
            .GetProperty("num_predict").GetInt32().Should().Be(1);

        await service.GetChatMessageContentAsync(history);
        JsonDocument.Parse(handler.Bodies[1]).RootElement.GetProperty("options")
            .TryGetProperty("num_predict", out _).Should().BeFalse("业务调用不限制输出长度");

        handler.NextStatus = HttpStatusCode.ServiceUnavailable;
        var failure = async () => await service.GetChatMessageContentAsync(history);
        (await failure.Should().ThrowAsync<AiServiceHttpException>())
            .Which.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
    }

    [Theory]
    [InlineData(HttpStatusCode.TooManyRequests, "")]
    [InlineData(HttpStatusCode.ServiceUnavailable, "unavailable:5:0")]
    public async Task EmbeddingService_ShouldReportOnlyServiceFailures(HttpStatusCode status, string expectedCall)
    {
        var reporter = new RecordingReporter();
        var service = new SemanticKernelEmbeddingService(
            new SingleCandidateSelector(5),
            new ThrowingEmbeddingFactory(new AiServiceHttpException(status, "embedding")),
            NullLogger<SemanticKernelEmbeddingService>.Instance,
            reporter);

        var action = async () => await service.GenerateEmbeddingsAsync(["a"]);

        await action.Should().ThrowAsync<AiServiceUnavailableException>();
        string.Join(",", reporter.Calls).Should().Be(expectedCall);
    }

    private sealed class RecordingReporter : IAiServiceRuntimeStatusReporter
    {
        public List<string> Calls { get; } = [];

        public void ReportAvailable(int serviceId, AiServicePurpose purpose) =>
            Calls.Add($"available:{serviceId}");

        public void ReportUnavailable(int serviceId, AiServicePurpose purpose, string? message = null) =>
            Calls.Add($"unavailable:{serviceId}");

        public void ReportUnavailableIfCurrent(
            int serviceId,
            AiServicePurpose purpose,
            long expectedGeneration,
            string? message = null) =>
            Calls.Add($"unavailable:{serviceId}:{expectedGeneration}");

        public void RequestConfirmationIfCurrent(int serviceId, AiServicePurpose purpose, long expectedGeneration) =>
            Calls.Add($"confirm:{serviceId}:{expectedGeneration}");
    }

    private sealed class CapturingHandler : HttpMessageHandler
    {
        public List<string> Bodies { get; } = [];
        public HttpStatusCode NextStatus { get; set; } = HttpStatusCode.OK;

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            Bodies.Add(await request.Content!.ReadAsStringAsync(cancellationToken));
            var body = NextStatus == HttpStatusCode.OK
                ? """{"model":"qwen","message":{"role":"assistant","content":"p"},"done":true}"""
                : """{"error":"busy"}""";
            return new HttpResponseMessage(NextStatus)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json")
            };
        }
    }

    private sealed class SingleCandidateSelector(int serviceId) : IAiServiceSelector
    {
        public Task<IReadOnlyList<AiServiceConfigModel>> GetCandidatesAsync(
            AiServicePurpose purpose,
            int? preferredId = null,
            CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<AiServiceConfigModel>>(
            [
                new AiServiceConfigModel
                {
                    Id = serviceId,
                    Name = "embedding",
                    ServiceType = AiServiceType.Ollama,
                    Endpoint = "http://127.0.0.1:11434",
                    EmbeddingModel = "embed"
                }
            ]);
    }

    private sealed class ThrowingEmbeddingFactory(Exception exception) : ISemanticKernelServiceFactory
    {
        public IChatCompletionService CreateChatCompletionService(AiServiceConfigModel config) =>
            throw new NotSupportedException();

        public IEmbeddingGenerator<string, Embedding<float>> CreateEmbeddingGenerator(AiServiceConfigModel config) =>
            new ThrowingGenerator(exception);
    }

    private sealed class ThrowingGenerator(Exception exception) : IEmbeddingGenerator<string, Embedding<float>>
    {
        public Task<GeneratedEmbeddings<Embedding<float>>> GenerateAsync(
            IEnumerable<string> values,
            EmbeddingGenerationOptions? options = null,
            CancellationToken cancellationToken = default) =>
            Task.FromException<GeneratedEmbeddings<Embedding<float>>>(exception);

        public object? GetService(Type serviceType, object? serviceKey = null) => null;

        public void Dispose()
        {
        }
    }
}
