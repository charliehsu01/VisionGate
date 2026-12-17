using System.Globalization;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Mvc;
using VisionGate.Application.Common;

namespace VisionGate.Api.Infrastructure;

/// <summary>
/// 例外轉成 ProblemDetails（RFC 7807）。額外欄位：code（給程式判斷的錯誤代碼）、errors（欄位錯誤）。
/// </summary>
public sealed class ApiExceptionHandler(ILogger<ApiExceptionHandler> logger, IProblemDetailsService problems) : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(HttpContext context, Exception exception, CancellationToken cancellationToken)
    {
        var (status, code, title, errors) = exception switch
        {
            AppValidationException v => (StatusCodes.Status400BadRequest, v.Code, v.Message, v.Errors),
            NotFoundException => (StatusCodes.Status404NotFound, "not_found", exception.Message, null),
            ConflictException => (StatusCodes.Status409Conflict, "conflict", exception.Message, null),
            ForbiddenException => (StatusCodes.Status403Forbidden, "forbidden", exception.Message, null),
            AdmissionRejectedException a => (StatusCodes.Status429TooManyRequests, a.Code, a.Message, null),
            BadHttpRequestException b => (b.StatusCode, "bad_request", b.Message, null),
            OperationCanceledException when context.RequestAborted.IsCancellationRequested => (499, "client_closed", "用戶端已中斷連線。", null),
            _ => (StatusCodes.Status500InternalServerError, "internal_error", "系統發生錯誤，請稍後再試。", (IDictionary<string, string[]>?)null),
        };

        if (status >= 500) logger.LogError(exception, "未處理的例外：{Path}", context.Request.Path);
        if (exception is AdmissionRejectedException rejected)
            context.Response.Headers.RetryAfter = rejected.RetryAfterSeconds.ToString(CultureInfo.InvariantCulture);

        context.Response.StatusCode = status;
        var details = new ProblemDetails { Status = status, Title = title };
        details.Extensions["code"] = code;
        if (errors is { Count: > 0 }) details.Extensions["errors"] = errors;
        details.Extensions["traceId"] = context.TraceIdentifier;

        return await problems.TryWriteAsync(new ProblemDetailsContext
        {
            HttpContext = context,
            ProblemDetails = details,
            Exception = exception,
        });
    }
}
