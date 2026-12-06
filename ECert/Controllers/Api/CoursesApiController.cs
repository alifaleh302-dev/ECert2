using ECert.Data;
using ECert.Models;
using ECert.Models.ApiModels;
using ECert.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace ECert.Controllers.Api;

[ApiController]
[Route("api/courses")]
[Authorize]
public class CoursesApiController : ControllerBase
{
    private readonly ECertDbContext _db;
    private readonly AuditLogService _audit;
    public CoursesApiController(ECertDbContext db, AuditLogService audit) { _db = db; _audit = audit; }

    private bool HasPermission(string perm) => User.HasClaim(c => c.Type == "Permission" && c.Value == perm);

    [HttpGet]
    public async Task<IActionResult> Get()
    {
        if (!HasPermission("manage-courses"))
            return Ok(ApiResponse.Fail("ليس لديك صلاحية الوصول"));

        var query = _db.Courses
            .Where(c => !c.IsDeleted)
            .Include(c => c.Category).Include(c => c.Instructor)
            .InScope(User);
        var courses = await query
            .OrderByDescending(c => c.CreatedAt)
            .Select(c => new
            {
                c.CourseId,
                c.CourseName,
                c.ShortDescription,
                c.Price,
                c.Status,
                categoryName = c.Category!.CategoryName,
                instructorName = c.InstructorNamesDisplay
            }).ToListAsync();
        return Ok(ApiResponse<object>.Ok(courses));
    }

    public record CreateCourseRequest(
        string CourseName, string? ShortDescription, string? FullDescription,
        int CategoryId, int? InstructorId, List<int>? InstructorIds, decimal Price, string Status);

    [HttpPost]
    public async Task<IActionResult> Create([FromBody] CreateCourseRequest req)
    {
        if (!HasPermission("manage-courses"))
            return Ok(ApiResponse.Fail("ليس لديك صلاحية الوصول"));
        if (User.IsCourseRestricted())
            return Ok(ApiResponse.Fail("إنشاء الدورات متاح للمستخدمين غير المقيدين بدورات محددة فقط"));

        if (string.IsNullOrWhiteSpace(req.CourseName))
            return Ok(ApiResponse.Fail("اسم الدورة مطلوب"));

        var instructorIds = ResolveInstructorIds(req.InstructorId, req.InstructorIds);
        if (instructorIds.Count == 0)
            return Ok(ApiResponse.Fail("اختر مدرباً واحداً على الأقل"));

        var course = new Course
        {
            CourseName = req.CourseName,
            ShortDescription = req.ShortDescription,
            FullDescription = req.FullDescription,
            CategoryId = req.CategoryId,
            InstructorId = instructorIds[0],
            Price = req.Price,
            Status = CourseStatuses.NormalizeLegacy(req.Status),
            CreatedAt = DateTime.Now
        };

        _db.Courses.Add(course);
        await _db.SaveChangesAsync();
        await SyncCourseInstructorsAsync(course.CourseId, instructorIds);
        await _db.SaveChangesAsync();
        await _audit.LogAsync(User.Identity?.Name ?? "", "Create", "Course", course.CourseId, null, req.CourseName);

        return Ok(ApiResponse<object>.Ok(new { id = course.CourseId }, "تمت إضافة الدورة بنجاح"));
    }

    public record UpdateCourseRequest(
        string CourseName, string? ShortDescription, string? FullDescription,
        int CategoryId, int? InstructorId, List<int>? InstructorIds, decimal Price, string Status);

