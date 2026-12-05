using System.Security.Claims;

namespace ECert.Services;

/// <summary>
/// The student portal's own cookie scheme. It is deliberately separate from the staff cookie: a
/// student session can never satisfy an administrative <c>[Authorize]</c> check, and signing out of
/// one portal never touches the other.
/// </summary>
public static class StudentAuth
{
    public const string Scheme = "StudentPortal";

    /// <summary>
    /// Stateless bearer scheme used by the mobile client. Kept separate from the portal cookie so a
    /// request may present either credential without weakening the other.
    /// </summary>
    public const string BearerScheme = "StudentBearer";

    /// <summary>Comma-separated list accepted by <c>[Authorize(AuthenticationSchemes = ...)]</c>.</summary>
    public const string ApiSchemes = Scheme + "," + BearerScheme;

    public const string CookieName = "ecert_student";
    public const string LoginPath = "/portal/login";

    public const string StudentIdClaim = "student_id";
    public const string StudentNumberClaim = "student_number";
    public const string PasswordStampClaim = "portal_password_stamp";

    public const string Role = "Student";

    public static int? StudentId(this ClaimsPrincipal user)
    {
        var value = user.FindFirstValue(StudentIdClaim);
        return int.TryParse(value, out var id) && id > 0 ? id : null;
    }

    public static string DisplayName(this ClaimsPrincipal user) =>
        user.FindFirstValue(ClaimTypes.Name) ?? "طالب";

    public static ClaimsPrincipal BuildPrincipal(ECert.Models.Student student) =>
        new(new ClaimsIdentity(new[]
        {
            new Claim(ClaimTypes.NameIdentifier, student.StudentId.ToString()),
            new Claim(ClaimTypes.Name, DisplayNameOf(student)),
            new Claim(ClaimTypes.Role, Role),
            new Claim(StudentIdClaim, student.StudentId.ToString()),
            new Claim(StudentNumberClaim, student.StudentNumber),
            new Claim(PasswordStampClaim, PasswordStamp(student)),
            new Claim("phone", student.Phone),
            new Claim("email", student.Email ?? string.Empty)
        }, Scheme));

    public static string PasswordStamp(ECert.Models.Student student) =>
        PasswordStamp(student.PasswordUpdatedAt);

    public static string PasswordStamp(DateTime? updatedAt) =>
        updatedAt is null ? string.Empty : (updatedAt.Value.Ticks / TimeSpan.TicksPerMillisecond).ToString();

    public static string DisplayNameOf(ECert.Models.Student student)
    {
        if (!string.IsNullOrWhiteSpace(student.FullNameArabic)) return student.FullNameArabic;
        if (!string.IsNullOrWhiteSpace(student.FullName)) return student.FullName;
        return student.FullNameEnglish ?? "طالب";
    }
}
