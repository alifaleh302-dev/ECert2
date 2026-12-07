using System.Net;
using ECert.Models;
using ECert.Services;
using ECert.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace ECert.Tests;

/// <summary>
/// Staff can disable a student account without deleting its history. Disabling must invalidate
/// every credential the portal and mobile app hold, not only flip the status flag.
/// </summary>
[Collection(AppCollection.Name)]
public class StudentAccountStatusTests
{
    private readonly AppFixture _fixture;

    public StudentAccountStatusTests(AppFixture fixture) => _fixture = fixture;

    private TestAppFactory Factory => _fixture.Factory;

    [Fact]
    public void Verified_account_requires_password_and_a_verified_channel()
    {
        var student = new Student { PhoneVerifiedAt = DateTime.Now };
        Assert.True(student.HasVerifiedContact());
        Assert.False(student.IsVerified());

        student.PasswordHash = "hashed";
        Assert.True(student.IsVerified());

        student.PhoneVerifiedAt = null;
        Assert.False(student.IsVerified());
    }

    [Fact]
    public async Task Admin_disables_account_and_revokes_every_access_path()
    {
        var phone = NewPhone();
        var seed = await Factory.SeedPortalStudentAsync(phone);
        var (refreshToken, otpToken, otpCode) = await PrepareAccessArtifactsAsync(seed.StudentId, phone);

        var admin = await SignInAdminAsync();
        var response = await admin.PostFormAsync($"/Students/Details/{seed.StudentId}",
            "/Students/DisableAccount", new Dictionary<string, string>
            {
                ["id"] = seed.StudentId.ToString(),
                ["reason"] = "طلب إداري"
            });

        response.EnsureSuccessStatusCode();
        Assert.Equal($"/Students/Details/{seed.StudentId}",
            response.RequestMessage?.RequestUri?.AbsolutePath);

        var student = await LoadStudentAsync(seed.StudentId);
        Assert.Equal(StudentStatuses.Inactive, student.Status);

        using (var scope = Factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ECert.Data.ECertDbContext>();
            Assert.NotNull((await db.StudentRefreshTokens.SingleAsync(t => t.StudentId == seed.StudentId)).RevokedAt);
            Assert.False(await db.StudentPushDevices.AnyAsync(d => d.StudentId == seed.StudentId));
            Assert.NotNull((await db.StudentOtpChallenges.SingleAsync(c => c.StudentId == seed.StudentId)).ConsumedAt);
        }

        using (var scope = Factory.Services.CreateScope())
        {
            var auth = scope.ServiceProvider.GetRequiredService<StudentAuthService>();
            var passwordLogin = await auth.AuthenticateAsync(phone, TestAppFactory.PortalPassword);
            Assert.False(passwordLogin.Ok);
            var refresh = await auth.RefreshAsync(refreshToken, "127.0.0.1", "test");
            Assert.False(refresh.Ok);
        }

        using (var scope = Factory.Services.CreateScope())
        {
            var otp = scope.ServiceProvider.GetRequiredService<StudentOtpService>();
            var verify = await otp.VerifyAsync(otpToken, otpCode);
            Assert.False(verify.Ok);
        }
    }

    [Fact]
    public async Task Admin_reenables_account_and_password_login_works_again()
    {
        var phone = NewPhone();
        var seed = await Factory.SeedPortalStudentAsync(phone);
        var admin = await SignInAdminAsync();

        await admin.PostFormAsync($"/Students/Details/{seed.StudentId}", "/Students/DisableAccount",
            new Dictionary<string, string> { ["id"] = seed.StudentId.ToString() });
        var disabled = await admin.PostFormAsync($"/Students/Details/{seed.StudentId}",
            "/Students/EnableAccount", new Dictionary<string, string> { ["id"] = seed.StudentId.ToString() });

        disabled.EnsureSuccessStatusCode();
        Assert.Equal(StudentStatuses.Active, (await LoadStudentAsync(seed.StudentId)).Status);

        using var scope = Factory.Services.CreateScope();
        var auth = scope.ServiceProvider.GetRequiredService<StudentAuthService>();
        var login = await auth.AuthenticateAsync(phone, TestAppFactory.PortalPassword);
        Assert.True(login.Ok);
    }

    [Fact]
    public async Task Disabled_student_cannot_sign_in_through_the_portal()
    {
        var phone = NewPhone();
        var seed = await Factory.SeedPortalStudentAsync(phone);
        var admin = await SignInAdminAsync();
        await admin.PostFormAsync($"/Students/Details/{seed.StudentId}", "/Students/DisableAccount",
            new Dictionary<string, string> { ["id"] = seed.StudentId.ToString() });

        var client = AppClient.Create(Factory);
        var token = await client.FetchTokenAsync("/portal/login");
        var response = await client.PostFormWithTokenAsync(token, "/portal/login", new[]
        {
            new KeyValuePair<string, string>("Identifier", phone),
            new KeyValuePair<string, string>("Password", TestAppFactory.PortalPassword)
        });

        var html = WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync());
        Assert.Contains("بيانات الدخول غير صحيحة", html);
        Assert.NotEqual("/portal", response.RequestMessage?.RequestUri?.AbsolutePath);
    }

    [Fact]
    public async Task View_only_staff_cannot_disable_account()
    {
        var seed = await Factory.SeedPortalStudentAsync(NewPhone());
        var (username, password) = await ContentTestSupport.CreateUserWithRoleAsync(
            _fixture, AdminPermissions.ViewStudents);
        var client = AppClient.Create(Factory);
        await client.LoginAsync(username, password);

        var response = await client.PostFormWithTokenAsync(
            await client.FetchTokenAsync("/portal/login"), "/Students/DisableAccount",
            new Dictionary<string, string>
            {
                ["id"] = seed.StudentId.ToString()
            });

        Assert.True(AppClient.IsDenied(response));
        Assert.Equal(StudentStatuses.Active, (await LoadStudentAsync(seed.StudentId)).Status);
    }

    private async Task<(string RefreshToken, string OtpToken, string OtpCode)> PrepareAccessArtifactsAsync(
        int studentId, string phone)
    {
        using var scope = Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ECert.Data.ECertDbContext>();
        var auth = scope.ServiceProvider.GetRequiredService<StudentAuthService>();
        var otp = scope.ServiceProvider.GetRequiredService<StudentOtpService>();

        var student = await db.Students.SingleAsync(s => s.StudentId == studentId);
        var refresh = await auth.IssueRefreshTokenAsync(student, "127.0.0.1", "test");
        var ticket = await otp.IssueAsync(student, StudentOtpChallenge.WhatsAppChannel, phone, "127.0.0.1");

        db.StudentPushDevices.Add(new StudentPushDevice
        {
            StudentId = studentId,
            Token = $"test-{Guid.NewGuid():N}",
            Platform = "android"
        });
        await db.SaveChangesAsync();

        Assert.True(ticket.Sent);
        return (refresh.Token, ticket.Token, ticket.Code!);
    }

    private async Task<AppClient> SignInAdminAsync()
    {
        var client = AppClient.Create(Factory);
        var landing = await client.LoginAsync("admin", TestAppFactory.AdminPassword);
        Assert.Equal("/Dashboard", landing);
        return client;
    }

    private async Task<Student> LoadStudentAsync(int studentId)
    {
        using var scope = Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ECert.Data.ECertDbContext>();
        return await db.Students.AsNoTracking().SingleAsync(s => s.StudentId == studentId);
    }

    private static string NewPhone() => $"+9677{Random.Shared.Next(10000000, 99999999)}";
}
