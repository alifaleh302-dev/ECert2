using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace ECert.Services.Options;

/// <summary>
/// The certificate/receipt signing secret. Bound from <c>CERT_HMAC_SECRET</c> and validated at
/// startup so a production host cannot boot with a missing or trivially short key.
/// </summary>
public sealed class HmacSecretOptions
{
    public string? Secret { get; set; }
}

/// <summary>The absolute public URL used to build verification links and QR codes.</summary>
public sealed class PublicBaseUrlOptions
{
    public string? PublicBaseUrl { get; set; }
}

/// <summary>The ASP.NET Core <c>AllowedHosts</c> setting, validated for production deployments.</summary>
public sealed class AllowedHostsOptions
{
    public string? AllowedHosts { get; set; }
}

/// <summary>
/// Rejects a missing or short <c>CERT_HMAC_SECRET</c> in Production. Development and Test stay
/// permissive so local runs and the integration suite keep working without secrets.
/// </summary>
public sealed class HmacSecretOptionsValidator(IHostEnvironment environment)
    : IValidateOptions<HmacSecretOptions>
{
    public const int MinimumLength = 32;

    public ValidateOptionsResult Validate(string? name, HmacSecretOptions options)
    {
        if (!environment.IsProduction())
            return ValidateOptionsResult.Success;

        if (string.IsNullOrWhiteSpace(options.Secret))
        {
            return ValidateOptionsResult.Fail(
                "CERT_HMAC_SECRET must be set in Production; it signs certificates and receipts.");
        }

        if (options.Secret.Trim().Length < MinimumLength)
        {
            return ValidateOptionsResult.Fail(
                $"CERT_HMAC_SECRET must be at least {MinimumLength} characters in Production.");
        }

        return ValidateOptionsResult.Success;
    }
}

/// <summary>
/// Requires <c>CertificateSecurity:PublicBaseUrl</c> (or <c>PUBLIC_BASE_URL</c>) to be an absolute
/// HTTPS URL in Production, so verification links and QR codes never fall back to a spoofable Host.
/// </summary>
public sealed class PublicBaseUrlOptionsValidator(IHostEnvironment environment)
    : IValidateOptions<PublicBaseUrlOptions>
{
    public ValidateOptionsResult Validate(string? name, PublicBaseUrlOptions options)
    {
        if (!environment.IsProduction())
            return ValidateOptionsResult.Success;

        var value = options.PublicBaseUrl?.Trim();
        if (string.IsNullOrWhiteSpace(value) ||
            !Uri.TryCreate(value, UriKind.Absolute, out var uri) ||
            !string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            return ValidateOptionsResult.Fail(
                "CertificateSecurity:PublicBaseUrl (or PUBLIC_BASE_URL) must be an absolute https URL in Production.");
        }

        return ValidateOptionsResult.Success;
    }
}

/// <summary>
/// Rejects the catch-all <c>AllowedHosts: "*"</c> and an empty list in Production so the host
/// filter cannot be bypassed with an arbitrary Host header.
/// </summary>
public sealed class AllowedHostsOptionsValidator(IHostEnvironment environment)
    : IValidateOptions<AllowedHostsOptions>
{
    public ValidateOptionsResult Validate(string? name, AllowedHostsOptions options)
    {
        if (!environment.IsProduction())
            return ValidateOptionsResult.Success;

        var value = options.AllowedHosts?.Trim();
        if (string.IsNullOrWhiteSpace(value) || value == "*")
        {
            return ValidateOptionsResult.Fail(
                "AllowedHosts must not be \"*\" or empty in Production; list the public host names.");
        }

        return ValidateOptionsResult.Success;
    }
}
