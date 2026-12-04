using System.Net;
using System.Text.RegularExpressions;
using ECert.Data;
using ECert.Models;
using ECert.Models.ViewModels;
using ECert.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace ECert.Tests;

/// <summary>
/// Covers the shared pager and the real list screens that use it: page math, disjoint pages,
/// query-string preservation, clamping and an empty result.
/// </summary>
[Collection(AppCollection.Name)]
public class PaginationTests
{
    private static readonly Regex DetailLink = new("/Applications/Details/(\\d+)", RegexOptions.Compiled);

    private readonly AppFixture _fixture;

    public PaginationTests(AppFixture fixture) => _fixture = fixture;

    [Fact]
    public void Page_math_reports_totals_and_neighbours()
    {
        var page = new PagedResult<int>(Enumerable.Range(26, 25).ToList(), page: 2, pageSize: 25, totalCount: 60);

        Assert.Equal(3, page.TotalPages);
        Assert.True(page.HasPrevious);
        Assert.True(page.HasNext);
        Assert.Equal(26, page.FirstItemNumber);
        Assert.Equal(50, page.LastItemNumber);

        var last = new PagedResult<int>(new[] { 51 }, page: 3, pageSize: 25, totalCount: 60);
        Assert.False(last.HasNext);
        Assert.True(last.HasPrevious);
        Assert.Equal(60, last.LastItemNumber);
    }

    [Fact]
    public void Page_and_page_size_are_normalised()
    {
        var clampedPage = new PagedResult<int>(Array.Empty<int>(), page: 0, pageSize: 25, totalCount: 60);
        Assert.Equal(1, clampedPage.Page);

        var negativePage = new PagedResult<int>(Array.Empty<int>(), page: -5, pageSize: 25, totalCount: 60);
        Assert.Equal(1, negativePage.Page);

        var beyondLast = new PagedResult<int>(Array.Empty<int>(), page: 99, pageSize: 25, totalCount: 60);
        Assert.Equal(3, beyondLast.Page);

        var bigSize = new PagedResult<int>(Array.Empty<int>(), page: 1, pageSize: 500, totalCount: 60);
        Assert.Equal(PagedResult<int>.MaxPageSize, bigSize.PageSize);
        Assert.Equal(100, bigSize.PageSize);

        var defaultSize = new PagedResult<int>(Array.Empty<int>(), page: 1, pageSize: 0, totalCount: 60);
        Assert.Equal(PagedResult<int>.DefaultPageSize, defaultSize.PageSize);
    }

    [Fact]
    public void Empty_page_is_safe()
    {
        var empty = new PagedResult<int>(Array.Empty<int>(), page: 1, pageSize: 25, totalCount: 0);

        Assert.Equal(0, empty.TotalPages);
        Assert.False(empty.HasPrevious);
        Assert.False(empty.HasNext);
        Assert.Equal(0, empty.FirstItemNumber);
        Assert.Equal(0, empty.LastItemNumber);
    }

    [Fact]
    public async Task Applications_second_page_is_disjoint_from_the_first()
    {
        var seed = await SeedApplicationsAsync(count: 30);
        var admin = await SignInAdminAsync();

        var first = await admin.GetStringAsync($"/Applications?courseId={seed.CourseId}&page=1");
        var second = await admin.GetStringAsync($"/Applications?courseId={seed.CourseId}&page=2");

        var firstIds = Ids(first);
        var secondIds = Ids(second);

        Assert.Equal(25, firstIds.Count);
        Assert.Equal(5, secondIds.Count);
        Assert.Empty(firstIds.Intersect(secondIds));
        Assert.Equal(30, firstIds.Union(secondIds).Count());
        Assert.Contains($"data-total=\"30\"", first);
        Assert.Contains($"data-total=\"30\"", second);
    }

    [Fact]
    public async Task Applications_pager_preserves_the_active_filters()
    {
        var seed = await SeedApplicationsAsync(count: 30);
        var admin = await SignInAdminAsync();

        var html = await admin.GetStringAsync(
            $"/Applications?stage={ApplicationStages.Submitted}&courseId={seed.CourseId}&search={seed.Marker}");

        Assert.Contains($"stage={ApplicationStages.Submitted}", html);
        Assert.Contains($"courseId={seed.CourseId}", html);
        Assert.Contains($"search={seed.Marker}", html);
        Assert.Contains("page=2", html);
        Assert.Contains("aria-label=\"ترقيم طلبات الالتحاق\"", WebUtility.HtmlDecode(html));
    }

