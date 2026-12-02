using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using ECert.Services;
using ECert.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace ECert.Tests;

/// <summary>
/// Covers the portal's password lifecycle end to end: first-time OTP activation, forced password
/// setup, daily password login, profile change with OTP, forgot-password reset and mobile refresh
/// token rotation.
/// </summary>
[Collection(AppCollection.Name)]
public class StudentPasswordAuthTests
{
    private const string NewPassword = "NewPortal@12345";
    private readonly AppFixture _fixture;

    public StudentPasswordAuthTests(AppFixture fixture) => _fixture = fixture;

    private TestAppFactory Factory => _fixture.Factory;

    [Fact]
    public async Task First_time_otp_requires_a_password_before_opening_the_portal()
    {
        var phone = NewPhone();
        var seed = await Factory.SeedPortalStudentAsync(phone, password: null);
        var client = AppClient.Create(Factory);

        var (ok, token, purpose) = await RequestCodeAsync(client, phone);
        Assert.True(ok);
        Assert.Equal("Setup", purpose);
        var code = Factory.Messages.LastCodeFor(PhoneNumbers.Normalize(phone)!)!;

        var verify = await client.PostJsonAsync("/api/portal/auth/verify-code", new { token, code });
        using var verifyDoc = JsonDocument.Parse(await verify.Content.ReadAsStringAsync());
        Assert.True(verifyDoc.RootElement.GetProperty("success").GetBoolean());
        var data = verifyDoc.RootElement.GetProperty("data");
        Assert.True(data.GetProperty("requiresPasswordSetup").GetBoolean());
        var setupToken = data.GetProperty("passwordSetupToken").GetString();
        Assert.False(string.IsNullOrWhiteSpace(setupToken));

        // No portal cookie is issued before the password exists.
        var blocked = await client.GetAsync("/api/portal/me");
        Assert.Equal(HttpStatusCode.Unauthorized, blocked.StatusCode);

        var set = await client.PostJsonAsync("/api/portal/auth/set-password", new
        {
            passwordSetupToken = setupToken,
            newPassword = NewPassword,
            confirmPassword = NewPassword
        });
        using var setDoc = JsonDocument.Parse(await set.Content.ReadAsStringAsync());
        Assert.True(setDoc.RootElement.GetProperty("success").GetBoolean());
        Assert.False(setDoc.RootElement.GetProperty("data").GetProperty("requiresPasswordSetup").GetBoolean());

        var me = await client.GetAsync("/api/portal/me");
        Assert.Equal(HttpStatusCode.OK, me.StatusCode);

        var login = await PasswordLoginAsync(AppClient.Create(Factory), phone, NewPassword);
        Assert.True(login);
        Assert.NotNull(seed);
    }

    [Fact]
    public async Task First_time_mvc_otp_lands_on_the_password_page_before_the_portal()
    {
        var phone = NewPhone();
        await Factory.SeedPortalStudentAsync(phone, password: null);
        var client = AppClient.Create(Factory);

        var send = await client.PostFormAsync("/portal/otp", "/portal/otp",
            new[] { new KeyValuePair<string, string>("Identifier", phone) });
        Assert.Equal("/portal/verify", send.RequestMessage?.RequestUri?.AbsolutePath);
        var verifyHtml = await send.Content.ReadAsStringAsync();
        var hiddenToken = HiddenToken(verifyHtml);

        var code = Factory.Messages.LastCodeFor(PhoneNumbers.Normalize(phone)!)!;
        var verifyFormToken = await client.FetchTokenAsync("/portal/verify");
        var verify = await client.PostFormWithTokenAsync(verifyFormToken, "/portal/verify", new[]
        {
            new KeyValuePair<string, string>("Token", hiddenToken),
            new KeyValuePair<string, string>("Code", code)
        });
        Assert.Equal("/portal/set-password", verify.RequestMessage?.RequestUri?.AbsolutePath);

        var setHtml = await verify.Content.ReadAsStringAsync();
        var setupToken = HiddenToken(setHtml);
        var setFormToken = await client.FetchTokenAsync("/portal/set-password");
        var set = await client.PostFormWithTokenAsync(setFormToken, "/portal/set-password", new[]
        {
            new KeyValuePair<string, string>("Token", setupToken),
            new KeyValuePair<string, string>("NewPassword", NewPassword),
            new KeyValuePair<string, string>("ConfirmPassword", NewPassword)
        });
        Assert.Equal("/portal", set.RequestMessage?.RequestUri?.AbsolutePath);
        Assert.Contains("دوراتي", Decode(await set.Content.ReadAsStringAsync()));
    }

