namespace ECert.Services.Options;

/// <summary>
/// Firebase Admin credentials for mobile push. Provide either the service-account JSON inline
/// (for a secret manager) or a path to the JSON file; never commit the file.
/// </summary>
public sealed class FirebasePushOptions
{
    public const string SectionName = "Firebase";

    public string? ServiceAccountJson { get; set; }

    public string? ServiceAccountJsonPath { get; set; }

    public string? ProjectId { get; set; }

    public bool HasCredentials =>
        !string.IsNullOrWhiteSpace(ServiceAccountJson) ||
        !string.IsNullOrWhiteSpace(ServiceAccountJsonPath);
}
