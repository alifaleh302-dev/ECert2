using Microsoft.AspNetCore.OutputCaching;

namespace ECert.Services;

/// <summary>
/// Caches only anonymous public pages. A portal or staff cookie can change the rendered page
/// (for example the student's batch state), so those requests bypass the shared cache entirely.
/// </summary>
public sealed class AnonymousPublicOutputCachePolicy : IOutputCachePolicy
{
    public ValueTask CacheRequestAsync(OutputCacheContext context, CancellationToken cancellationToken)
    {
        var request = context.HttpContext.Request;
        var cacheable = HttpMethods.IsGet(request.Method) || HttpMethods.IsHead(request.Method);
        context.EnableOutputCaching = cacheable && !HasIdentity(request);
        context.AllowCacheLookup = context.EnableOutputCaching;
        context.AllowCacheStorage = context.EnableOutputCaching;
        context.AllowLocking = true;
        return ValueTask.CompletedTask;
    }

    /// <summary>
    /// Requests that carry an identity or a one-shot message must not share the anonymous cache.
    /// </summary>
    public static bool HasIdentity(HttpRequest request) =>
        request.Headers.Authorization.Count > 0 ||
        request.Cookies.ContainsKey(StudentAuth.CookieName) ||
        request.Cookies.Keys.Any(key =>
            key.StartsWith(".AspNetCore.Cookies", StringComparison.OrdinalIgnoreCase) ||
            key.StartsWith(".AspNetCore.Antiforgery", StringComparison.OrdinalIgnoreCase) ||
            key.StartsWith(".AspNetCore.Mvc.CookieTempDataProvider", StringComparison.OrdinalIgnoreCase));

    public ValueTask ServeFromCacheAsync(OutputCacheContext context, CancellationToken cancellationToken) =>
        ValueTask.CompletedTask;

    public ValueTask ServeResponseAsync(OutputCacheContext context, CancellationToken cancellationToken)
    {
        if (context.HttpContext.Response.StatusCode != StatusCodes.Status200OK)
            context.AllowCacheStorage = false;

        return ValueTask.CompletedTask;
    }
}
