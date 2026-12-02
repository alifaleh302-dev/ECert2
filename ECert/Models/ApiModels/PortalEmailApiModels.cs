namespace ECert.Models.ApiModels;

public sealed record PortalAntiforgeryToken(string Token);

public sealed record PortalEmailOtpTicket(
    string Token,
    string MaskedDestination,
    string Email,
    string Channel);

public sealed class PortalEmailVerifyApiRequest
{
    public string Token { get; set; } = string.Empty;
    public string Code { get; set; } = string.Empty;
    public string Email { get; set; } = string.Empty;
}
