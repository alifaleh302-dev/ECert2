using ECert.Data;
using ECert.Filters;
using ECert.Models;
using ECert.Models.ApiModels;
using ECert.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;

namespace ECert.Controllers.Api;

/// <summary>
/// Registers the Firebase installation tokens that receive a student's portal notifications.
/// Tokens are unique per installation; a token that moves to another signed-in student is
/// reassigned instead of duplicated so the previous account stops receiving that device's pushes.
/// </summary>
[ApiController]
[Route("api/portal/push-devices")]
[Authorize(AuthenticationSchemes = StudentAuth.ApiSchemes)]
public class StudentPushDevicesApiController : ControllerBase
{
    private const int MinTokenLength = 20;
    private const int MaxTokenLength = 512;

    private readonly ECertDbContext _db;
    private readonly AuditLogService _audit;

    public StudentPushDevicesApiController(ECertDbContext db, AuditLogService audit)
    {
        _db = db;
        _audit = audit;
    }

    [HttpPost]
    [ValidateAntiforgeryHeader]
    [EnableRateLimiting("portal-push-devices")]
    public async Task<IActionResult> Register(
        [FromBody] PortalPushDeviceApiRequest request, CancellationToken ct)
    {
        var studentId = User.StudentId();
        if (studentId is null) return Unauthorized(ApiResponse.Fail("يجب تسجيل الدخول أولاً"));

        var error = Validate(request, out var token, out var platform, out var deviceName, out var appVersion);
        if (error is not null) return BadRequest(ApiResponse.Fail(error));

        var now = DateTime.Now;
        var device = await _db.StudentPushDevices
            .FirstOrDefaultAsync(d => d.Token == token, ct);

        if (device is null)
        {
            device = new StudentPushDevice
            {
                StudentId = studentId.Value,
                Token = token,
                Platform = platform,
                DeviceName = deviceName,
                AppVersion = appVersion,
                CreatedAt = now,
                LastSeenAt = now,
                IsActive = true
            };
            _db.StudentPushDevices.Add(device);
        }
        else
        {
            device.StudentId = studentId.Value;
            device.Platform = platform;
            device.DeviceName = deviceName;
            device.AppVersion = appVersion;
            device.LastSeenAt = now;
            device.IsActive = true;
        }

        try
        {
            await _db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            // Two installations can register the same token at once; keep the winner and refresh it.
            _db.Entry(device).State = EntityState.Detached;
            device = await _db.StudentPushDevices.FirstAsync(d => d.Token == token, ct);
            device.StudentId = studentId.Value;
            device.Platform = platform;
            device.DeviceName = deviceName;
            device.AppVersion = appVersion;
            device.LastSeenAt = now;
            device.IsActive = true;
            await _db.SaveChangesAsync(ct);
        }

        await _audit.LogAsync(
            User.DisplayName(), "RegisterPushDevice", "Student", studentId.Value,
            newValues: $"{platform};{deviceName}", ip: ClientAddressResolver.Resolve(HttpContext));

        return Ok(ApiResponse<PortalPushDeviceApiResponse>.Ok(
            new PortalPushDeviceApiResponse { DeviceId = device.Id },
            "تم تفعيل إشعارات الجهاز."));
    }

    [HttpDelete]
    [ValidateAntiforgeryHeader]
    [EnableRateLimiting("portal-push-devices")]
    public async Task<IActionResult> Unregister(
        [FromBody] PortalPushDeviceApiRequest request, CancellationToken ct)
    {
        var studentId = User.StudentId();
        if (studentId is null) return Unauthorized(ApiResponse.Fail("يجب تسجيل الدخول أولاً"));

        var token = (request.Token ?? string.Empty).Trim();
        if (token.Length is < MinTokenLength or > MaxTokenLength)
            return BadRequest(ApiResponse.Fail("رمز الجهاز غير صالح."));

        var device = await _db.StudentPushDevices
            .FirstOrDefaultAsync(d => d.Token == token && d.StudentId == studentId.Value, ct);
        if (device is not null)
        {
            _db.StudentPushDevices.Remove(device);
            await _db.SaveChangesAsync(ct);
            await _audit.LogAsync(
                User.DisplayName(), "UnregisterPushDevice", "Student", studentId.Value,
                ip: ClientAddressResolver.Resolve(HttpContext));
        }

        return Ok(ApiResponse.Ok("تم إيقاف إشعارات الجهاز."));
    }

    private static string? Validate(
        PortalPushDeviceApiRequest request,
        out string token,
        out string platform,
        out string? deviceName,
        out string? appVersion)
    {
        token = (request.Token ?? string.Empty).Trim();
        platform = (request.Platform ?? string.Empty).Trim().ToLowerInvariant();
        deviceName = TrimTo(request.DeviceName, 120);
        appVersion = TrimTo(request.AppVersion, 40);

        if (token.Length is < MinTokenLength or > MaxTokenLength || token.Any(char.IsControl))
            return "رمز الجهاز غير صالح.";

        if (platform is not ("android" or "ios"))
            return "نظام الجهاز غير مدعوم.";

        return null;
    }

    private static string? TrimTo(string? value, int maxLength)
    {
        var trimmed = value?.Trim();
        if (string.IsNullOrEmpty(trimmed)) return null;
        return trimmed.Length <= maxLength ? trimmed : trimmed[..maxLength];
    }
}
