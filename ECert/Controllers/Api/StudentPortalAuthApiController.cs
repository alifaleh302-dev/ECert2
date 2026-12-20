using ECert.Models;
using ECert.Models.ApiModels;
using ECert.Services;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.RateLimiting;

namespace ECert.Controllers.Api;

public sealed record StudentCodeRequest(string? Identifier, string? Purpose);
public sealed record StudentCodeVerifyRequest(string? Token, string? Code);
public sealed record StudentPasswordLoginRequest(string? Identifier, string? Password);
public sealed record StudentSetPasswordRequest(string? PasswordSetupToken, string? NewPassword, string? ConfirmPassword);
public sealed record StudentRefreshRequest(string? RefreshToken);

/// <summary>
/// JSON sign-in for the mobile client. A password login or a completed OTP returns the portal cookie,
/// a short-lived bearer access token and a rotating refresh token; first-time accounts receive only a
/// short-lived password-setup token.
/// </summary>
[ApiController]
[Route("api/portal/auth")]
[AllowAnonymous]
public class StudentPortalAuthApiController : ControllerBase
{
    private readonly StudentLoginService _login;
    private readonly StudentAuthService _auth;
    private readonly StudentAccessTokenService _tokens;
    private readonly StudentPortalService _portal;

    public StudentPortalAuthApiController(
        StudentLoginService login, StudentAuthService auth, StudentAccessTokenService tokens,
        StudentPortalService portal)
    {
        _login = login;
        _auth = auth;
        _tokens = tokens;
        _portal = portal;
    }

    [HttpPost("request-code")]
    [IgnoreAntiforgeryToken]
    [EnableRateLimiting("student-otp")]
    public async Task<IActionResult> RequestCode([FromBody] StudentCodeRequest request, CancellationToken ct)
    {
        var purpose = NormalizePurpose(request.Purpose);
        var result = await _login.RequestAsync(
            request.Identifier, ClientAddressResolver.Resolve(HttpContext), purpose, ct);

        if (!result.Ok || result.Token is null)
            return Ok(ApiResponse.Fail(result.Error ?? "تعذر إرسال الرمز الآن."));

        return Ok(ApiResponse<object>.Ok(new
        {
            token = result.Token,
            maskedDestination = result.MaskedDestination,
            channel = result.Channel,
            purpose = result.Purpose,
            expiresInSeconds = (int)OtpPolicySnapshot.Ttl.TotalSeconds
        }, "أُرسل رمز التحقق."));
    }

    [HttpPost("verify-code")]
    [IgnoreAntiforgeryToken]
    [EnableRateLimiting("student-otp")]
    public async Task<IActionResult> VerifyCode([FromBody] StudentCodeVerifyRequest request, CancellationToken ct)
    {
        var verification = await _login.VerifyAsync(request.Token, request.Code, ct);
        if (!verification.Ok || verification.Student is null)
            return Ok(ApiResponse.Fail(verification.Error ?? "الرمز غير صحيح."));
        if (!StudentAuthService.IsEligible(verification.Student))
            return Ok(ApiResponse.Fail("الحساب غير متاح حاليًا."));

        if (StudentAccountInvitationService.IsStaffOtp(verification.Purpose))
            return Ok(ApiResponse.Fail("أكمل التحقق من صفحة الرابط في بوابة الطالب."));

        if (verification.Purpose == StudentOtpChallenge.PurposeChange)
            return Ok(ApiResponse.Fail("هذا الرمز مخصص لتغيير كلمة المرور من صفحة الملف الشخصي."));

        if (verification.Purpose is StudentOtpChallenge.PurposeSetup or StudentOtpChallenge.PurposeReset ||
            string.IsNullOrWhiteSpace(verification.Student.PasswordHash))
        {
            var mode = verification.Purpose == StudentOtpChallenge.PurposeReset
                ? StudentOtpChallenge.PurposeReset
                : StudentOtpChallenge.PurposeSetup;
            var profile = await _portal.GetProfileAsync(verification.Student.StudentId, ct);
            return Ok(ApiResponse<object>.Ok(new
            {
                requiresPasswordSetup = true,
                passwordSetupToken = _auth.CreatePasswordSetupToken(verification.Student, mode),
                purpose = mode,
                profile
            }, "أكمل تعيين كلمة المرور."));
        }

        return await CompleteLoginAsync(verification.Student, "تم تسجيل الدخول.", ct, interactive: true);
    }

    [HttpPost("login")]
    [IgnoreAntiforgeryToken]
    [EnableRateLimiting("student-otp")]
    public async Task<IActionResult> Login([FromBody] StudentPasswordLoginRequest request, CancellationToken ct)
    {
        var result = await _auth.AuthenticateAsync(request.Identifier, request.Password, ct);
        if (!result.Ok)
        {
            if (result.RequiresPasswordSetup)
                return Ok(ApiResponse<object>.Ok(new { requiresPasswordSetup = true },
                    result.Error ?? "فعّل الحساب برمز التحقق أولًا."));

            return Ok(ApiResponse<object>.Fail(result.Error ?? "بيانات الدخول غير صحيحة."));
        }

        return await CompleteLoginAsync(result.Student!, "تم تسجيل الدخول.", ct, interactive: true);
    }

