using ECert.Data;
using ECert.Models;
using Microsoft.EntityFrameworkCore;

namespace ECert.Services;

/// <summary>Outcome of an editorial status transition.</summary>
public sealed record ContentWorkflowResult(bool Found, string? Error)
{
    public bool Succeeded => Found && Error is null;

    public static ContentWorkflowResult Ok() => new(true, null);
    public static ContentWorkflowResult Fail(string error) => new(true, error);
    public static ContentWorkflowResult Missing() => new(false, null);
}

/// <summary>
/// Owns the editorial lifecycle: guarded transitions, publish-time validation, timestamps and the
/// status audit trail. Permission checks, redirects and TempData stay in the controller.
/// </summary>
public sealed class ContentWorkflowService
{
    private readonly ECertDbContext _db;
    private readonly AuditLogService _audit;

    public ContentWorkflowService(ECertDbContext db, AuditLogService audit)
    {
        _db = db;
        _audit = audit;
    }

    public Task<ContentWorkflowResult> PublishNowAsync(int id, string actor, CancellationToken ct = default) =>
        TransitionAsync(id, ContentStatuses.Published, actor, ct);

    public Task<ContentWorkflowResult> UnpublishAsync(int id, string actor, CancellationToken ct = default) =>
        TransitionAsync(id, ContentStatuses.Draft, actor, ct);

    private async Task<ContentWorkflowResult> TransitionAsync(
        int id, string target, string actor, CancellationToken ct)
    {
        var item = await _db.ContentItems.FirstOrDefaultAsync(c => c.Id == id, ct);
        if (item is null) return ContentWorkflowResult.Missing();

        var error = await TrySetStatusAsync(item, target, actor, ct);
        return error is null ? ContentWorkflowResult.Ok() : ContentWorkflowResult.Fail(error);
    }

    private async Task<string?> TrySetStatusAsync(ContentItem item, string target, string actor, CancellationToken ct)
    {
        if (!ContentStatuses.CanTransition(item.Status, target))
            return $"لا يمكن الانتقال من «{ContentStatuses.Label(item.Status)}» إلى «{ContentStatuses.Label(target)}».";

        if (target == ContentStatuses.Published)
        {
            var publishError = await ValidatePublishAsync(item, ct);
            if (publishError is not null) return publishError;
            item.PublishAt = DateTime.Now;
            item.PublishedBy = actor;
        }
        else
        {
            item.PublishAt = null;
            item.PublishedBy = null;
        }

        var oldStatus = item.Status;
        item.Status = target;
        item.UpdatedAt = DateTime.Now;
        await _db.SaveChangesAsync(ct);
        await _audit.LogAsync(actor, "ContentStatusChange", "ContentItem", item.Id, oldStatus, target);
        return null;
    }

    private async Task<string?> ValidatePublishAsync(ContentItem item, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(item.Title))
            return "العنوان مطلوب قبل النشر.";
        if (string.IsNullOrWhiteSpace(item.Body))
            return "نص المحتوى مطلوب قبل النشر.";
        if (!ContentTypes.Values.Contains(item.Type))
            return "نوع المحتوى غير صالح.";
        if (!ContentAudienceTypes.Values.Contains(item.AudienceType))
            return "نوع الجمهور غير صالح.";
        if (item.ExpireAt.HasValue && item.ExpireAt.Value <= DateTime.Now)
            return "لا يمكن نشر محتوى انتهت صلاحيته.";

        if (!ContentAudienceTypes.IsTargeted(item.AudienceType))
        {
            item.AudienceId = null;
            return null;
        }

        if (item.AudienceId is not int audienceId)
            return "اختر جهة الاستهداف قبل النشر.";

        var exists = item.AudienceType switch
        {
            ContentAudienceTypes.Category => await _db.ContentCategories.AnyAsync(c => c.Id == audienceId, ct),
            ContentAudienceTypes.Course => await _db.Courses.AnyAsync(c => c.CourseId == audienceId, ct),
            ContentAudienceTypes.Batch => await _db.CourseBatches.AnyAsync(b => b.BatchId == audienceId, ct),
            _ => false
        };
        return exists ? null : "جهة الاستهداف المحددة غير موجودة.";
    }
}
