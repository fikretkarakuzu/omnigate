using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Options;

namespace OmniGate.Api.Admin;

/// <summary>Requires <see cref="AdminOptions.ApiKey"/> in the <c>X-Admin-Key</c> header.</summary>
public sealed class AdminApiKeyMiddleware(RequestDelegate next, IOptions<AdminOptions> options)
{
    public const string Header = "X-Admin-Key";

    private readonly byte[] _expectedHash = Hash(options.Value.ApiKey);

    public Task InvokeAsync(HttpContext context)
    {
        // Responses can contain a newly issued client key.
        context.Response.Headers.CacheControl = "no-store";

        // Comparing hashes in constant time reveals neither the content nor the length of the key.
        if (CryptographicOperations.FixedTimeEquals(Hash(context.Request.Headers[Header].ToString()), _expectedHash))
        {
            return next(context);
        }

        context.Response.StatusCode = StatusCodes.Status401Unauthorized;
        return Task.CompletedTask;
    }

    private static byte[] Hash(string key) => SHA256.HashData(Encoding.UTF8.GetBytes(key));
}