    [Fact]
    public async Task Daily_login_uses_the_password_and_sets_a_portal_cookie()
    {
        var phone = NewPhone();
        await Factory.SeedPortalStudentAsync(phone);
        var client = AppClient.Create(Factory);

        var formToken = await client.FetchTokenAsync("/portal/login");
        var response = await client.PostFormWithTokenAsync(formToken, "/portal/login", new[]
        {
            new KeyValuePair<string, string>("Identifier", phone),
            new KeyValuePair<string, string>("Password", TestAppFactory.PortalPassword)
        });

        Assert.Equal("/portal", response.RequestMessage?.RequestUri?.AbsolutePath);
        Assert.Contains("دوراتي", Decode(await response.Content.ReadAsStringAsync()));

        var wrong = AppClient.Create(Factory);
        var wrongToken = await wrong.FetchTokenAsync("/portal/login");
        var wrongResponse = await wrong.PostFormWithTokenAsync(wrongToken, "/portal/login", new[]
        {
            new KeyValuePair<string, string>("Identifier", phone),
            new KeyValuePair<string, string>("Password", "WrongPassword1")
        });
        Assert.Contains("بيانات الدخول غير صحيحة", Decode(await wrongResponse.Content.ReadAsStringAsync()));
    }

    [Fact]
    public async Task Forgot_password_reset_otp_sets_a_new_password()
    {
        var phone = NewPhone();
        await Factory.SeedPortalStudentAsync(phone);
        var client = AppClient.Create(Factory);

        var send = await client.PostFormAsync("/portal/forgot-password", "/portal/forgot-password",
            new[] { new KeyValuePair<string, string>("Identifier", phone) });
        Assert.Equal("/portal/verify", send.RequestMessage?.RequestUri?.AbsolutePath);
        var verifyHtml = await send.Content.ReadAsStringAsync();
        var hiddenToken = HiddenToken(verifyHtml);

        var code = Factory.Messages.LastCodeFor(PhoneNumbers.Normalize(phone)!)!;
        var verifyFormToken = await client.FetchTokenAsync("/portal/verify");
        var verify = await client.PostFormWithTokenAsync(verifyFormToken, "/portal/verify", new[]
        {
            new KeyValuePair<string, string>("Token", hiddenToken),
            new KeyValuePair<string, string>("Code", code)
        });
        Assert.Equal("/portal/reset-password", verify.RequestMessage?.RequestUri?.AbsolutePath);

        var setHtml = await verify.Content.ReadAsStringAsync();
        var setupToken = HiddenToken(setHtml);
        var setFormToken = await client.FetchTokenAsync("/portal/reset-password");
        var set = await client.PostFormWithTokenAsync(setFormToken, "/portal/reset-password", new[]
        {
            new KeyValuePair<string, string>("Token", setupToken),
            new KeyValuePair<string, string>("NewPassword", NewPassword),
            new KeyValuePair<string, string>("ConfirmPassword", NewPassword)
        });
        Assert.Equal("/portal", set.RequestMessage?.RequestUri?.AbsolutePath);

        Assert.False(await PasswordLoginAsync(AppClient.Create(Factory), phone, TestAppFactory.PortalPassword));
        Assert.True(await PasswordLoginAsync(AppClient.Create(Factory), phone, NewPassword));
    }

    [Fact]
    public async Task Profile_change_password_requires_an_otp_and_invalidates_the_old_password()
    {
        var phone = NewPhone();
        var email = NewEmail();
        await Factory.SeedPortalStudentAsync(phone, email: email);
        var client = AppClient.Create(Factory);

        var loginToken = await client.FetchTokenAsync("/portal/login");
        var login = await client.PostFormWithTokenAsync(loginToken, "/portal/login", new[]
        {
            new KeyValuePair<string, string>("Identifier", phone),
            new KeyValuePair<string, string>("Password", TestAppFactory.PortalPassword)
        });
        Assert.Equal("/portal", login.RequestMessage?.RequestUri?.AbsolutePath);

        var profile = await client.PostFormAsync("/portal/profile", "/portal/profile/password/request-otp",
            Array.Empty<KeyValuePair<string, string>>());
        Assert.Equal("/portal/profile/security", profile.RequestMessage?.RequestUri?.AbsolutePath);
        var profileHtml = await profile.Content.ReadAsStringAsync();
        var otpToken = HiddenToken(profileHtml);
        Assert.False(string.IsNullOrWhiteSpace(otpToken));

        var code = Factory.Messages.LastCodeFor(email)!;
        var formToken = await client.FetchTokenAsync("/portal/profile/security");
        var change = await client.PostFormWithTokenAsync(formToken, "/portal/profile/password", new[]
        {
            new KeyValuePair<string, string>("Token", otpToken),
            new KeyValuePair<string, string>("Code", code),
            new KeyValuePair<string, string>("CurrentPassword", TestAppFactory.PortalPassword),
            new KeyValuePair<string, string>("NewPassword", NewPassword),
            new KeyValuePair<string, string>("ConfirmPassword", NewPassword)
        });
        Assert.Equal("/portal/profile/security", change.RequestMessage?.RequestUri?.AbsolutePath);

        Assert.False(await PasswordLoginAsync(AppClient.Create(Factory), phone, TestAppFactory.PortalPassword));
        Assert.True(await PasswordLoginAsync(AppClient.Create(Factory), phone, NewPassword));
    }

