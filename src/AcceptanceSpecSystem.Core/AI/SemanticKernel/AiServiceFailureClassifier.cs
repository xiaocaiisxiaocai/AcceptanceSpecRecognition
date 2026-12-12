using System.ClientModel;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using AcceptanceSpecSystem.Core.AI.Models;
using Microsoft.SemanticKernel;

namespace AcceptanceSpecSystem.Core.AI.SemanticKernel;

/// <summary>
/// 真实 AI 调用失败的性质。
/// </summary>
public enum AiServiceFailureKind
{
    /// <summary>服务端点不可达或不可用（连接/DNS/TLS 失败、5xx、鉴权失败、模型或路径不存在）。</summary>
    ServiceFailure,

    /// <summary>服务已响应但拒绝了本次请求（限流、请求体或参数问题），不代表服务故障。</summary>
    RequestRejected,

    /// <summary>无法据此判断服务是否可用（内部超时、未识别异常），交由最小探测确认。</summary>
    Indeterminate
}

/// <summary>
/// 将业务 AI 调用异常归类，避免请求侧问题或偶发慢请求被当作服务故障。
/// 调用方取消（调用方自身的 CancellationToken）不应传入本分类器。
/// </summary>
public static class AiServiceFailureClassifier
{
    public static AiServiceFailureKind Classify(Exception exception)
    {
        ArgumentNullException.ThrowIfNull(exception);

        foreach (var current in Unwrap(exception))
        {
            var status = GetStatusCode(current);
            if (status is int code)
                return ClassifyStatus(code);

            switch (current)
            {
                case AiEndpointAccessException:
                    return AiServiceFailureKind.ServiceFailure;
                case HttpRequestException { HttpRequestError: var error } when IsConnectivityError(error):
                    return AiServiceFailureKind.ServiceFailure;
                case SocketException:
                    return AiServiceFailureKind.ServiceFailure;
                case TimeoutException:
                case OperationCanceledException:
                    return AiServiceFailureKind.Indeterminate;
            }
        }

        return AiServiceFailureKind.Indeterminate;
    }

    /// <summary>
    /// 按分类回写运行状态：服务故障计入连续失败；无法判断仅请求确认；请求被拒不改变状态。
    /// </summary>
    public static void ReportCallFailureIfCurrent(
        this IAiServiceRuntimeStatusReporter reporter,
        int serviceId,
        AiServicePurpose purpose,
        long expectedGeneration,
        Exception exception)
    {
        switch (Classify(exception))
        {
            case AiServiceFailureKind.ServiceFailure:
                reporter.ReportUnavailableIfCurrent(serviceId, purpose, expectedGeneration);
                break;
            case AiServiceFailureKind.Indeterminate:
                reporter.RequestConfirmationIfCurrent(serviceId, purpose, expectedGeneration);
                break;
        }
    }

    private static AiServiceFailureKind ClassifyStatus(int status) => status switch
    {
        >= 500 => AiServiceFailureKind.ServiceFailure,
        (int)HttpStatusCode.Unauthorized or (int)HttpStatusCode.Forbidden or (int)HttpStatusCode.NotFound
            => AiServiceFailureKind.ServiceFailure,
        (int)HttpStatusCode.RequestTimeout => AiServiceFailureKind.Indeterminate,
        >= 400 => AiServiceFailureKind.RequestRejected,
        _ => AiServiceFailureKind.Indeterminate
    };

    private static int? GetStatusCode(Exception exception) => exception switch
    {
        AiServiceHttpException http => (int)http.StatusCode,
        HttpOperationException { StatusCode: { } code } => (int)code,
        ClientResultException { Status: > 0 } client => client.Status,
        HttpRequestException { StatusCode: { } code } => (int)code,
        _ => null
    };

    private static bool IsConnectivityError(HttpRequestError error) => error is
        HttpRequestError.NameResolutionError or
        HttpRequestError.ConnectionError or
        HttpRequestError.SecureConnectionError or
        HttpRequestError.ProxyTunnelError or
        HttpRequestError.ResponseEnded or
        HttpRequestError.InvalidResponse;

    private static IEnumerable<Exception> Unwrap(Exception exception)
    {
        var pending = new Stack<Exception>();
        pending.Push(exception);
        var visited = 0;
        while (pending.Count > 0 && visited++ < 16)
        {
            var current = pending.Pop();
            yield return current;
            if (current is AggregateException aggregate)
            {
                foreach (var inner in aggregate.InnerExceptions.Reverse())
                    pending.Push(inner);
            }
            else if (current.InnerException != null)
            {
                pending.Push(current.InnerException);
            }
        }
    }
}
