using System.Reflection;
using System.Text.Json;
using AcceptanceSpecSystem.Api.Middleware;
using AcceptanceSpecSystem.Application;
using AcceptanceSpecSystem.Data.Entities;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace AcceptanceSpecSystem.Api.Tests;

public class ExceptionHandlingMiddlewareTests
{
    [Fact]
    public async Task InvokeAsync_WhenUnhandledExceptionContainsBusinessContent_ShouldNotAttachExceptionOrMessageToLog()
    {
        const string sensitiveText = "客户验收规格-LOG-UNIQUE";
        var logger = new CollectingLogger<ExceptionHandlingMiddleware>();
        var middleware = new ExceptionHandlingMiddleware(
            _ => throw new InvalidOperationException(sensitiveText),
            logger);
        var context = new DefaultHttpContext();
        await using var responseBody = new MemoryStream();
        context.Response.Body = responseBody;

        await middleware.InvokeAsync(context);

        logger.Entries.Should().ContainSingle(entry => entry.Level == LogLevel.Error);
        logger.Entries.Select(entry => entry.Exception).Should().OnlyContain(exception => exception == null);
        logger.Entries.Should().OnlyContain(entry => !entry.Message.Contains(sensitiveText, StringComparison.Ordinal));
    }

    [Fact]
    public void ExceptionHandlingMiddleware_ShouldCacheJsonSerializerOptions()
    {
        var field = typeof(ExceptionHandlingMiddleware)
            .GetField("JsonOptions", BindingFlags.Static | BindingFlags.NonPublic);

        field.Should().NotBeNull();
        field!.GetValue(null).Should().BeOfType<JsonSerializerOptions>()
            .Which.PropertyNamingPolicy.Should().Be(JsonNamingPolicy.CamelCase);
    }

    [Theory]
    [InlineData(StatusCodes.Status413PayloadTooLarge, StatusCodes.Status413PayloadTooLarge)]
    [InlineData(StatusCodes.Status400BadRequest, StatusCodes.Status400BadRequest)]
    [InlineData(StatusCodes.Status408RequestTimeout, StatusCodes.Status400BadRequest)]
    public async Task InvokeAsync_WhenServerRejectsRequestBeforeBusinessCode_ShouldKeepClientErrorStatus(
        int serverStatusCode,
        int expectedStatusCode)
    {
        var middleware = new ExceptionHandlingMiddleware(
            _ => throw new BadHttpRequestException("Request body too large.", serverStatusCode),
            NullLogger<ExceptionHandlingMiddleware>.Instance);
        var context = new DefaultHttpContext();
        await using var responseBody = new MemoryStream();
        context.Response.Body = responseBody;

        await middleware.InvokeAsync(context);

        context.Response.StatusCode.Should().Be(expectedStatusCode);
        responseBody.Position = 0;
        var text = await new StreamReader(responseBody).ReadToEndAsync();
        text.Should().NotContain("Request body too large", "服务器内部异常文本不向客户端暴露");
    }

    [Fact]
    public void UploadActions_ShouldRaiseRequestSizeLimitToMatchDocumentedUploadLimits()
    {
        // 单文件 50MB、批量 100MB 是对用户的承诺；服务器默认请求体上限约 28.6MB，
        // 不在上传接口上放宽，大于约 28.6MB 的上传会被入口直接拒绝。
        var uploadActions = new (Type Controller, string Action)[]
        {
            (typeof(AcceptanceSpecSystem.Api.Controllers.BatchReplyController), "UploadSource"),
            (typeof(AcceptanceSpecSystem.Api.Controllers.BatchReplyController), "UploadTargets"),
            (typeof(AcceptanceSpecSystem.Api.Controllers.BatchReplyController), "Preview"),
            (typeof(AcceptanceSpecSystem.Api.Controllers.FileCompareController), "Upload"),
            (typeof(AcceptanceSpecSystem.Api.Controllers.DocumentsController), "UploadFile")
        };

        foreach (var (controller, action) in uploadActions)
        {
            var method = controller.GetMethod(action);
            method.Should().NotBeNull($"{controller.Name}.{action} 应存在");
            var attribute = method!.GetCustomAttribute<Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute>();
            attribute.Should().NotBeNull($"{controller.Name}.{action} 必须显式放宽请求体上限");
            var bytes = (long)typeof(Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute)
                .GetField("_bytes", BindingFlags.Instance | BindingFlags.NonPublic)!
                .GetValue(attribute)!;
            bytes.Should().Be(
                AcceptanceSpecSystem.Application.Services.BatchReplyUploadLimits.MultipartBodyLengthLimitBytes);
        }
    }

    [Fact]
    public void ApiProject_ShouldRaiseIisRequestFilteringLimitForUploads()
    {
        var webConfig = File.ReadAllText(Path.Combine(FindRepositoryRoot(), "src", "AcceptanceSpecSystem.Api", "web.config"));

        webConfig.Should().Contain("maxAllowedContentLength=\"110100480\"");
    }

