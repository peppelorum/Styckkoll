using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Mvc;

namespace Styckkoll.Api;

public sealed class AccountedExceptionHandler(ILogger<AccountedExceptionHandler> logger) : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(
        HttpContext context, Exception exception, CancellationToken cancellationToken)
    {
        if (exception is not (AccountedException or HttpRequestException or TaskCanceledException))
            return false;

        var detail = exception is AccountedException
            ? exception.Message
            : "Kunde inte ansluta till Accounted eller begäran tog för lång tid.";
        logger.LogWarning("Accounted-fel: {Message}", detail);
        context.Response.StatusCode = StatusCodes.Status502BadGateway;
        await context.Response.WriteAsJsonAsync(new ProblemDetails
        {
            Status = StatusCodes.Status502BadGateway,
            Title = "Kunde inte läsa från Accounted",
            Detail = detail
        }, cancellationToken);
        return true;
    }
}
