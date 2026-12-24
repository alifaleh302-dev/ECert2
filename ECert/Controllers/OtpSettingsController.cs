using ECert.Models;
using ECert.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace ECert.Controllers;

/// <summary>
/// The one-time-code policy page (سياسة رموز التحقق). It edits the single <see cref="OtpPolicy"/>
/// row that <see cref="StudentOtpService"/> reads at runtime, so an IT administrator can retune the
/// code length, validity, attempt limit, send quota and resend delay without a redeploy. The same
/// policy governs WhatsApp and email, because a channel switch must not hand out a second quota. It
/// also carries the guest application limits, since an applicant has no student row to count against.
/// </summary>
[Authorize]
public class OtpSettingsController : Controller
{
    private readonly OtpPolicyService _policy;
    private readonly AuditLogService _audit;

    public OtpSettingsController(OtpPolicyService policy, AuditLogService audit)
    {
        _policy = policy;
        _audit = audit;
    }

    private string Actor => User.Identity?.Name ?? "System";

    private bool CanManage => User.IsSuperAdmin() || User.HasPermission(AdminPermissions.ManageSecuritySettings);

    [HttpGet]
    public async Task<IActionResult> Index(CancellationToken ct)
    {
        if (!CanManage) return Forbid();
        return View(await _policy.GetAsync(ct));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Save(OtpPolicy model, CancellationToken ct)
    {
        if (!CanManage) return Forbid();

        if (!ModelState.IsValid)
        {
            TempData["Error"] = "لم يُحفظ شيء: تحقق من القيم خارج النطاق المسموح.";
            return View(nameof(Index), model);
        }

        // A cooldown longer than the code's life leaves the student waiting for a code that already
        // expired, so the two settings have to stay ordered.
        if (model.ResendCooldownSeconds > model.TtlMinutes * 60)
        {
            ModelState.AddModelError(nameof(model.ResendCooldownSeconds),
                "مدة الانتظار قبل إعادة الإرسال يجب أن تكون أقل من صلاحية الرمز، وإلا انتهى الرمز قبل السماح بطلب جديد.");
            return View(nameof(Index), model);
        }

        await _policy.SaveAsync(model, Actor, ct);
        await _audit.LogAsync(Actor, "Update", "OtpPolicy", OtpPolicy.SingletonId, oldValues: null,
            newValues: $"length {model.CodeLength}, ttl {model.TtlMinutes}m, attempts {model.MaxAttempts}, " +
                       $"{model.MaxSendsPerWindow}/{model.WindowMinutes}m, cooldown {model.ResendCooldownSeconds}s, " +
                       $"guest {model.GuestMaxSendsPerWindow}/{model.GuestWindowMinutes}m, " +
                       $"{model.GuestMaxSendsPerHour}/h per phone, {model.GuestMaxSendsPerHourPerIp}/h per address, " +
                       $"guest sending {(model.GuestOtpSendingEnabled ? "on" : "off")}");
        TempData["Success"] = "تم حفظ سياسة رموز التحقق، وسرت على الواتساب والبريد فورًا.";
        return RedirectToAction(nameof(Index));
    }
}
