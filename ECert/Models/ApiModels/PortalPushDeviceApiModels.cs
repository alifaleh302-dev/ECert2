namespace ECert.Models.ApiModels;

/// <summary>Registration payload sent by the mobile app after Firebase issues a device token.</summary>
public sealed class PortalPushDeviceApiRequest
{
    public string Token { get; set; } = string.Empty;
    public string Platform { get; set; } = string.Empty;
    public string? DeviceName { get; set; }
    public string? AppVersion { get; set; }
}

public sealed class PortalPushDeviceApiResponse
{
    public int DeviceId { get; set; }
}