    private static string FindRepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory != null && !File.Exists(Path.Combine(directory.FullName, "AcceptanceSpecSystem.sln")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName ?? throw new InvalidOperationException("未找到仓库根目录");
    }

    [Fact]
    public async Task InvokeAsync_WhenOperationCanceledWithoutRequestAbort_ShouldReturn408()
    {
        var middleware = new ExceptionHandlingMiddleware(
            _ => throw new OperationCanceledException("timeout"),
            NullLogger<ExceptionHandlingMiddleware>.Instance);
        var context = new DefaultHttpContext();
        await using var responseBody = new MemoryStream();
        context.Response.Body = responseBody;

        await middleware.InvokeAsync(context);

        context.Response.StatusCode.Should().Be(StatusCodes.Status408RequestTimeout);
        context.Response.ContentType.Should().Be("application/json; charset=utf-8");

        responseBody.Position = 0;
        var document = await JsonDocument.ParseAsync(responseBody);
        document.RootElement.GetProperty("code").GetInt32().Should().Be(408);
        document.RootElement.GetProperty("message").GetString().Should().Be("请求已取消");
    }

    [Fact]
    public async Task InvokeAsync_WhenRequestAlreadyAborted_ShouldNotWriteErrorResponse()
    {
        using var cts = new CancellationTokenSource();
        await using var responseBody = new MemoryStream();
        var context = new DefaultHttpContext
        {
            RequestAborted = cts.Token
        };
        context.Response.Body = responseBody;
        var middleware = new ExceptionHandlingMiddleware(
            _ => throw new OperationCanceledException("client aborted"),
            NullLogger<ExceptionHandlingMiddleware>.Instance);

        cts.Cancel();
        await middleware.InvokeAsync(context);

        context.Response.StatusCode.Should().Be(StatusCodes.Status200OK);
        responseBody.Length.Should().Be(0);
    }

    [Fact]
    public async Task InvokeAsync_参数异常包含敏感连接信息时应返回稳定500()
    {
        var middleware = new ExceptionHandlingMiddleware(
            _ => throw new ArgumentException("server=db;password=secret; endpoint=https://internal.example"),
            NullLogger<ExceptionHandlingMiddleware>.Instance);
        var context = new DefaultHttpContext();
        await using var responseBody = new MemoryStream();
        context.Response.Body = responseBody;

        await middleware.InvokeAsync(context);

        context.Response.StatusCode.Should().Be(StatusCodes.Status500InternalServerError);
        responseBody.Position = 0;
        var document = await JsonDocument.ParseAsync(responseBody);
        document.RootElement.GetProperty("code").GetInt32().Should().Be(500);
        document.RootElement.GetProperty("message").GetString()
            .Should().Be("服务器内部错误，请稍后重试");
    }

    [Theory]
    [InlineData(true, @"D:\internal\config\machine.json")]
    [InlineData(false, "MySqlConnector failed while opening acceptance_spec_internal")]
    public async Task InvokeAsync_未建模参数或状态异常应返回稳定500且不泄漏内部信息(
        bool isArgumentException,
        string sensitiveMessage)
    {
        var middleware = new ExceptionHandlingMiddleware(
            _ => isArgumentException
                ? throw new ArgumentException(sensitiveMessage)
                : throw new InvalidOperationException(sensitiveMessage),
            NullLogger<ExceptionHandlingMiddleware>.Instance);
        var context = new DefaultHttpContext();
        await using var responseBody = new MemoryStream();
        context.Response.Body = responseBody;

        await middleware.InvokeAsync(context);

        context.Response.StatusCode.Should().Be(StatusCodes.Status500InternalServerError);
        responseBody.Position = 0;
        var document = await JsonDocument.ParseAsync(responseBody);
        document.RootElement.GetProperty("code").GetInt32().Should().Be(500);
        document.RootElement.GetProperty("message").GetString()
            .Should().Be("服务器内部错误，请稍后重试");
        document.RootElement.GetRawText().Should().NotContain(sensitiveMessage);
    }

    [Fact]
    public async Task InvokeAsync_未知异常应返回稳定500且不泄漏内部信息()
    {
        const string traceId = "trace-unknown-exception";
        const string sensitiveMessage =
            "SqlException: SELECT * FROM AcceptanceSpecs; path=D:\\internal\\secrets\\appsettings.json";
        var middleware = new ExceptionHandlingMiddleware(
            _ => throw new Exception(sensitiveMessage),
            NullLogger<ExceptionHandlingMiddleware>.Instance);
        var context = new DefaultHttpContext();
        context.Items[RequestTracingMiddleware.TraceIdItemKey] = traceId;
        await using var responseBody = new MemoryStream();
        context.Response.Body = responseBody;

        await middleware.InvokeAsync(context);

        context.Response.StatusCode.Should().Be(StatusCodes.Status500InternalServerError);
        responseBody.Position = 0;
        using var reader = new StreamReader(responseBody, leaveOpen: true);
        var json = await reader.ReadToEndAsync();
        json.Should().NotContain(nameof(Exception));
        json.Should().NotContain("SqlException");
        json.Should().NotContain("SELECT *");
        json.Should().NotContain(@"D:\internal");
        json.Should().NotContain(sensitiveMessage);

        using var document = JsonDocument.Parse(json);
        document.RootElement.GetProperty("code").GetInt32().Should().Be(500);
        document.RootElement.GetProperty("message").GetString()
            .Should().Be("服务器内部错误，请稍后重试");
        document.RootElement.GetProperty("traceId").GetString()
            .Should().Be(traceId).And.NotBeNullOrWhiteSpace();
    }

