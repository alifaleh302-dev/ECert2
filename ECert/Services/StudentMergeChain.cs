using ECert.Data;
using ECert.Models;
using Microsoft.EntityFrameworkCore;

namespace ECert.Services;

/// <summary>Follows the merge chain so a retired phone/email keeps pointing at the surviving identity.</summary>
internal static class StudentMergeChain
{
    private const int MaxHops = 5;

    public static async Task<Student?> FollowAsync(
        ECertDbContext db, Student? student, CancellationToken ct, bool nullWhenMerged = false)
    {
        for (var hops = 0; student?.MergedIntoStudentId is { } keeperId && hops < MaxHops; hops++)
            student = await db.Students.FirstOrDefaultAsync(s => s.StudentId == keeperId, ct);

        return nullWhenMerged && student?.Status == StudentStatuses.Merged ? null : student;
    }
}