    [Fact]
    public async Task Applications_page_size_and_page_are_clamped_from_the_query_string()
    {
        var admin = await SignInAdminAsync();

        var oversized = await admin.GetStringAsync("/Applications?pageSize=500");
        Assert.Contains($"data-page-size=\"{PagedResult<int>.MaxPageSize}\"", oversized);

        var zeroPage = await admin.GetStringAsync("/Applications?page=0");
        Assert.Contains("data-page=\"1\"", zeroPage);

        var negativePage = await admin.GetStringAsync("/Applications?page=-3");
        Assert.Contains("data-page=\"1\"", negativePage);
    }

    [Fact]
    public async Task Applications_empty_result_renders_without_a_pager()
    {
        var admin = await SignInAdminAsync();

        var html = await admin.GetStringAsync($"/Applications?search=no-such-{Guid.NewGuid():N}");

        Assert.Contains("data-total=\"0\"", html);
        var decoded = WebUtility.HtmlDecode(html);
        Assert.Contains("لا توجد طلبات", decoded);
        Assert.DoesNotContain("aria-label=\"ترقيم طلبات الالتحاق\"", decoded);
    }

    private static List<int> Ids(string html) =>
        DetailLink.Matches(html)
            .Select(m => int.Parse(m.Groups[1].Value))
            .Distinct()
            .ToList();

    private async Task<AppSeed> SeedApplicationsAsync(int count)
    {
        var courseId = await _fixture.Factory.CreateCourseAsync($"دورة ترقيم {Guid.NewGuid():N}"[..24]);
        var marker = $"Pagination-{Guid.NewGuid():N}"[..24];
        var suffix = Guid.NewGuid().ToString("N")[..8];

        return await _fixture.Factory.WithDbAsync(async db =>
        {
            var batch = new CourseBatch
            {
                CourseId = courseId,
                BatchCode = $"PG-{suffix}",
                Name = "دفعة ترقيم",
                Capacity = 100,
                Status = BatchStatuses.Open,
                DeliveryMode = DeliveryModes.InPerson,
                SeatHoldHours = 72,
                PaymentPolicy = PaymentPolicies.AnyPayment,
                RegistrationOpenFrom = DateTime.Today.AddDays(-1),
                RegistrationOpenTo = DateTime.Today.AddDays(30),
                StartDate = DateTime.Today.AddDays(40),
                CreatedAt = DateTime.Now
            };
            db.CourseBatches.Add(batch);

            var student = new Student
            {
                StudentNumber = $"STU-PG-{suffix}",
                FullName = $"{marker} Student",
                Phone = $"+9677{Random.Shared.Next(10000000, 99999999)}",
                Status = StudentStatuses.Active,
                CreatedAt = DateTime.Now
            };
            db.Students.Add(student);
            await db.SaveChangesAsync();

            var baseTime = DateTime.Now.AddHours(-count);
            for (var i = 0; i < count; i++)
            {
                db.Applications.Add(new Application
                {
                    ApplicationNumber = $"APP-PG-{suffix}-{i:D3}",
                    StudentId = student.StudentId,
                    BatchId = batch.BatchId,
                    CourseId = courseId,
                    Stage = ApplicationStages.Submitted,
                    Source = ApplicationSources.Staff,
                    SubmittedFullNameArabic = marker,
                    SubmittedPhone = student.Phone,
                    SubmittedAt = baseTime.AddMinutes(i),
                    CreatedAt = baseTime.AddMinutes(i)
                });
            }

            await db.SaveChangesAsync();
            return new AppSeed(courseId, batch.BatchId, marker);
        });
    }

    private async Task<AppClient> SignInAdminAsync()
    {
        var client = AppClient.Create(_fixture.Factory);
        Assert.Equal("/Dashboard", await client.LoginAsync("admin", TestAppFactory.AdminPassword));
        return client;
    }

    private sealed record AppSeed(int CourseId, int BatchId, string Marker);
}
