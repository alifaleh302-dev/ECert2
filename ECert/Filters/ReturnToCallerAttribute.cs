using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;

namespace ECert.Filters;

/// <summary>
/// Sends the user back to the page that posted the form (field <c>returnUrl</c>, local URLs only)
/// instead of the action's usual redirect, so a decision can be taken from the approvals inbox.
/// </summary>
public sealed class ReturnToCallerAttribute : ActionFilterAttribute
{
    public override void OnActionExecuted(ActionExecutedContext context)
    {
        var request = context.HttpContext.Request;
        if (context.Result is not RedirectToActionResult || !request.HasFormContentType
            || context.Controller is not Controller controller) return;

        var returnUrl = request.Form["returnUrl"].ToString();
        if (controller.Url.IsLocalUrl(returnUrl))
            context.Result = new LocalRedirectResult(returnUrl);
    }
}
