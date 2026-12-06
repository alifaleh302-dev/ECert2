using System.Net;
using System.Text.RegularExpressions;

namespace ECert.Tests.Infrastructure;

/// <summary>Drives the public guest flow (form → review → submit) without phone verification.</summary>
public static class GuestRegistrationFlow
{
    public static string HiddenValue(string html, string name)
    {
        var match = Regex.Match(html, $"name=\"{Regex.Escape(name)}\"\\s+value=\"([^\"]*)\"");
        if (!match.Success)
            throw new InvalidOperationException($"hidden input '{name}' not found");
        return WebUtility.HtmlDecode(match.Groups[1].Value);
    }

    public static async Task<(string DraftToken, string Html)> StartWithHtmlAsync(
        AppClient client, int courseId, IDictionary<string, string> fields)
    {
        var response = await client.PostFormAsync(
            $"/Registration/Register?courseId={courseId}",
            "/Registration/Register",
            fields);
        response.EnsureSuccessStatusCode();
        var html = await response.Content.ReadAsStringAsync();
        return (HiddenValue(html, "draftToken"), html);
    }

    public static async Task<HttpResponseMessage> SubmitAsync(
        AppClient client, int courseId, string draftToken)
    {
        return await client.PostFormAsync(
            $"/Registration/Register?courseId={courseId}",
            "/Registration/SubmitGuest",
            new Dictionary<string, string>
            {
                ["draftToken"] = draftToken
            });
    }
}
