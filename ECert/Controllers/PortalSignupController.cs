using ECert.Models;
using ECert.Models.ViewModels;
using ECert.Services;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace ECert.Controllers;

/// <summary>
/// Self-service account creation in four steps: channel, code, identity, password. A number that
/// already owns a password is reported right after the code, before any data is requested.
/// </summary>
[Route("portal/signup")]
public class PortalSignupController : Controller
{
    private const string TokenKey = "signup_token";
    private const string MaskKey = "signup_mask";
    private const string VerificationKey = "signup_verification";
    private const string PhoneKey = "signup_phone";
    private const string ModeKey = "signup_mode";
    private const string DetailsKey = "signup_details";

    private readonly PortalSignupService _signup;
    private readonly StudentAuthService _auth;

    public PortalSignupController(PortalSignupService signup, StudentAuthService auth)
    {
        _signup = signup;
        _auth = auth;
    }

    [HttpGet("")]
    public async Task<IActionResult> Index(string? phone = null)
    {
        var student = await HttpContext.AuthenticateAsync(StudentAuth.Scheme);
        if (student.Succeeded && student.Principal?.StudentId() is not null)
            return Redirect("/portal");
        ViewData["Notice"] = TempData["portal_login_notice"] as string;
        return View(new PortalSignupPhoneViewModel { Phone = phone ?? string.Empty });
    }

    [HttpPost("send")]
    [ValidateAntiForgeryToken]
    [EnableRateLimiting("portal-signup")]
    public async Task<IActionResult> Send(PortalSignupPhoneViewModel model, CancellationToken ct)
    {
        if (!ModelState.IsValid) return View(nameof(Index), model);

        var start = await _signup.StartAsync(model.Phone, ClientAddressResolver.Resolve(HttpContext), ct);
        if (!start.Ok)
        {
            model.Error = start.Error;
            model.RetryAfterSeconds = start.RetryAfterSeconds;
            return View(nameof(Index), model);
        }

        TempData[TokenKey] = start.Token;
        TempData[MaskKey] = start.MaskedPhone;
        return RedirectToAction(nameof(Verify));
    }

    [HttpGet("verify")]
    public IActionResult Verify()
    {
        var token = TempData[TokenKey] as string;
        if (string.IsNullOrWhiteSpace(token)) return RedirectToAction(nameof(Index));

        TempData.Keep(TokenKey);
        TempData.Keep(MaskKey);
        return View(new PortalSignupVerifyViewModel
        {
            Token = token,
            MaskedPhone = TempData[MaskKey] as string ?? string.Empty
        });
    }

    [HttpPost("verify")]
    [ValidateAntiForgeryToken]
    [EnableRateLimiting("portal-signup")]
    public async Task<IActionResult> Verify(PortalSignupVerifyViewModel model, CancellationToken ct)
    {
        if (!ModelState.IsValid) return View(model);

        var result = await _signup.VerifyAsync(model.Token, model.Code, ct);
        if (!result.Ok)
        {
            model.Error = result.Error;
            return View(model);
        }

        if (result.Mode == SignupMode.Exists)
            return View("Exists", new PortalSignupExistsViewModel { MaskedPhone = result.MaskedPhone });

        TempData[VerificationKey] = result.VerificationId;
        TempData[PhoneKey] = result.Phone;
        TempData[ModeKey] = result.Mode.ToString();
        return RedirectToAction(nameof(Details));
    }

    [HttpGet("details")]
    public async Task<IActionResult> Details(CancellationToken ct)
    {
        if (TempData[VerificationKey] is not int) return RedirectToAction(nameof(Index));
        TempData.Keep(VerificationKey);
        TempData.Keep(PhoneKey);
        TempData.Keep(ModeKey);

        var model = await _signup.PrefillAsync(await ExistingStudentIdAsync(ct), ct);
        model.Token = TempData[VerificationKey]?.ToString() ?? string.Empty;
        return View(model);
    }

