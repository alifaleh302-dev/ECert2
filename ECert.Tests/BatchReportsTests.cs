using System.Net;
using System.Text;
using ECert.Models;
using ECert.Tests.Infrastructure;
using Xunit;

namespace ECert.Tests;

/// <summary>
/// The batch report is a read-only admin surface. These tests boot the real host, sign in as the
/// seeded administrator and exercise the list, the drill-down and the CSV download against a real
/// batch row, so the permission gate, Razor view and export stay wired together.
/// </summary>
[Collection(AppCollection.Name)]
public class BatchReportsTests
{
    private readonly AppFixture _fixture;

    public BatchReportsTests(AppFixture fixture) => _fixture = fixture;

    [Fact]
    public async Task Batch_report_lists_the_batch_and_exports_its_roster()
    {
        var courseId = await _fixture.Factory.CreateCourseAsync($"دورة تقارير {Guid.NewGuid():N}"[..30]);
        var code = $"BR-{Guid.NewGuid():N}"[..10];
        var batchId = await _fixture.Factory.WithDbAsync(async db =>
        {
            var batch = new CourseBatch
            {
                CourseId = courseId,
                BatchCode = code,
                Name = "دفعة تقرير",
                Capacity = 20,
                Status = BatchStatuses.Open,
                DeliveryMode = DeliveryModes.InPerson,
                SeatHoldHours = 24,
                PaymentPolicy = PaymentPolicies.AnyPayment,
                StartDate = DateTime.Today.AddDays(10),
                CreatedAt = DateTime.Now
            };
            db.CourseBatches.Add(batch);
            await db.SaveChangesAsync();
            return batch.BatchId;
        });

        var client = AppClient.Create(_fixture.Factory);
        Assert.Equal("/Dashboard", await client.LoginAsync("admin", TestAppFactory.AdminPassword));

        var list = await client.GetStringAsync("/BatchReports");
        Assert.Contains(code, list);

        var detailResponse = await client.GetAsync($"/BatchReports/Details/{batchId}");
        Assert.Equal(HttpStatusCode.OK, detailResponse.StatusCode);
        var detail = await detailResponse.Content.ReadAsStringAsync();
        Assert.Contains("قمع الطلبات", detail);
        Assert.Contains("توزيع حالات القيود", detail);

        var export = await client.GetAsync($"/BatchReports/Export/{batchId}");
        Assert.Equal(HttpStatusCode.OK, export.StatusCode);
        Assert.Equal("text/csv", export.Content.Headers.ContentType?.MediaType);

        var bytes = await export.Content.ReadAsByteArrayAsync();
        Assert.True(bytes.Length >= 3);
        Assert.Equal(Encoding.UTF8.GetPreamble(), bytes[..3]);
    }

    [Fact]
    public async Task Missing_batch_report_returns_not_found()
    {
        var client = AppClient.Create(_fixture.Factory);
        Assert.Equal("/Dashboard", await client.LoginAsync("admin", TestAppFactory.AdminPassword));

        var response = await client.GetAsync("/BatchReports/Details/99999999");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }
}