    [HttpPost("set-password")]
    [IgnoreAntiforgeryToken]
    [EnableRateLimiting("student-otp")]
    public async Task<IActionResult> SetPassword([FromBody] StudentSetPasswordRequest request, CancellationToken ct)
    {
        var policyError = PasswordPolicy.Validate(request.NewPassword).FirstOrDefault();
        if (policyError is not null)
            return Ok(ApiResponse.Fail(policyError.ErrorMessage ?? "كلمة المرور لا تستوفي الشروط."));
        if (!string.Equals(request.NewPassword, request.ConfirmPassword, StringComparison.Ordinal))
            return Ok(ApiResponse.Fail("كلمتا المرور غير متطابقتين."));

        var student = await _auth.CompletePasswordSetupAsync(
            request.PasswordSetupToken, request.NewPassword!, ct);
        if (student is null)
            return Ok(ApiResponse.Fail("انتهت صلاحية جلسة تعيين كلمة المرور. ابدأ برمز تحقق جديد."));

        return await CompleteLoginAsync(student, "تم تعيين كلمة المرور.", ct);
    }

    [HttpPost("refresh")]
    [IgnoreAntiforgeryToken]
    public async Task<IActionResult> Refresh([FromBody] StudentRefreshRequest request, CancellationToken ct)
    {
        var result = await _auth.RefreshAsync(
            request.RefreshToken,
            ClientAddressResolver.Resolve(HttpContext),
            Request.Headers.UserAgent.ToString(),
            ct);

        if (!result.Ok || result.Student is null || result.RefreshToken is null)
            return Unauthorized(ApiResponse.Fail(result.Error ?? "انتهت صلاحية الجلسة."));

        await SignInStudentAsync(result.Student);
        var profile = await _portal.GetProfileAsync(result.Student.StudentId, ct);
        var access = _tokens.Create(result.Student);
        return Ok(ApiResponse<object>.Ok(new
        {
            requiresPasswordSetup = false,
            accessToken = access.Token,
            accessTokenExpiresAt = access.ExpiresAt.UtcDateTime,
            profile,
            refreshToken = result.RefreshToken,
            refreshTokenExpiresAt = result.RefreshExpiresAt
        }, "تم تجديد الجلسة."));
    }

    [HttpPost("logout")]
    [IgnoreAntiforgeryToken]
    public async Task<IActionResult> Logout(
        [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] StudentRefreshRequest? request,
        CancellationToken ct)
    {
        var id = User.StudentId() ??
            await _auth.FindStudentIdByRefreshTokenAsync(request?.RefreshToken, ct);
        if (id is not null)
            await _auth.RevokeAllRefreshTokensAsync(id.Value, ct);

        await HttpContext.SignOutAsync(StudentAuth.Scheme);
        return Ok(ApiResponse.Ok("تم تسجيل الخروج."));
    }

    private async Task<IActionResult> CompleteLoginAsync(Student student, string message, CancellationToken ct, bool interactive = false)
    {
        await SignInStudentAsync(student);
        var refresh = await _auth.IssueRefreshTokenAsync(student,
            ClientAddressResolver.Resolve(HttpContext), Request.Headers.UserAgent.ToString(), ct);
        var profile = await _portal.GetProfileAsync(student.StudentId, ct);
        var access = _tokens.Create(student);
        if (interactive) await _auth.RecordInteractiveLoginAsync(student.StudentId, isApp: true, ct);

        return Ok(ApiResponse<object>.Ok(new
        {
            requiresPasswordSetup = false,
            accessToken = access.Token,
            accessTokenExpiresAt = access.ExpiresAt.UtcDateTime,
            profile,
            refreshToken = refresh.Token,
            refreshTokenExpiresAt = refresh.ExpiresAt
        }, message));
    }

    private async Task SignInStudentAsync(Student student)
    {
        await HttpContext.SignInAsync(
            StudentAuth.Scheme,
            StudentAuth.BuildPrincipal(student),
            new AuthenticationProperties
            {
                IsPersistent = true,
                AllowRefresh = true,
                ExpiresUtc = DateTimeOffset.UtcNow.AddDays(30)
            });
    }

    private static string NormalizePurpose(string? purpose) => purpose switch
    {
        StudentOtpChallenge.PurposeSetup => StudentOtpChallenge.PurposeSetup,
        StudentOtpChallenge.PurposeReset => StudentOtpChallenge.PurposeReset,
        StudentOtpChallenge.PurposeChange => StudentOtpChallenge.PurposeChange,
        _ => StudentOtpChallenge.PurposeLogin
    };
}
