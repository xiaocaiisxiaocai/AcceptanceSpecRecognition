using System.Net;
using System.Text.Json;
using AcceptanceSpecSystem.Api.Controllers;
using AcceptanceSpecSystem.Api.Models;
using AcceptanceSpecSystem.Application;
using AcceptanceSpecSystem.Data.Entities;

namespace AcceptanceSpecSystem.Api.Middleware;

/// <summary>
/// 全局异常处理中间件
/// </summary>
public class ExceptionHandlingMiddleware
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    private readonly RequestDelegate _next;
    private readonly ILogger<ExceptionHandlingMiddleware> _logger;

    /// <summary>
    /// 创建异常处理中间件实例
    /// </summary>
    public ExceptionHandlingMiddleware(RequestDelegate next, ILogger<ExceptionHandlingMiddleware> logger)
    {
        _next = next;
        _logger = logger;
    }

    /// <summary>
    /// 处理请求
    /// </summary>
    public async Task InvokeAsync(HttpContext context)
    {
        Exception? exception = null;
        try
        {
            await _next(context);
        }
        catch (OperationCanceledException ex)
        {
            exception = ex;
            await HandleOperationCanceledAsync(context);
        }
        catch (Exception ex)
        {
            exception = ex;
            await HandleExceptionAsync(context, ex);
        }
        finally
        {
            var auditOperationFilter = context.RequestServices?.GetService<AuditOperationFilter>();
            if (auditOperationFilter != null)
            {
                await auditOperationFilter.WriteFinalAuditAsync(context, exception);
            }
        }
    }

    private async Task HandleOperationCanceledAsync(HttpContext context)
    {
        if (context.RequestAborted.IsCancellationRequested)
        {
            // 客户端主动断开连接（SSE / 长轮询等场景），不需要再尝试写回响应
            _logger.LogDebug("客户端断开连接: {Path}", context.Request.Path);
            return;
        }

        _logger.LogDebug("请求在服务端被取消: {Path}", context.Request.Path);

        if (context.Response.HasStarted)
        {
            _logger.LogWarning("响应已开始，无法写入取消响应");
            return;
        }

        context.Response.ContentType = "application/json; charset=utf-8";
        context.Response.StatusCode = StatusCodes.Status408RequestTimeout;

        var apiResponse = ApiResponse.Error(
            StatusCodes.Status408RequestTimeout,
            "请求已取消",
            ResolveTraceId(context));
        await context.Response.WriteAsync(JsonSerializer.Serialize(apiResponse, JsonOptions));
    }

    private async Task HandleExceptionAsync(HttpContext context, Exception exception)
    {
        _logger.LogError(
            "发生未处理的异常: exceptionType={ExceptionType}, traceId={TraceId}",
            exception.GetType().Name,
            System.Diagnostics.Activity.Current?.TraceId.ToString());

        // 响应已开始写入（如 SSE），无法再修改 Header / StatusCode
        if (context.Response.HasStarted)
        {
            _logger.LogWarning("响应已开始，无法写入错误响应");
            return;
        }

        var response = context.Response;
        response.ContentType = "application/json; charset=utf-8";

        var (code, message) = exception switch
        {
            ApplicationServiceException appEx => (
                appEx.Code,
                ApiHttpStatusMapper.ResolveMessage(appEx.Code, appEx.Message)),
            WordFileReferenceUnavailableException => (409, "源文件状态已变化，请刷新后重试"),
            ArgumentException => (500, ApiHttpStatusMapper.InternalServerErrorMessage),
            BadHttpRequestException badRequest => ResolveBadHttpRequest(badRequest),
            KeyNotFoundException => (404, "请求的资源不存在"),
            UnauthorizedAccessException => (401, "未授权访问"),
            InvalidOperationException => (500, ApiHttpStatusMapper.InternalServerErrorMessage),
            _ => (500, ApiHttpStatusMapper.InternalServerErrorMessage)
        };

        response.StatusCode = ApiHttpStatusMapper.Resolve(code);

        var apiResponse = ApiResponse.Error(code, message, ResolveTraceId(context));
        await response.WriteAsync(JsonSerializer.Serialize(apiResponse, JsonOptions));
    }

    /// <summary>
    /// 服务器入口在业务代码之前就拒绝的请求（请求体超限、格式错误等）自带 4xx 状态码，
    /// 按原状态返回，避免被当成未知异常报 500。
    /// </summary>
    private static (int Code, string Message) ResolveBadHttpRequest(BadHttpRequestException exception)
    {
        return exception.StatusCode switch
        {
            StatusCodes.Status413PayloadTooLarge => (413, "上传内容超过服务器允许的大小，请减小文件后重试"),
            StatusCodes.Status408RequestTimeout => (400, "请求在传输过程中超时，请检查网络后重试"),
            _ => (400, "请求格式不正确")
        };
    }

    private static string? ResolveTraceId(HttpContext context)
    {
        return context.Items.TryGetValue(RequestTracingMiddleware.TraceIdItemKey, out var traceId)
            ? traceId as string
            : null;
    }

}

/// <summary>
/// 中间件扩展方法
/// </summary>
public static class ExceptionHandlingMiddlewareExtensions
{
    /// <summary>
    /// 使用异常处理中间件
    /// </summary>
    public static IApplicationBuilder UseExceptionHandling(this IApplicationBuilder builder)
    {
        return builder.UseMiddleware<ExceptionHandlingMiddleware>();
    }
}