    [HttpPost("details")]
    [ValidateAntiForgeryToken]
    [EnableRateLimiting("portal-signup")]
    public async Task<IActionResult> Details(PortalSignupDetailsViewModel model, CancellationToken ct)
    {
        if (TempData[VerificationKey] is not int) return RedirectToAction(nameof(Index));
        TempData.Keep(VerificationKey);
        TempData.Keep(PhoneKey);
        TempData.Keep(ModeKey);

        var details = ToDetails(model);
        var invalid = await _signup.ValidateDetailsAsync(details, ct);
        if (invalid is not null) ModelState.AddModelError(string.Empty, invalid);

        if (!ModelState.IsValid)
        {
            await _signup.FillListsAsync(model, ct);
            return View(model);
        }

        TempData[DetailsKey] = System.Text.Json.JsonSerializer.Serialize(details);
        return RedirectToAction(nameof(Password));
    }

    [HttpGet("password")]
    public IActionResult Password()
    {
        if (TempData[DetailsKey] is not string) return RedirectToAction(nameof(Index));
        TempData.Keep(DetailsKey);
        TempData.Keep(VerificationKey);
        TempData.Keep(PhoneKey);
        return View(new PortalSignupPasswordViewModel());
    }

    [HttpPost("password")]
    [ValidateAntiForgeryToken]
    [EnableRateLimiting("portal-signup")]
    public async Task<IActionResult> Complete(PortalSignupPasswordViewModel model, CancellationToken ct)
    {
        if (TempData[VerificationKey] is not int verificationId || TempData[PhoneKey] is not string phone ||
            TempData[DetailsKey] is not string json)
            return RedirectToAction(nameof(Index));

        if (!ModelState.IsValid)
        {
            TempData.Keep(VerificationKey);
            TempData.Keep(PhoneKey);
            TempData.Keep(DetailsKey);
            return View(nameof(Password), model);
        }

        var details = System.Text.Json.JsonSerializer.Deserialize<SignupDetails>(json);
        if (details is null) return RedirectToAction(nameof(Index));

        var result = await _signup.CompleteAsync(verificationId, phone, details, model.NewPassword, ct);
        if (!result.Ok || result.StudentId is null)
        {
            model.Error = result.Error;
            TempData.Keep(VerificationKey);
            TempData.Keep(PhoneKey);
            TempData.Keep(DetailsKey);
            return View(nameof(Password), model);
        }

        var student = await _auth.FindByIdAsync(result.StudentId.Value, ct);
        if (student is null) return RedirectToAction(nameof(Index));

        await HttpContext.SignInAsync(
            StudentAuth.Scheme,
            StudentAuth.BuildPrincipal(student),
            new AuthenticationProperties
            {
                IsPersistent = true,
                AllowRefresh = true,
                ExpiresUtc = DateTimeOffset.UtcNow.AddDays(30)
            });

        TempData.Remove(DetailsKey);
        TempData["portal_profile_notice"] = result.LinkedApplications > 0
            ? $"تم إنشاء حسابك وربط {result.LinkedApplications} من طلباتك السابقة. أهلًا بك."
            : "تم إنشاء حسابك. أهلًا بك في بوابة الطالب.";
        return Redirect("/portal");
    }

    private async Task<int?> ExistingStudentIdAsync(CancellationToken ct)
    {
        if (TempData[ModeKey] as string != nameof(SignupMode.Complete) ||
            TempData[PhoneKey] is not string phone)
            return null;

        var student = await _signup.FindStudentByPhoneAsync(phone, ct);
        return student?.StudentId;
    }

    private static SignupDetails ToDetails(PortalSignupDetailsViewModel model) => new(
        model.FullNameArabic, model.FullNameEnglish, model.Gender,
        model.UniversityId, model.CollegeId, model.AcademicSpecializationId, model.AcademicLevel, model.Email);
}