    [Fact]
    public async Task Refresh_token_rotates_and_the_old_token_is_revoked()
    {
        var phone = NewPhone();
        await Factory.SeedPortalStudentAsync(phone);
        var client = AppClient.Create(Factory);

        var login = await client.PostJsonAsync("/api/portal/auth/login", new
        {
            identifier = phone,
            password = TestAppFactory.PortalPassword
        });
        using var loginDoc = JsonDocument.Parse(await login.Content.ReadAsStringAsync());
        Assert.True(loginDoc.RootElement.GetProperty("success").GetBoolean());
        var oldRefresh = loginDoc.RootElement.GetProperty("data").GetProperty("refreshToken").GetString();
        Assert.False(string.IsNullOrWhiteSpace(oldRefresh));

        var stored = await Factory.WithDbAsync(db =>
            db.StudentRefreshTokens.AsNoTracking().OrderByDescending(t => t.StudentRefreshTokenId).FirstAsync());
        Assert.Equal(64, stored.TokenHash.Length);
        Assert.NotEqual(oldRefresh, stored.TokenHash);

        var refresh = await client.PostJsonAsync("/api/portal/auth/refresh", new { refreshToken = oldRefresh });
        using var refreshDoc = JsonDocument.Parse(await refresh.Content.ReadAsStringAsync());
        Assert.True(refreshDoc.RootElement.GetProperty("success").GetBoolean());
        var newRefresh = refreshDoc.RootElement.GetProperty("data").GetProperty("refreshToken").GetString();
        Assert.False(string.IsNullOrWhiteSpace(newRefresh));
        Assert.NotEqual(oldRefresh, newRefresh);

        var me = await client.GetAsync("/api/portal/me");
        Assert.Equal(HttpStatusCode.OK, me.StatusCode);

        var replay = await AppClient.Create(Factory).PostJsonAsync(
            "/api/portal/auth/refresh", new { refreshToken = oldRefresh });
        Assert.Equal(HttpStatusCode.Unauthorized, replay.StatusCode);

        var logout = await client.PostJsonAsync("/api/portal/auth/logout", new { });
        using var logoutDoc = JsonDocument.Parse(await logout.Content.ReadAsStringAsync());
        Assert.True(logoutDoc.RootElement.GetProperty("success").GetBoolean());
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/portal/me")).StatusCode);
    }

    [Fact]
    public async Task Merging_identities_keeps_one_password_and_clears_the_retired_one()
    {
        var keeperPhone = NewPhone();
        var duplicatePhone = NewPhone();
        var keeper = await Factory.SeedPortalStudentAsync(keeperPhone, password: null);
        var duplicate = await Factory.SeedPortalStudentAsync(duplicatePhone);

        using (var scope = Factory.Services.CreateScope())
        {
            var merge = scope.ServiceProvider.GetRequiredService<StudentMergeService>();
            await merge.MergeAsync(duplicate.StudentId, keeper.StudentId, "test");
        }

        var rows = await Factory.WithDbAsync(db => db.Students.AsNoTracking()
            .Where(s => s.StudentId == keeper.StudentId || s.StudentId == duplicate.StudentId)
            .Select(s => new { s.StudentId, s.PasswordHash })
            .ToListAsync());

        Assert.False(string.IsNullOrWhiteSpace(rows.Single(r => r.StudentId == keeper.StudentId).PasswordHash));
        Assert.Null(rows.Single(r => r.StudentId == duplicate.StudentId).PasswordHash);
        Assert.True(await PasswordLoginAsync(AppClient.Create(Factory), keeperPhone,
            TestAppFactory.PortalPassword));
    }

    private static async Task<bool> PasswordLoginAsync(AppClient client, string identifier, string password)
    {
        var response = await client.PostJsonAsync("/api/portal/auth/login", new { identifier, password });
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return doc.RootElement.GetProperty("success").GetBoolean();
    }

    private static async Task<(bool Ok, string Token, string Purpose)> RequestCodeAsync(AppClient client, string identifier)
    {
        var response = await client.PostJsonAsync("/api/portal/auth/request-code", new { identifier });
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var root = doc.RootElement;
        var ok = root.GetProperty("success").GetBoolean();
        if (!ok) return (false, "", "");
        var data = root.GetProperty("data");
        return (true, data.GetProperty("token").GetString() ?? "", data.GetProperty("purpose").GetString() ?? "");
    }

    private static string HiddenToken(string html)
    {
        var decoded = WebUtility.HtmlDecode(html);
        var match = Regex.Match(decoded, "name=\"Token\" value=\"([^\"]+)\"");
        return match.Success ? match.Groups[1].Value : string.Empty;
    }

    private static string Decode(string html) => WebUtility.HtmlDecode(html);

    private static string NewPhone() => "+9677" + Random.Shared.Next(1000000, 9999999);

    private static string NewEmail() => $"password.{Guid.NewGuid():N}@example.com";
}
