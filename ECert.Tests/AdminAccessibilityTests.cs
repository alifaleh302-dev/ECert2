using System.Net;
using System.Text.RegularExpressions;
using ECert.Tests.Infrastructure;
using Xunit;

namespace ECert.Tests;

/// <summary>
/// Accessibility guardrails for the admin list/edit screens and the public course catalogue:
/// skip links, one main landmark, captioned tables with column scopes, labelled search fields,
/// and a live validation summary.
/// </summary>
[Collection(AppCollection.Name)]
public class AdminAccessibilityTests
{
    private readonly AppFixture _fixture;

    public AdminAccessibilityTests(AppFixture fixture) => _fixture = fixture;

    [Theory]
    [InlineData("/CoursesManage")]
    [InlineData("/Students")]
    [InlineData("/BatchesManage")]
    public async Task Admin_list_pages_have_landmarks_captioned_tables_and_labelled_search(string path)
    {
        var client = await ContentTestSupport.SignInAdminAsync(_fixture);
        var html = WebUtility.HtmlDecode(await client.GetStringAsync(path));

        Assert.Equal(1, CountHeadings(html, "h1"));
        Assert.Contains("dir=\"rtl\"", html);
        Assert.Contains("تخطي إلى المحتوى", html);
        Assert.Contains("<main", html);
        Assert.Contains("id=\"adminContent\"", html);
        Assert.Contains("<table", html);
        Assert.Contains("<caption", html);
        Assert.Contains("scope=\"col\"", html);
        Assert.Matches("for=\"(pageSearch|courseSearch)\"", html);
    }

    [Fact]
    public async Task Admin_course_form_has_a_live_validation_summary()
    {
        var client = await ContentTestSupport.SignInAdminAsync(_fixture);
        var html = WebUtility.HtmlDecode(await client.GetStringAsync("/CoursesManage/Create"));

        Assert.Contains("role=\"alert\"", html);
        Assert.Contains("aria-live=\"polite\"", html);
        Assert.Contains("<label", html);
    }

    [Fact]
    public async Task Public_course_pages_have_a_skip_link_and_labelled_search()
    {
        var client = AppClient.Create(_fixture.Factory);
        var listHtml = WebUtility.HtmlDecode(await client.GetStringAsync("/PublicCourses"));

        Assert.Contains("تخطي إلى المحتوى", listHtml);
        Assert.Contains("<main id=\"mainContent\"", listHtml);
        Assert.Contains("for=\"courseSearch\"", listHtml);
        Assert.Contains("role=\"search\"", listHtml);

        var courseId = await _fixture.Factory.CreateCourseAsync($"دورة وصول {Guid.NewGuid():N}"[..24]);
        var detailsHtml = WebUtility.HtmlDecode(
            await client.GetStringAsync($"/PublicCourses/Details/{courseId}"));

        Assert.Contains("تخطي إلى المحتوى", detailsHtml);
        Assert.Contains("<main id=\"mainContent\"", detailsHtml);
        Assert.Contains("aria-current=\"page\"", detailsHtml);
    }

    private static int CountHeadings(string html, string tag) =>
        Regex.Matches(html, $"<{tag}[\\s>]", RegexOptions.IgnoreCase).Count;
}
