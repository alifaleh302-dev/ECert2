using System.Runtime.CompilerServices;
using ECert.Models;
using Microsoft.AspNetCore.OutputCaching;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace ECert.Services;

/// <summary>
/// Evicts the public page cache after a write. Cache invalidation is best-effort: a failure here
/// must never roll back or fail the database write that triggered it.
/// </summary>
public sealed class PublicCacheInvalidationInterceptor : SaveChangesInterceptor
{
    private static readonly string[] CourseTags = ["public-courses", "public-home"];
    private static readonly string[] ContentTags = ["public-posts", "public-home"];
    private static readonly string[] HomeTags = ["public-home"];

    private readonly IOutputCacheStore _cache;
    private readonly ILogger<PublicCacheInvalidationInterceptor> _logger;
    private readonly ConditionalWeakTable<DbContext, HashSet<string>> _pending = new();

    public PublicCacheInvalidationInterceptor(
        IOutputCacheStore cache,
        ILogger<PublicCacheInvalidationInterceptor> logger)
    {
        _cache = cache;
        _logger = logger;
    }

    public override InterceptionResult<int> SavingChanges(
        DbContextEventData eventData,
        InterceptionResult<int> result)
    {
        RememberTags(eventData.Context);
        return base.SavingChanges(eventData, result);
    }

    public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
        DbContextEventData eventData,
        InterceptionResult<int> result,
        CancellationToken cancellationToken = default)
    {
        RememberTags(eventData.Context);
        return base.SavingChangesAsync(eventData, result, cancellationToken);
    }

    public override int SavedChanges(SaveChangesCompletedEventData eventData, int result)
    {
        EvictAsync(eventData.Context, CancellationToken.None).GetAwaiter().GetResult();
        return base.SavedChanges(eventData, result);
    }

    public override async ValueTask<int> SavedChangesAsync(
        SaveChangesCompletedEventData eventData,
        int result,
        CancellationToken cancellationToken = default)
    {
        await EvictAsync(eventData.Context, cancellationToken);
        return await base.SavedChangesAsync(eventData, result, cancellationToken);
    }

    public override void SaveChangesFailed(DbContextErrorEventData eventData)
    {
        if (eventData.Context is { } context)
            _pending.Remove(context);
    }

    public override Task SaveChangesFailedAsync(
        DbContextErrorEventData eventData,
        CancellationToken cancellationToken = default)
    {
        if (eventData.Context is { } context)
            _pending.Remove(context);
        return base.SaveChangesFailedAsync(eventData, cancellationToken);
    }

    private void RememberTags(DbContext? context)
    {
        if (context is null) return;
        var tags = ResolveTags(context);
        if (tags.Count > 0)
            _pending.AddOrUpdate(context, tags);
    }

    private async Task EvictAsync(DbContext? context, CancellationToken cancellationToken)
    {
        if (context is null || !_pending.TryGetValue(context, out var tags))
            return;

        _pending.Remove(context);
        try
        {
            foreach (var tag in tags)
                await _cache.EvictByTagAsync(tag, cancellationToken);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to evict public output cache tags: {Tags}.", string.Join(", ", tags));
        }
    }

    private static HashSet<string> ResolveTags(DbContext? context)
    {
        var tags = new HashSet<string>(StringComparer.Ordinal);
        if (context is null) return tags;

        foreach (var entry in context.ChangeTracker.Entries())
        {
            if (entry.State is EntityState.Detached or EntityState.Unchanged)
                continue;

            switch (entry.Entity)
            {
                case Course:
                case CourseBatch:
                case CourseFee:
                case CourseInstructor:
                case CoursePartner:
                case Category:
                case Instructor:
                case Application:
                case ApplicationFee:
                case Registration:
                case RegistrationFee:
                case Invoice:
                case InvoiceItem:
                case Payment:
                    tags.UnionWith(CourseTags);
                    break;
                case Post:
                case ContentItem:
                case ContentCategory:
                case ContentTag:
                case ContentItemTag:
                    tags.UnionWith(ContentTags);
                    break;
                case HeroSlide:
                case HeroAnimatedText:
                case HomepageSection:
                case StatCard:
                case SocialLink:
                case ContactInfo:
                case ThemeSetting:
                case SiteSetting:
                case Certificate:
                    tags.UnionWith(HomeTags);
                    break;
            }
        }

        return tags;
    }
}
