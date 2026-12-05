using ECert.Models.ApiModels;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;

namespace ECert.Filters;

/// <summary>
/// Validates the antiforgery token for JSON endpoints, where the token arrives in the header
/// configured by <c>AntiforgeryOptions.HeaderName</c> rather than a form field. Failures return a
/// JSON <see cref="ApiResponse"/> instead of the default HTML error page.
/// </summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method)]
public sealed class ValidateAntiforgeryHeaderAttribute : Attribute, IAsyncAuthorizationFilter
{
    public async Task OnAuthorizationAsync(AuthorizationFilterContext context)
    {
        // A bearer token is an explicit credential a browser never attaches automatically, so the
        // cross-site request this check defends against does not apply to the mobile client.
        if (context.HttpContext.Request.Headers.Authorization.ToString()
            .StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
            return;

        var antiforgery = context.HttpContext.RequestServices.GetRequiredService<IAntiforgery>();
        try
        {
            await antiforgery.ValidateRequestAsync(context.HttpContext);
        }
        catch (AntiforgeryValidationException)
        {
            context.Result = new BadRequestObjectResult(
                ApiResponse.Fail("رمز الحماية (CSRF) غير صالح أو منتهي. حدّث الصفحة وأعد المحاولة."));
        }
    }
}
