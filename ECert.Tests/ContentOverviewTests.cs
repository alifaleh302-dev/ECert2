using ECert.Models;
using ECert.Services;
using ECert.Tests.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace ECert.Tests;

[Collection(AppCollection.Name)]
public class ContentOverviewTests(AppFixture fixture)
{
    [Fact]
    public async Task Overview_selects_latest_draft_and_ranks_only_recent_reads_for_live_content()
    {
        var factory = fixture.Factory;
        var now = DateTime.Now;
        var newestEdit = now.AddHours(1); // Keep this fixture ahead of the shared seeded content.
        var suffix = Guid.NewGuid().ToString("N")[..8];
        var courseId = await factory.CreateCourseAsync($"دورة لوحة المحتوى {suffix}");
        var first = await factory.SeedPortalStudentAsync(ContentTestSupport.NewPhone(), courseId: courseId);
        var second = await factory.SeedPortalStudentAsync(ContentTestSupport.NewPhone(), courseId: courseId);
        var third = await factory.SeedPortalStudentAsync(ContentTestSupport.NewPhone(), courseId: courseId);

        Task<int> Post(string title, Action<ContentItem> setup) =>
            ContentTestSupport.InsertContentAsync(factory, $"{title} {suffix}", setup);

        var latestDraft = await Post("مسودة حديثة", c => { c.Status = ContentStatuses.Draft; c.UpdatedAt = newestEdit; });
        await Post("مسودة قديمة مثبتة", c => { c.Status = ContentStatuses.Draft; c.UpdatedAt = now.AddYears(-2); c.IsPinned = true; });
        var mostRead = await Post("النص الأول", c => c.UpdatedAt = newestEdit.AddMinutes(-2));
        var secondRead = await Post("النص الثاني", c => c.UpdatedAt = newestEdit.AddMinutes(-1));
        var oldRead = await Post("قراءة قديمة", c => c.UpdatedAt = now.AddDays(-1));
        // Raw legacy rows must stay out of published results, even before normalization.
        var archived = await Post("مؤرشف", c => c.Status = "Archived");
        var scheduled = await Post("مجدول", c => { c.Status = "Scheduled"; c.PublishAt = now; });
        var expired = await Post("منتهي", c => c.ExpireAt = now.AddMinutes(-1));

        await factory.WithDbAsync(async db =>
        {
            void Read(int student, int id, DateTime at) => db.ContentReads.Add(new ContentRead
            {
                StudentId = student, ContentItemId = id, ReadAt = at
            });
            var recent = now.AddDays(-1);
            Read(first.StudentId, mostRead, recent);
            Read(second.StudentId, mostRead, recent);
            Read(third.StudentId, mostRead, recent);
            Read(first.StudentId, secondRead, recent);
            Read(third.StudentId, secondRead, recent);
            Read(second.StudentId, secondRead, now.AddDays(-8));
            Read(first.StudentId, oldRead, now.AddDays(-8));
            Read(first.StudentId, latestDraft, recent);
            Read(first.StudentId, archived, recent);
            Read(first.StudentId, scheduled, recent);
            Read(first.StudentId, expired, recent);
            await db.SaveChangesAsync();
            return true;
        });

        using var scope = factory.Services.CreateScope();
        var service = scope.ServiceProvider.GetRequiredService<IContentQueryService>();
        var overview = await service.GetOverviewAsync();

        Assert.Equal(latestDraft, overview.LatestDraft?.Id);
        Assert.Equal(new[] { secondRead, mostRead }, overview.LatestPublished.Select(c => c.Id));
        Assert.Equal(3, Assert.Single(overview.MostRead, item => item.Id == mostRead).ReadCount);
        Assert.Equal(2, Assert.Single(overview.MostRead, item => item.Id == secondRead).ReadCount);
        Assert.True(overview.MostRead.ToList().FindIndex(x => x.Id == mostRead) <
                    overview.MostRead.ToList().FindIndex(x => x.Id == secondRead));
        Assert.DoesNotContain(overview.MostRead, item => new[] { oldRead, latestDraft, archived, scheduled, expired }.Contains(item.Id));
        Assert.InRange(overview.MostRead.Count, 2, 3);
    }
}
