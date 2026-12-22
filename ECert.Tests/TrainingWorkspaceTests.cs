using ECert.Models;
using ECert.Services;
using ECert.Tests.Infrastructure;
using Xunit;

namespace ECert.Tests;

[Collection(AppCollection.Name)]
public class TrainingWorkspaceTests(AppFixture fixture)
{
    [Fact]
    public async Task Course_index_opens_only_the_selected_courses_batches()
    {
        var factory = fixture.Factory;
        var courseId = await factory.CreateCourseAsync("Training workspace A");
        var otherCourseId = await factory.CreateCourseAsync("Training workspace B");
        var batchId = await SeedBatchAsync(courseId, "TW-WORKSPACE-A");
        await SeedBatchAsync(otherCourseId, "TW-WORKSPACE-B");
        var client = AppClient.Create(factory);
        await client.LoginAsync("admin", TestAppFactory.AdminPassword);

        var courseList = await client.GetStringAsync("/CoursesManage?search=Training+workspace");
        Assert.Contains($"/BatchesManage?courseId={courseId}", courseList);
        Assert.DoesNotContain("TW-WORKSPACE-", courseList);
        var filtered = await client.GetStringAsync($"/BatchesManage?courseId={courseId}");
        Assert.Contains("TW-WORKSPACE-A", filtered);
        Assert.DoesNotContain("TW-WORKSPACE-B", filtered);
        Assert.Contains($"/BatchesManage/Details/{batchId}", filtered);
    }

    [Fact]
    public async Task Batch_status_filter_and_search_are_restored_by_the_details_back_link()
    {
        var factory = fixture.Factory;
        var courseId = await factory.CreateCourseAsync("Training workspace return");
        var openId = await SeedBatchAsync(courseId, "TW-RETURN-OPEN");
        await SeedBatchAsync(courseId, "TW-RETURN-CLOSED");
        await factory.WithDbAsync(async db =>
        {
            var batch = await db.CourseBatches.FindAsync(openId);
            batch!.Status = BatchStatuses.InProgress;
            batch.RegistrationOpenDuringStudy = true;
            await db.SaveChangesAsync();
            return true;
        });
        var client = AppClient.Create(factory);
        await client.LoginAsync("admin", TestAppFactory.AdminPassword);
        var list = $"/BatchesManage?courseId={courseId}&search=TW-RETURN&status=Open&pageSize=10";
        var filtered = await client.GetStringAsync(list);
        Assert.Contains("TW-RETURN-OPEN", filtered);
        Assert.DoesNotContain("TW-RETURN-CLOSED", filtered);
        var details = await client.GetStringAsync($"/BatchesManage/Details/{openId}?returnTo={Uri.EscapeDataString(list)}");
        Assert.Contains($"href=\"{list.Replace("&", "&amp;")}\"", details);
        var invalidReturn = await client.GetStringAsync($"/BatchesManage/Details/{openId}?returnTo={Uri.EscapeDataString("https://example.invalid/")}");
        Assert.DoesNotContain("href=\"https://example.invalid/\"", invalidReturn);
    }

    [Fact]
    public async Task Read_only_course_roles_do_not_get_inaccessible_batch_links_or_course_writes()
    {
        var factory = fixture.Factory;
        var visibleCourse = await factory.CreateCourseAsync("Training workspace scoped");
        var (id, username) = await factory.CreateStaffUserAsync("training-read", [AdminPermissions.ViewCourses], visibleCourse);
        Assert.True(id > 0);
        var client = AppClient.Create(factory);
        await client.LoginAsync(username, TestAppFactory.AdminPassword);

        var page = await client.GetStringAsync("/CoursesManage");
        Assert.Contains("Training workspace scoped", page);
        Assert.DoesNotContain("/BatchesManage?courseId=", page);
        Assert.DoesNotContain("/CoursesManage/Edit", page);
        Assert.DoesNotContain("/CoursesManage/ChangeStatus", page);
    }

    private Task<int> SeedBatchAsync(int courseId, string code) => fixture.Factory.WithDbAsync(async db =>
    {
        var batch = new CourseBatch { CourseId = courseId, BatchCode = code, Status = BatchStatuses.Draft };
        db.CourseBatches.Add(batch);
        await db.SaveChangesAsync();
        return batch.BatchId;
    });
}
