using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.AspNetCore.Mvc.ViewFeatures.Infrastructure;
using Microsoft.Extensions.Options;

namespace ECert.Services;

/// <summary>
/// The default cookie TempData provider deletes its cookie on every request, even when there is no
/// TempData. That response header prevents output caching of public pages. Skip the delete when the
/// request never carried the cookie; real flash messages still work and are cleared normally.
/// </summary>
public sealed class NoEmptyCookieTempDataProvider : ITempDataProvider
{
    private readonly CookieTempDataProvider _inner;

    public NoEmptyCookieTempDataProvider(
        IDataProtectionProvider dataProtectionProvider,
        ILoggerFactory loggerFactory,
        IOptions<CookieTempDataProviderOptions> options,
        TempDataSerializer serializer)
    {
        _inner = new CookieTempDataProvider(dataProtectionProvider, loggerFactory, options, serializer);
    }

    public IDictionary<string, object> LoadTempData(HttpContext context) =>
        _inner.LoadTempData(context);

    public void SaveTempData(HttpContext context, IDictionary<string, object> values)
    {
        if (values.Count == 0 && !context.Request.Cookies.ContainsKey(CookieTempDataProvider.CookieName))
            return;

        _inner.SaveTempData(context, values);
    }
}