    [Fact]
    public async Task InvokeAsync_业务异常应按稳定错误码返回真实状态()
    {
        const string traceId = "trace-business-conflict";
        var middleware = new ExceptionHandlingMiddleware(
            _ => throw new ApplicationServiceException(409, "数据已被其他请求修改"),
            NullLogger<ExceptionHandlingMiddleware>.Instance);
        var context = new DefaultHttpContext();
        context.Items[RequestTracingMiddleware.TraceIdItemKey] = traceId;
        await using var responseBody = new MemoryStream();
        context.Response.Body = responseBody;

        await middleware.InvokeAsync(context);

        context.Response.StatusCode.Should().Be(StatusCodes.Status409Conflict);
        responseBody.Position = 0;
        var document = await JsonDocument.ParseAsync(responseBody);
        document.RootElement.GetProperty("code").GetInt32().Should().Be(409);
        document.RootElement.GetProperty("message").GetString()
            .Should().Be("数据已被其他请求修改");
        document.RootElement.GetProperty("traceId").GetString().Should().Be(traceId);
    }

    [Theory]
    [InlineData(503, StatusCodes.Status500InternalServerError)]
    [InlineData(600, StatusCodes.Status400BadRequest)]
    public async Task InvokeAsync_服务端业务异常应返回稳定消息且不泄漏内部消息(
        int code,
        int expectedStatus)
    {
        const string sensitiveMessage =
            @"MySqlConnector failed at D:\internal\AcceptanceSpecSystem\cache.db";
        var middleware = new ExceptionHandlingMiddleware(
            _ => throw new ApplicationServiceException(code, sensitiveMessage),
            NullLogger<ExceptionHandlingMiddleware>.Instance);
        var context = new DefaultHttpContext();
        await using var responseBody = new MemoryStream();
        context.Response.Body = responseBody;

        await middleware.InvokeAsync(context);

        context.Response.StatusCode.Should().Be(expectedStatus);
        responseBody.Position = 0;
        var document = await JsonDocument.ParseAsync(responseBody);
        document.RootElement.GetProperty("code").GetInt32().Should().Be(code);
        document.RootElement.GetProperty("message").GetString()
            .Should().Be("服务器内部错误，请稍后重试");
        document.RootElement.GetRawText().Should().NotContain(sensitiveMessage);
    }

    [Fact]
    public async Task InvokeAsync_上传或请求实体过大仍应保持HTTP和业务码413()
    {
        var middleware = new ExceptionHandlingMiddleware(
            _ => throw new ApplicationServiceException(413, "上传文件过大"),
            NullLogger<ExceptionHandlingMiddleware>.Instance);
        var context = new DefaultHttpContext();
        await using var responseBody = new MemoryStream();
        context.Response.Body = responseBody;

        await middleware.InvokeAsync(context);

        context.Response.StatusCode.Should().Be(StatusCodes.Status413PayloadTooLarge);
        responseBody.Position = 0;
        var document = await JsonDocument.ParseAsync(responseBody);
        document.RootElement.GetProperty("code").GetInt32().Should().Be(413);
        document.RootElement.GetProperty("message").GetString().Should().Be("上传文件过大");
    }

    [Fact]
    public async Task InvokeAsync_文件引用竞态应返回稳定409且不泄漏内部文件编号()
    {
        var middleware = new ExceptionHandlingMiddleware(
            _ => throw new WordFileReferenceUnavailableException(987654),
            NullLogger<ExceptionHandlingMiddleware>.Instance);
        var context = new DefaultHttpContext();
        await using var responseBody = new MemoryStream();
        context.Response.Body = responseBody;

        await middleware.InvokeAsync(context);

        context.Response.StatusCode.Should().Be(StatusCodes.Status409Conflict);
        responseBody.Position = 0;
        var document = await JsonDocument.ParseAsync(responseBody);
        document.RootElement.GetProperty("code").GetInt32().Should().Be(409);
        document.RootElement.GetProperty("message").GetString()
            .Should().Be("源文件状态已变化，请刷新后重试");
        document.RootElement.GetRawText().Should().NotContain("987654");
    }

    private sealed class CollectingLogger<T> : ILogger<T>
    {
        public List<LogEntry> Entries { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            Entries.Add(new LogEntry(logLevel, exception, formatter(state, exception)));
        }
    }

    private sealed record LogEntry(LogLevel Level, Exception? Exception, string Message);
}
