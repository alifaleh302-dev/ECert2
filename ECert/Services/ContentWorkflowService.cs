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

    public Task<ContentWorkflowResult> SubmitForReviewAsync(int id, string actor, CancellationToken ct = default) =>
        TransitionAsync(id, ContentStatuses.InReview, actor, ct, requiredFrom: ContentStatuses.Draft);

    /// <summary>
    /// Review request from the create/edit form. The editor may save an item in any state, so this
    /// keeps the original behavior of relying only on the transition table (no source-state guard).
    /// </summary>
    public Task<ContentWorkflowResult> RequestReviewAsync(int id, string actor, CancellationToken ct = default) =>
        TransitionAsync(id, ContentStatuses.InReview, actor, ct);

    public Task<ContentWorkflowResult> ApproveAsync(int id, string actor, CancellationToken ct = default) =>
        TransitionAsync(id, ContentStatuses.Published, actor, ct, requiredFrom: ContentStatuses.InReview);

    public Task<ContentWorkflowResult> ReturnToDraftAsync(int id, string actor, CancellationToken ct = default) =>
        TransitionAsync(id, ContentStatuses.Draft, actor, ct, requiredFrom: ContentStatuses.InReview);

    public Task<ContentWorkflowResult> PublishNowAsync(int id, string actor, CancellationToken ct = default) =>
        TransitionAsync(id, ContentStatuses.Published, actor, ct);

    public Task<ContentWorkflowResult> UnpublishAsync(int id, string actor, CancellationToken ct = default) =>
        TransitionAsync(id, ContentStatuses.Draft, actor, ct,
            requiredFrom: ContentStatuses.Published, alternateFrom: ContentStatuses.Scheduled);

    public Task<ContentWorkflowResult> ArchiveAsync(int id, string actor, CancellationToken ct = default) =>
        TransitionAsync(id, ContentStatuses.Archived, actor, ct);

    public Task<ContentWorkflowResult> RestoreAsync(int id, string actor, CancellationToken ct = default) =>
        TransitionAsync(id, ContentStatuses.Draft, actor, ct,
            requiredFrom: ContentStatuses.Archived, alternateFrom: ContentStatuses.Expired);

    public async Task<ContentWorkflowResult> ScheduleAsync(
        int id, DateTime? publishAt, string actor, CancellationToken ct = default)
    {
        var item = await _db.ContentItems.FirstOrDefaultAsync(c => c.Id == id, ct);
        if (item is null) return ContentWorkflowResult.Missing();

        if (publishAt.HasValue) item.PublishAt = publishAt;
        var error = await TrySetStatusAsync(item, ContentStatuses.Scheduled, actor, ct);
        return error is null ? ContentWorkflowResult.Ok() : ContentWorkflowResult.Fail(error);
    }

    private async Task<ContentWorkflowResult> TransitionAsync(
        int id, string target, string actor, CancellationToken ct,
        string? requiredFrom = null, string? alternateFrom = null)
    {
        var item = await _db.ContentItems.FirstOrDefaultAsync(c => c.Id == id, ct);
        if (item is null) return ContentWorkflowResult.Missing();

        if (requiredFrom is not null &&
            item.Status != requiredFrom &&
            (alternateFrom is null || item.Status != alternateFrom))
        {
            return ContentWorkflowResult.Fail(
                $"هذا الإجراء متاح فقط من الحالة «{ContentStatuses.Label(requiredFrom)}»" +
                (alternateFrom is null ? "." : $" أو «{ContentStatuses.Label(alternateFrom)}»."));
        }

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
            if (item.Status == ContentStatuses.Scheduled &&
                item.PublishAt.HasValue && item.PublishAt.Value > DateTime.Now)
                return "لا يمكن نشر عنصر مجدول قبل موعد النشر المحدد.";
            item.PublishAt = DateTime.Now;
            item.PublishedBy = actor;
        }
        else if (target == ContentStatuses.Scheduled)
        {
            if (item.PublishAt is null || item.PublishAt <= DateTime.Now)
                return "حدد موعد نشر مستقبلي قبل الجدولة.";
            var publishError = await ValidatePublishAsync(item, ct);
            if (publishError is not null) return publishError;
        }
        else if (target == ContentStatuses.Draft &&
                 item.Status is ContentStatuses.Published or ContentStatuses.Scheduled)
        {
            item.PublishAt = null;
            item.PublishedBy = null;
        }

        var oldStatus = item.Status;
        item.Status = target;
        item.UpdatedAt = DateTime.Now;
        await _db.SaveChangesAsync();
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
