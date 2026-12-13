using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Mvc;

namespace Styckkoll.Api;

public sealed class RequestExceptionHandler(ILogger<RequestExceptionHandler> logger) : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(
        HttpContext context, Exception exception, CancellationToken cancellationToken)
    {
        if (exception is not RequestException request)
            return false;
        logger.LogWarning("Ogiltig begäran: {Message}", request.Message);
        context.Response.StatusCode = request.StatusCode;
        await context.Response.WriteAsJsonAsync(new ProblemDetails
        {
            Status = request.StatusCode,
            Title = "Begäran kunde inte genomföras",
            Detail = request.Message
        }, cancellationToken);
        return true;
    }
}
