using ECert.Data;
using ECert.Models;
using Microsoft.EntityFrameworkCore;

namespace ECert.Services;

/// <summary>The identity fields an applicant supplies; they belong to the student, not the course.</summary>
public sealed class StudentProfile
{
    public string FullNameArabic { get; init; } = string.Empty;
    public string FullNameEnglish { get; init; } = string.Empty;
    public string? Gender { get; init; }
    public string Phone { get; init; } = string.Empty;
    public string? Email { get; init; }
    public string? HeardFrom { get; init; }
    public int? UniversityId { get; init; }
    public int? CollegeId { get; init; }
    public int? AcademicSpecializationId { get; init; }
    public string? AcademicLevel { get; init; }
    public string? UniversityNameSnapshot { get; init; }
    public string? CollegeNameSnapshot { get; init; }
    public string? SpecializationNameSnapshot { get; init; }
}

/// <summary>
/// Owns the one-record-per-person rule. Applicants are matched by normalized phone (email as a
/// fallback when no phone is supplied); a match reuses and refreshes the record instead of creating
/// a second identity for the same human.
/// </summary>
public class StudentDirectoryService
{
    private readonly ECertDbContext _db;

    public StudentDirectoryService(ECertDbContext db) => _db = db;

    public async Task<Student?> FindByPhoneAsync(string phone, CancellationToken ct = default)
    {
        var key = PhoneNumbers.Normalize(phone);
        if (key == null) return null;

        var candidates = await _db.Students
            .Where(s => s.Phone == key || s.Phone == phone.Trim())
            .ToListAsync(ct);

        return await FollowMergeAsync(candidates.FirstOrDefault(), ct);
    }

    public async Task<Student> FindOrCreateAsync(StudentProfile profile, CancellationToken ct = default)
    {
        var normalizedPhone = PhoneNumbers.Normalize(profile.Phone)
            ?? throw new InvalidOperationException("رقم الهاتف غير صالح.");

        var student = await FollowMergeAsync(
            await _db.Students.FirstOrDefaultAsync(s => s.Phone == normalizedPhone, ct), ct);

        if (student == null && !string.IsNullOrWhiteSpace(profile.Email))
        {
            var email = profile.Email.Trim();
            student = await FollowMergeAsync(
                await _db.Students.FirstOrDefaultAsync(
                    s => s.Email != null && s.Email == email && s.Phone == string.Empty, ct), ct);
        }

        if (student == null)
        {
            student = new Student
            {
                StudentNumber = await NextStudentNumberAsync(ct),
                Phone = normalizedPhone,
                CreatedAt = DateTime.Now
            };
            _db.Students.Add(student);
            ApplyProfile(student, profile);
            await _db.SaveChangesAsync(ct);
            return student;
        }

        ApplyProfile(student, profile);
        student.UpdatedAt = DateTime.Now;
        await _db.SaveChangesAsync(ct);
        return student;
    }

    /// <summary>Follows the merge chain so a retired phone/email keeps pointing at the surviving identity.</summary>
    private async Task<Student?> FollowMergeAsync(Student? student, CancellationToken ct)
    {
        for (var hops = 0; student?.MergedIntoStudentId is { } keeperId && hops < 5; hops++)
            student = await _db.Students.FirstOrDefaultAsync(s => s.StudentId == keeperId, ct);

        return student;
    }

    /// <summary>
    /// Fills blank fields from the applicant. Existing identity fields are never overwritten: a
    /// public application proves control of a phone number, not of the email already on the record.
    /// </summary>
    private static void ApplyProfile(Student student, StudentProfile profile)
    {
        if (string.IsNullOrWhiteSpace(student.FullNameArabic) &&
            !string.IsNullOrWhiteSpace(profile.FullNameArabic))
        {
            student.FullNameArabic = profile.FullNameArabic.Trim();
            student.FullName = profile.FullNameArabic.Trim();
        }

        if (string.IsNullOrWhiteSpace(student.FullNameEnglish) &&
            !string.IsNullOrWhiteSpace(profile.FullNameEnglish))
            student.FullNameEnglish = profile.FullNameEnglish.Trim();

        if (string.IsNullOrWhiteSpace(student.Gender) &&
            !string.IsNullOrWhiteSpace(profile.Gender))
            student.Gender = profile.Gender;

        if (string.IsNullOrWhiteSpace(student.Email) &&
            !string.IsNullOrWhiteSpace(profile.Email))
            student.Email = profile.Email.Trim();

        if (string.IsNullOrWhiteSpace(student.HeardFrom) &&
            !string.IsNullOrWhiteSpace(profile.HeardFrom))
            student.HeardFrom = profile.HeardFrom.Trim();

        student.UniversityId ??= profile.UniversityId;
        student.CollegeId ??= profile.CollegeId;
        student.AcademicSpecializationId ??= profile.AcademicSpecializationId;

        if (string.IsNullOrWhiteSpace(student.AcademicLevel) &&
            !string.IsNullOrWhiteSpace(profile.AcademicLevel))
            student.AcademicLevel = profile.AcademicLevel.Trim();

        student.UniversityNameSnapshot ??= profile.UniversityNameSnapshot;
        student.CollegeNameSnapshot ??= profile.CollegeNameSnapshot;
        student.SpecializationNameSnapshot ??= profile.SpecializationNameSnapshot;
    }

    public async Task<string> NextStudentNumberAsync(CancellationToken ct = default)
    {
        var year = DateTime.Now.Year;
        var prefix = $"STU-{year}-";

        var numbers = await _db.Students
            .Where(s => s.StudentNumber.StartsWith(prefix))
            .Select(s => s.StudentNumber)
            .ToListAsync(ct);

        var next = numbers
            .Select(n => int.TryParse(n[prefix.Length..], out var value) ? value : 0)
            .DefaultIfEmpty(0)
            .Max() + 1;

        return $"{prefix}{next:D5}";
    }
}
