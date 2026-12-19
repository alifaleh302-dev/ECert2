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

        Assert.False((await workflow.UnpublishAsync(id, "tester")).Succeeded);
        Assert.True((await workflow.PublishNowAsync(id, "tester")).Succeeded);
        Assert.False((await workflow.PublishNowAsync(id, "tester")).Succeeded);

        var published = await Factory.WithDbAsync(db => db.ContentItems.AsNoTracking()
            .FirstAsync(c => c.Id == id));
        Assert.Equal(ContentStatuses.Published, published.Status);
        Assert.Equal("tester", published.PublishedBy);
        Assert.NotNull(published.PublishAt);

        Assert.True((await workflow.UnpublishAsync(id, "tester")).Succeeded);
        var auditCount = await Factory.WithDbAsync(db => db.AuditLogs.CountAsync(a =>
            a.EntityType == "ContentItem" && a.EntityId == id && a.Action == "ContentStatusChange"));
        Assert.Equal(2, auditCount);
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
    public async Task Create_with_publish_action_publishes_and_audits()
    {
        var admin = await ContentTestSupport.SignInAdminAsync(_fixture);
        var title = ContentTestSupport.Unique("إنشاء ونشر");

        var fields = ContentTestSupport.ContentFields(title, body: "نص كامل للنشر.");
        fields.Add(new KeyValuePair<string, string>("submitAction", "publish"));
        var response = await admin.PostFormAsync("/Content/Create", "/Content/Create", fields);
        response.EnsureSuccessStatusCode();

        var id = await Factory.WithDbAsync(db => db.ContentItems
            .Where(c => c.Title == title).Select(c => c.Id).SingleAsync());
        Assert.Equal(ContentStatuses.Published, (await ContentTestSupport.GetContentAsync(Factory, id)).Status);

        var statusAudit = await Factory.WithDbAsync(db => db.AuditLogs.CountAsync(a =>
            a.EntityType == "ContentItem" && a.EntityId == id && a.Action == "ContentStatusChange"));
        Assert.Equal(1, statusAudit);
    }
}
