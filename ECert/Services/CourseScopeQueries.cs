using System.Security.Claims;
using ECert.Models;

namespace ECert.Services;

/// <summary>
/// Queryable filters that apply the signed-in user's course confinement to the finance and
/// registration listings. Each helper is a no-op for an unrestricted user (no scope claims), so
/// controllers can apply them unconditionally and the intent stays readable.
/// </summary>
public static class CourseScopeQueries
{
    public static IQueryable<Course> InScope(this IQueryable<Course> query, ClaimsPrincipal user) =>
        user.AllowedCourseIds() is { } ids ? query.Where(c => ids.Contains(c.CourseId)) : query;

    public static IQueryable<Registration> InScope(this IQueryable<Registration> query, ClaimsPrincipal user) =>
        user.AllowedCourseIds() is { } ids ? query.Where(r => ids.Contains(r.CourseId)) : query;

    public static IQueryable<Application> InScope(this IQueryable<Application> query, ClaimsPrincipal user) =>
        user.AllowedCourseIds() is { } ids ? query.Where(a => ids.Contains(a.CourseId)) : query;

    public static IQueryable<Invoice> InScope(this IQueryable<Invoice> query, ClaimsPrincipal user) =>
        user.AllowedCourseIds() is { } ids
            ? query.Where(i => i.Registration != null && ids.Contains(i.Registration.CourseId))
            : query;

    public static IQueryable<Payment> InScope(this IQueryable<Payment> query, ClaimsPrincipal user) =>
        user.AllowedCourseIds() is { } ids
            ? query.Where(p => p.Invoice != null && p.Invoice.Registration != null && ids.Contains(p.Invoice.Registration.CourseId))
            : query;

    public static IQueryable<Certificate> InScope(this IQueryable<Certificate> query, ClaimsPrincipal user) =>
        user.AllowedCourseIds() is { } ids
            ? query.Where(c => c.Registration != null && ids.Contains(c.Registration.CourseId))
            : query;

    public static IQueryable<Refund> InScope(this IQueryable<Refund> query, ClaimsPrincipal user) =>
        user.AllowedCourseIds() is { } ids
            ? query.Where(r => r.Invoice != null && r.Invoice.Registration != null && ids.Contains(r.Invoice.Registration.CourseId))
            : query;

    public static IQueryable<ExemptionRequest> InScope(this IQueryable<ExemptionRequest> query, ClaimsPrincipal user) =>
        user.AllowedCourseIds() is { } ids
            ? query.Where(r => r.Registration != null && ids.Contains(r.Registration.CourseId))
            : query;

    /// <summary>A confined user sees only expenses of their courses' batches, never general ones.</summary>
    public static IQueryable<Expense> InScope(this IQueryable<Expense> query, ClaimsPrincipal user) =>
        user.AllowedCourseIds() is { } ids
            ? query.Where(e => e.Batch != null && ids.Contains(e.Batch.CourseId))
            : query;

    public static IQueryable<CourseBatch> InScope(this IQueryable<CourseBatch> query, ClaimsPrincipal user) =>
        user.AllowedCourseIds() is { } ids ? query.Where(b => ids.Contains(b.CourseId)) : query;

    public static IQueryable<InstallmentPlan> InScope(this IQueryable<InstallmentPlan> query, ClaimsPrincipal user) =>
        user.AllowedCourseIds() is { } ids
            ? query.Where(p => p.Invoice != null && p.Invoice.Registration != null && ids.Contains(p.Invoice.Registration.CourseId))
            : query;
}
