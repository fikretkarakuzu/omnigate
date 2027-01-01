using OmniGate.Application.Errors;
using OmniGate.Application.Telemetry;
using OmniGate.Domain.Entities;

namespace OmniGate.Api.Middleware;

/// <summary>Turns exceptions into OpenAI-format errors so SDKs can parse every failure.</summary>
public sealed class GatewayErrorMiddleware(RequestDelegate next, ILogger<GatewayErrorMiddleware> logger)
{
    public async Task InvokeAsync(HttpContext context, RequestTrace trace)
    {
        try
        {
            await next(context);
        }
        catch (Exception) when (context.RequestAborted.IsCancellationRequested)
        {
            // The client is gone; there is nobody to answer.
            trace.StatusCode = RequestLog.ClientClosedRequest;
        }
        catch (Exception ex) when (!context.Response.HasStarted)
        {
            await WriteAsync(context, ToError(ex));
        }
        catch (Exception ex)
        {
            // The status is already sent. Letting the exception escape makes the server abort the connection,
            // which tells the client the stream is incomplete.
            var error = ToError(ex);
            trace.StatusCode = error.StatusCode;
            trace.ErrorMessage = error.Message;
            throw;
        }
    }

    public static async Task WriteAsync(HttpContext context, GatewayError error, string? retryAfter = null)
    {
        context.RequestServices.GetRequiredService<RequestTrace>().ErrorMessage = error.Message;
        context.Response.Clear();
        context.Response.StatusCode = error.StatusCode;
        context.Response.ContentType = "application/json";
        if (retryAfter is not null)
        {
            context.Response.Headers.RetryAfter = retryAfter;
        }

        await context.Response.Body.WriteAsync(error.ToJsonUtf8(), context.RequestAborted);
    }

    private GatewayError ToError(Exception exception)
    {
        switch (exception)
        {
            case GatewayException gateway:
                return gateway.Error;
            case BadHttpRequestException bad: // e.g. body too large
                return new GatewayError(bad.StatusCode, "invalid_request_error", null, bad.Message);
            case HttpRequestException or IOException:
                logger.LogWarning(exception, "Upstream connection failed while reading the response");
                return GatewayError.Upstream(502, "upstream_unreachable", "The upstream provider closed the connection.");
            default:
                logger.LogError(exception, "Unhandled error while serving a gateway request");
                return new GatewayError(500, "server_error", "internal_error", "The gateway encountered an internal error.");
        }
    }
}
