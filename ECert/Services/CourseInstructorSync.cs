using ECert.Data;
using ECert.Models;
using Microsoft.EntityFrameworkCore;

namespace ECert.Services;

/// <summary>
/// Keeps the ordered <see cref="CourseInstructor"/> rows in step with the ids submitted on a course
/// form. Shared by the course command and import flows so both write the same ordering.
/// </summary>
internal static class CourseInstructorSync
{
    public static List<int> NormalizeIds(IEnumerable<int>? instructorIds)
        => (instructorIds ?? Array.Empty<int>())
            .Where(id => id > 0)
            .Distinct()
            .ToList();

    public static async Task SyncAsync(
        ECertDbContext db,
        int courseId,
        IReadOnlyList<int> instructorIds,
        CancellationToken ct = default)
    {
        var normalizedIds = NormalizeIds(instructorIds);
        var existingRows = await db.CourseInstructors
            .Where(ci => ci.CourseId == courseId)
            .ToListAsync(ct);
        var incoming = normalizedIds.ToHashSet();

        var toRemove = existingRows.Where(ci => !incoming.Contains(ci.InstructorId)).ToList();
        if (toRemove.Count > 0)
            db.CourseInstructors.RemoveRange(toRemove);

        for (var index = 0; index < normalizedIds.Count; index++)
        {
            var instructorId = normalizedIds[index];
            var row = existingRows.FirstOrDefault(ci => ci.InstructorId == instructorId);
            if (row == null)
            {
                db.CourseInstructors.Add(new CourseInstructor
                {
                    CourseId = courseId,
                    InstructorId = instructorId,
                    SortOrder = index
                });
            }
            else
            {
                row.SortOrder = index;
            }
        }
    }
}