    [HttpPut("{id}")]
    public async Task<IActionResult> Update(int id, [FromBody] UpdateCourseRequest req)
    {
        if (!HasPermission("manage-courses"))
            return Ok(ApiResponse.Fail("ليس لديك صلاحية الوصول"));

        var course = await _db.Courses.FindAsync(id);
        if (course == null || course.IsDeleted) return NotFound(ApiResponse.Fail("الدورة غير موجودة"));
        if (!User.CanAccessCourse(course.CourseId))
            return Ok(ApiResponse.Fail("ليس لديك صلاحية الوصول إلى هذه الدورة"));

        var instructorIds = ResolveInstructorIds(req.InstructorId, req.InstructorIds);
        if (instructorIds.Count == 0)
            return Ok(ApiResponse.Fail("اختر مدرباً واحداً على الأقل"));

        var status = CourseStatuses.NormalizeLegacy(req.Status);
        if (!CourseStatuses.CanTransition(course.Status, status))
            return Ok(ApiResponse.Fail("انتقال حالة الدورة غير مسموح"));
        if (course.Status == CourseStatuses.Published && status == CourseStatuses.Draft &&
            await _db.CourseBatches.AnyAsync(b => b.CourseId == id &&
                (b.Status == BatchStatuses.Open || b.Status == BatchStatuses.InProgress)))
            return Ok(ApiResponse.Fail("لا يمكن تحويل الدورة إلى مسودة وفيها دفعة مفتوحة أو جارية"));

        course.CourseName = req.CourseName;
        course.ShortDescription = req.ShortDescription;
        course.FullDescription = req.FullDescription;
        course.CategoryId = req.CategoryId;
        course.InstructorId = instructorIds[0];
        course.Price = req.Price;
        course.Status = status;
        await SyncCourseInstructorsAsync(course.CourseId, instructorIds);
        await _db.SaveChangesAsync();
        await _audit.LogAsync(User.Identity?.Name ?? "", "Update", "Course", id, null, req.CourseName);

        return Ok(ApiResponse.Ok("تم تعديل الدورة بنجاح"));
    }

    public record CourseStatusRequest(string Status);

    private static List<int> ResolveInstructorIds(int? instructorId, List<int>? instructorIds)
        => (instructorIds ?? new List<int>())
            .Append(instructorId ?? 0)
            .Where(id => id > 0)
            .Distinct()
            .ToList();

    private async Task SyncCourseInstructorsAsync(int courseId, IReadOnlyList<int> instructorIds)
    {
        var existingRows = await _db.CourseInstructors.Where(ci => ci.CourseId == courseId).ToListAsync();
        var incoming = instructorIds.Where(id => id > 0).Distinct().ToList();
        var incomingSet = incoming.ToHashSet();
        var toRemove = existingRows.Where(ci => !incomingSet.Contains(ci.InstructorId)).ToList();
        if (toRemove.Count > 0)
            _db.CourseInstructors.RemoveRange(toRemove);

        for (var index = 0; index < incoming.Count; index++)
        {
            var instructorIdToApply = incoming[index];
            var existing = existingRows.FirstOrDefault(ci => ci.InstructorId == instructorIdToApply);
            if (existing == null)
            {
                _db.CourseInstructors.Add(new CourseInstructor
                {
                    CourseId = courseId,
                    InstructorId = instructorIdToApply,
                    SortOrder = index
                });
            }
            else
            {
                existing.SortOrder = index;
            }
        }
    }

    [HttpPut("{id}/status")]
    public async Task<IActionResult> ChangeStatus(int id, [FromBody] CourseStatusRequest req)
    {
        if (!HasPermission("manage-courses"))
            return Ok(ApiResponse.Fail("ليس لديك صلاحية الوصول"));

        var course = await _db.Courses.FindAsync(id);
        if (course == null || course.IsDeleted) return NotFound(ApiResponse.Fail("الدورة غير موجودة"));
        if (!User.CanAccessCourse(course.CourseId))
            return Ok(ApiResponse.Fail("ليس لديك صلاحية الوصول إلى هذه الدورة"));
        if (!CourseStatuses.CanTransition(course.Status, req.Status))
            return Ok(ApiResponse.Fail("انتقال حالة الدورة غير مسموح"));
        if (course.Status == CourseStatuses.Published && req.Status == CourseStatuses.Draft)
        {
            var liveBatch = await _db.CourseBatches.AnyAsync(b => b.CourseId == id &&
                (b.Status == BatchStatuses.Open || b.Status == BatchStatuses.InProgress));
            if (liveBatch) return Ok(ApiResponse.Fail("لا يمكن تحويل الدورة إلى مسودة وفيها دفعة مفتوحة أو جارية"));
        }
        course.Status = req.Status;
        await _db.SaveChangesAsync();
        await _audit.LogAsync(User.Identity?.Name ?? "", "Update", "Course", id, null, $"Status: {req.Status}");

        return Ok(ApiResponse.Ok("تم تغيير حالة الدورة"));
    }
}
