using System.Text.Json;
using ECert.Data;
using ECert.Models;
using ECert.Services.Options;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace ECert.Services;

public sealed record StudentInviteRow(int Id, string Name, bool Eligible, string? Channel, string? Mask, string? Reason);
public sealed record StudentInviteResult(int Id, string Name, string Status);
public sealed record StudentInviteContact(string Channel, string Destination, DateTime VerifiedAt);

public sealed class StudentAccountInvitationService(
    ECertDbContext db, IStudentMessageSender sender, IOptions<PublicBaseUrlOptions> publicUrl,
    IDataProtectionProvider protection, AuditLogService audit, ILogger<StudentAccountInvitationService> logger)
{
    public const int MaxSelection = 50;
    public const string StaffSetup = "StaffSetup";
    public const string StaffReset = "StaffReset";
    public static bool IsStaffOtp(string purpose) => purpose is StaffSetup or StaffReset;
    public static string StaffOtpPurpose(string standardPurpose) =>
        standardPurpose == StudentOtpChallenge.PurposeSetup ? StaffSetup : StaffReset;
    public static bool MatchesCurrentContact(Student student, string channel, string destination) =>
        VerifiedContact(student) is { } verified && verified.Channel == channel && verified.Destination == destination;

    private static readonly TimeSpan ReviewLifetime = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan InvitationLifetime = TimeSpan.FromHours(24);
    private static readonly TimeSpan ResendDelay = TimeSpan.FromMinutes(2);
    private readonly ITimeLimitedDataProtector _reviews = protection.CreateProtector("ECert.StaffStudentInvite.Review.v1").ToTimeLimitedDataProtector();
    private readonly ITimeLimitedDataProtector _invitations = protection.CreateProtector("ECert.StaffStudentInvite.Visitor.v1").ToTimeLimitedDataProtector();

    public sealed record ReviewedStudent(int Id, StudentInviteContact Contact, DateTime? PasswordUpdatedAt);
    public sealed record StaffReview(Guid Id, string Actor, string Purpose, ReviewedStudent[] Students);
    public sealed record VisitorLink(Guid Id, int StudentId, string Purpose, StudentInviteContact Contact, DateTime? PasswordUpdatedAt);

    public static string AccountState(Student student) =>
        student.Status == StudentStatuses.Merged || student.MergedIntoStudentId is not null ? "ملف مدموج" :
        student.Status == StudentStatuses.Inactive ? "معطّل" : student.HasPassword() ? "نشط" : "غير مفعّل";

    public static StudentInviteContact? VerifiedContact(Student student)
    {
        if (student.EmailVerifiedAt is { } emailTime && StudentLoginService.Resolve(student.Email) is { } email &&
            email.Channel == StudentOtpChallenge.EmailChannel)
            return new(email.Channel, email.Destination, emailTime);
        if (student.PhoneVerifiedAt is { } phoneTime && StudentLoginService.Resolve(student.Phone) is { } phone &&
            phone.Channel == StudentOtpChallenge.WhatsAppChannel)
            return new(phone.Channel, phone.Destination, phoneTime);
        return null;
    }

    public static string ChannelLabel(string channel) => channel == StudentOtpChallenge.EmailChannel ? "البريد الموثّق" : "واتساب الموثّق";

    public static string? SkipReason(Student student, string purpose)
    {
        if (!StudentAuthService.IsEligible(student)) return "الحساب معطّل أو الملف مدموج";
        if (purpose == StudentOtpChallenge.PurposeSetup && student.HasPassword()) return "الحساب موجود بالفعل";
        if (purpose == StudentOtpChallenge.PurposeReset && !student.HasPassword()) return "الحساب غير مفعّل بعد";
        return VerifiedContact(student) is null ? "لا توجد جهة اتصال موثّقة" : null;
    }

    public static bool ValidPurpose(string? purpose) => purpose is StudentOtpChallenge.PurposeSetup or StudentOtpChallenge.PurposeReset;

    public (StudentInviteRow[] Rows, string? ReviewToken) Prepare(string actor, string purpose, IReadOnlyList<Student> students)
    {
        var targets = new List<ReviewedStudent>();
        var rows = students.Select(s =>
        {
            var reason = SkipReason(s, purpose);
            var contact = reason is null ? VerifiedContact(s) : null;
            if (contact is not null) targets.Add(new(s.StudentId, contact, s.PasswordUpdatedAt));
            return new StudentInviteRow(s.StudentId, s.FullName, contact is not null,
                contact is null ? null : ChannelLabel(contact.Channel),
                contact is null ? null : StudentOtpService.Mask(contact.Destination, contact.Channel), reason);
        }).ToArray();
        return (rows, targets.Count == 0 ? null : _reviews.Protect(
            JsonSerializer.Serialize(new StaffReview(Guid.NewGuid(), actor, purpose, targets.ToArray())), ReviewLifetime));
    }

    public StaffReview? ReadReview(string? value, string actor)
    {
        var review = Unprotect<StaffReview>(_reviews, value);
        return review is not null && review.Actor == actor && ValidPurpose(review.Purpose) &&
            review.Students.Length is > 0 and <= MaxSelection ? review : null;
    }

    public async Task<StudentInviteResult> SendAsync(StaffReview review, ReviewedStudent target, Student student,
        string actorDisplayName, CancellationToken ct)
    {
        StudentInviteResult Result(string status) => new(target.Id, student.FullName, status);
        if (SkipReason(student, review.Purpose) is not null || student.PasswordUpdatedAt != target.PasswordUpdatedAt ||
            VerifiedContact(student) != target.Contact)
            return Result("تغيّرت الأهلية أو الوجهة؛ أعد المراجعة");

        if (!Uri.TryCreate(publicUrl.Value.PublicBaseUrl?.Trim(), UriKind.Absolute, out var origin) ||
            origin.Scheme != Uri.UriSchemeHttps || origin.UserInfo.Length > 0 || origin.Query.Length > 0 || origin.Fragment.Length > 0)
            return Result("لم يُرسل: رابط البوابة العام غير مهيّأ");

        // Serialize reservations for the same student, including independent open review panels.
        // Release the row before contacting the provider; do not hold a DB lock over the network.
        var now = DateTime.UtcNow;
        var cutoff = now - ResendDelay;
        StudentAccountInvitation attempt;
        await using (var reservation = await db.Database.BeginTransactionAsync(ct))
        {
            await db.Database.ExecuteSqlInterpolatedAsync(
                $"SELECT `StudentId` FROM `Students` WHERE `StudentId` = {target.Id} FOR UPDATE", ct);
            var latest = await db.Students.AsNoTracking().FirstOrDefaultAsync(x => x.StudentId == target.Id, ct);
            if (latest is null || SkipReason(latest, review.Purpose) is not null ||
                latest.PasswordUpdatedAt != target.PasswordUpdatedAt || VerifiedContact(latest) != target.Contact)
                return Result("تغيّرت الأهلية أو الوجهة؛ أعد المراجعة");
            if (await db.StudentAccountInvitations.AsNoTracking().AnyAsync(x => x.StudentId == target.Id &&
                (x.ReviewId == review.Id || (x.Delivery != "Failed" && x.RequestedAtUtc >= cutoff)), ct))
                return Result("لم يُكرر الإرسال: يوجد طلب حديث");
            attempt = new StudentAccountInvitation
            {
                Id = Guid.NewGuid(), ReviewId = review.Id, StudentId = target.Id,
                RequestedAtUtc = now, Purpose = review.Purpose
            };
            db.StudentAccountInvitations.Add(attempt);
            await db.SaveChangesAsync(ct);
            await reservation.CommitAsync(ct);
        }

        var payload = new VisitorLink(attempt.Id, target.Id, review.Purpose, target.Contact, target.PasswordUpdatedAt);
        var link = QueryHelpers.AddQueryString(origin.AbsoluteUri.TrimEnd('/') + "/portal/account-link", "ticket",
            _invitations.Protect(JsonSerializer.Serialize(payload), InvitationLifetime));
        var subject = review.Purpose == StudentOtpChallenge.PurposeSetup ? "إعداد حساب الطالب" : "إعادة تعيين كلمة مرور الطالب";
        var text = $"{subject}\nافتح الرابط ثم أكّد جهة الاتصال برمز التحقق واختر كلمة مرورك بنفسك. الرابط صالح لمدة 24 ساعة. لا تشاركه.\n{link}";
        DeliveryResult delivery;
        try
        {
            delivery = target.Contact.Channel == StudentOtpChallenge.EmailChannel
                ? await sender.SendEmailTextAsync(target.Contact.Destination, subject, text, ct)
                : await sender.SendTextAsync(target.Contact.Destination, text, target.Contact.Channel, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Never log provider payloads, destination, or invitation link here.
            logger.LogWarning("Student account invitation delivery could not be confirmed for attempt {AttemptId}", attempt.Id);
            return Result("تعذر تأكيد الإرسال؛ لم تُعد المحاولة تلقائياً");
        }
        attempt.Delivery = delivery.Ok ? "Sent" : "Failed";
        await db.SaveChangesAsync(CancellationToken.None);
        await audit.LogAsync(actorDisplayName, "SendStudentAccountInvitation", "Student", target.Id,
            null, $"Purpose: {review.Purpose}; Delivery: {attempt.Delivery}");
        return Result(delivery.Ok ? "تم إرسال رابط إلى الجهة الموثّقة" : "لم يُرسل: تعذّر التسليم في القناة الموثّقة");
    }

    public async Task<(VisitorLink Link, Student Student)?> ReadVisitorAsync(string? ticket, CancellationToken ct)
    {
        var link = Unprotect<VisitorLink>(_invitations, ticket);
        if (link is null || !ValidPurpose(link.Purpose)) return null;
        if (!await db.StudentAccountInvitations.AsNoTracking().AnyAsync(x => x.Id == link.Id &&
                x.StudentId == link.StudentId && x.Purpose == link.Purpose && x.Delivery == "Sent", ct)) return null;
        var student = await db.Students.FirstOrDefaultAsync(s => s.StudentId == link.StudentId, ct);
        if (student is null || SkipReason(student, link.Purpose) is not null ||
            student.PasswordUpdatedAt != link.PasswordUpdatedAt || VerifiedContact(student) != link.Contact) return null;
        return (link, student);
    }

    private static T? Unprotect<T>(ITimeLimitedDataProtector protector, string? token)
    {
        if (string.IsNullOrWhiteSpace(token) || token.Length > 65000) return default;
        try { return JsonSerializer.Deserialize<T>(protector.Unprotect(token)); }
        catch (Exception ex) when (ex is System.Security.Cryptography.CryptographicException or JsonException or FormatException)
        { return default; }
    }
}
