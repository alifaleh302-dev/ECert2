using ECert.Models;
using ECert.Models.ViewModels;
using ECert.Services;
using ECert.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace ECert.Tests;

/// <summary>
/// Focused coverage for the extracted content services: the editorial transition guard and the
/// category taxonomy writes. The HTTP surface is exercised by the other content suites.
/// </summary>
[Collection(AppCollection.Name)]
public class ContentServiceTests
{
    private readonly AppFixture _fixture;

    public ContentServiceTests(AppFixture fixture) => _fixture = fixture;

    private TestAppFactory Factory => _fixture.Factory;

    [Fact]
    public async Task Workflow_service_enforces_transitions_and_records_status_audit()
    {
        var title = ContentTestSupport.Unique("خدمة دورة");
        var id = await ContentTestSupport.InsertContentAsync(Factory, title, item =>
        {
            item.Status = ContentStatuses.Draft;
            item.PublishAt = null;
        });

        using var scope = Factory.Services.CreateScope();
        var workflow = scope.ServiceProvider.GetRequiredService<ContentWorkflowService>();

        var blocked = await workflow.ApproveAsync(id, "tester");
        Assert.NotNull(blocked.Error);
        Assert.Equal(ContentStatuses.Draft, (await ContentTestSupport.GetContentAsync(Factory, id)).Status);

        Assert.True((await workflow.SubmitForReviewAsync(id, "tester")).Succeeded);
        Assert.Equal(ContentStatuses.InReview, (await ContentTestSupport.GetContentAsync(Factory, id)).Status);

        Assert.True((await workflow.ReturnToDraftAsync(id, "tester")).Succeeded);
        Assert.Equal(ContentStatuses.Draft, (await ContentTestSupport.GetContentAsync(Factory, id)).Status);

        Assert.True((await workflow.SubmitForReviewAsync(id, "tester")).Succeeded);
        Assert.True((await workflow.ApproveAsync(id, "reviewer")).Succeeded);

        var published = await Factory.WithDbAsync(db => db.ContentItems.AsNoTracking()
            .FirstAsync(c => c.Id == id));
        Assert.Equal(ContentStatuses.Published, published.Status);
        Assert.Equal("reviewer", published.PublishedBy);
        Assert.NotNull(published.PublishAt);

        var auditCount = await Factory.WithDbAsync(db => db.AuditLogs.CountAsync(a =>
            a.EntityType == "ContentItem" && a.EntityId == id && a.Action == "ContentStatusChange"));
        Assert.True(auditCount >= 4, $"expected at least 4 status audit rows, got {auditCount}");

        Assert.True((await workflow.ArchiveAsync(id, "tester")).Succeeded);
        Assert.Equal(ContentStatuses.Archived, (await ContentTestSupport.GetContentAsync(Factory, id)).Status);

        Assert.True((await workflow.RestoreAsync(id, "tester")).Succeeded);
        Assert.Equal(ContentStatuses.Draft, (await ContentTestSupport.GetContentAsync(Factory, id)).Status);
    }

    [Fact]
    public async Task Workflow_service_schedule_requires_a_future_time()
    {
        var title = ContentTestSupport.Unique("جدولة خدمة");
        var id = await ContentTestSupport.InsertContentAsync(Factory, title, item =>
        {
            item.Status = ContentStatuses.Draft;
            item.PublishAt = null;
        });

        using var scope = Factory.Services.CreateScope();
        var workflow = scope.ServiceProvider.GetRequiredService<ContentWorkflowService>();

        var missingTime = await workflow.ScheduleAsync(id, null, "tester");
        Assert.NotNull(missingTime.Error);
        Assert.Equal(ContentStatuses.Draft, (await ContentTestSupport.GetContentAsync(Factory, id)).Status);

        var future = DateTime.Now.AddHours(2);
        Assert.True((await workflow.ScheduleAsync(id, future, "tester")).Succeeded);
        var scheduled = await ContentTestSupport.GetContentAsync(Factory, id);
        Assert.Equal(ContentStatuses.Scheduled, scheduled.Status);
        Assert.True(scheduled.PublishAt >= future.AddSeconds(-1));
    }

    [Fact]
    public async Task Workflow_service_unpublish_clears_publish_metadata()
    {
        var title = ContentTestSupport.Unique("إلغاء نشر");
        var id = await ContentTestSupport.InsertContentAsync(Factory, title, item =>
        {
            item.Status = ContentStatuses.Published;
            item.PublishedBy = "publisher";
            item.PublishAt = DateTime.Now.AddMinutes(-5);
        });

        using var scope = Factory.Services.CreateScope();
        var workflow = scope.ServiceProvider.GetRequiredService<ContentWorkflowService>();

        Assert.True((await workflow.UnpublishAsync(id, "tester")).Succeeded);
        var draft = await Factory.WithDbAsync(db => db.ContentItems.AsNoTracking().FirstAsync(c => c.Id == id));
        Assert.Equal(ContentStatuses.Draft, draft.Status);
        Assert.Null(draft.PublishAt);
        Assert.Null(draft.PublishedBy);
    }

    [Fact]
    public async Task Create_with_review_action_moves_to_in_review_and_audits()
    {
        var admin = await ContentTestSupport.SignInAdminAsync(_fixture);
        var title = ContentTestSupport.Unique("إنشاء ومراجعة");

        var fields = ContentTestSupport.ContentFields(title, body: "نص كامل للمراجعة.");
        fields.Add(new KeyValuePair<string, string>("submitAction", "review"));
        var response = await admin.PostFormAsync("/Content/Create", "/Content/Create", fields);
        response.EnsureSuccessStatusCode();

        var id = await Factory.WithDbAsync(db => db.ContentItems
            .Where(c => c.Title == title).Select(c => c.Id).SingleAsync());
        Assert.Equal(ContentStatuses.InReview, (await ContentTestSupport.GetContentAsync(Factory, id)).Status);

        var statusAudit = await Factory.WithDbAsync(db => db.AuditLogs.CountAsync(a =>
            a.EntityType == "ContentItem" && a.EntityId == id && a.Action == "ContentStatusChange"));
        Assert.Equal(1, statusAudit);
    }
}
