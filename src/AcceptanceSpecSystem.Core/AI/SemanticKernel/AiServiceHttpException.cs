using System.Net;

namespace AcceptanceSpecSystem.Core.AI.SemanticKernel;

/// <summary>
/// 自研 AI 适配器（如 Ollama 原生接口）返回非成功 HTTP 状态时抛出，携带状态码供失败分类使用。
/// 继承 <see cref="InvalidOperationException"/> 以保持既有调用方的异常语义。
/// </summary>
public sealed class AiServiceHttpException : InvalidOperationException
{
    public AiServiceHttpException(HttpStatusCode statusCode, string message)
        : base(message)
    {
        StatusCode = statusCode;
    }

    public HttpStatusCode StatusCode { get; }
}
