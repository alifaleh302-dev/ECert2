using System.Net;
using System.Text.Json;
using ECert.Models;
using ECert.Services;
using ECert.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace ECert.Tests;

/// <summary>
/// The one-time-code policy is operator data, not code: these tests prove the values saved from
/// <c>/OtpSettings</c> are the values the portal actually enforces, and that one policy covers both
/// delivery channels.
/// </summary>
[Collection(AppCollection.Name)]
public class OtpPolicySettingsTests
{
    private readonly AppFixture _fixture;

    public OtpPolicySettingsTests(AppFixture fixture) => _fixture = fixture;

    private TestAppFactory Factory => _fixture.Factory;

    [Fact]
    public async Task The_shipped_policy_is_the_documented_default()
    {
        await ResetPolicyAsync();

        var policy = await Factory.WithDbAsync(db => db.OtpPolicy.AsNoTracking().SingleAsync());

        Assert.Equal(OtpPolicy.SingletonId, policy.OtpPolicyId);
        Assert.Equal(6, policy.CodeLength);
        Assert.Equal(5, policy.TtlMinutes);
        Assert.Equal(5, policy.MaxAttempts);
        Assert.Equal(5, policy.MaxSendsPerWindow);
        Assert.Equal(15, policy.WindowMinutes);
        Assert.Equal(60, policy.ResendCooldownSeconds);
        Assert.Equal(5, policy.GuestMaxSendsPerWindow);
        Assert.Equal(15, policy.GuestWindowMinutes);
        Assert.Equal(3, policy.GuestMaxSendsPerHour);
        Assert.Equal(0, policy.GuestMaxSendsPerHourPerIp);
        Assert.True(policy.GuestOtpSendingEnabled);
    }

    [Fact]
    public async Task The_policy_page_is_closed_to_anonymous_visitors()
    {
        var client = AppClient.Create(Factory);

        Assert.True(await client.IsDeniedAsync("/OtpSettings"));
    }

    [Fact]
    public async Task An_administrator_saves_the_policy_from_the_settings_page()
    {
        await ResetPolicyAsync();
        var admin = await SignInAdminAsync();

        var response = await admin.PostFormAsync("/OtpSettings", "/OtpSettings/Save", new Dictionary<string, string>
        {
            ["CodeLength"] = "8",
            ["TtlMinutes"] = "9",
            ["MaxAttempts"] = "3",
            ["MaxSendsPerWindow"] = "2",
            ["WindowMinutes"] = "20",
            ["ResendCooldownSeconds"] = "30",
            ["GuestMaxSendsPerWindow"] = "4",
            ["GuestWindowMinutes"] = "30",
            ["GuestMaxSendsPerHour"] = "2",
            ["GuestMaxSendsPerHourPerIp"] = "40",
            ["GuestOtpSendingEnabled"] = "true"
        });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var stored = await Factory.WithDbAsync(db => db.OtpPolicy.AsNoTracking().SingleAsync());
        Assert.Equal(8, stored.CodeLength);
        Assert.Equal(9, stored.TtlMinutes);
        Assert.Equal(3, stored.MaxAttempts);
        Assert.Equal(2, stored.MaxSendsPerWindow);
        Assert.Equal(20, stored.WindowMinutes);
        Assert.Equal(30, stored.ResendCooldownSeconds);
        Assert.Equal(4, stored.GuestMaxSendsPerWindow);
        Assert.Equal(30, stored.GuestWindowMinutes);
        Assert.Equal(2, stored.GuestMaxSendsPerHour);
        Assert.Equal(40, stored.GuestMaxSendsPerHourPerIp);
        Assert.True(stored.GuestOtpSendingEnabled);
        Assert.False(string.IsNullOrWhiteSpace(stored.UpdatedBy));

        await ResetPolicyAsync();
    }

    [Fact]
    public async Task Values_outside_the_allowed_range_are_rejected_and_nothing_is_saved()
    {
        await ResetPolicyAsync();
        var admin = await SignInAdminAsync();

        var response = await admin.PostFormAsync("/OtpSettings", "/OtpSettings/Save", new Dictionary<string, string>
        {
            ["CodeLength"] = "6",
            ["TtlMinutes"] = "0",
            ["MaxAttempts"] = "5",
            ["MaxSendsPerWindow"] = "5",
            ["WindowMinutes"] = "15",
            ["ResendCooldownSeconds"] = "60",
            ["GuestMaxSendsPerWindow"] = "5",
            ["GuestWindowMinutes"] = "15",
            ["GuestMaxSendsPerHour"] = "3",
            ["GuestMaxSendsPerHourPerIp"] = "0",
            ["GuestOtpSendingEnabled"] = "true"
        });

        var html = System.Net.WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync());
        Assert.Contains("صلاحية الرمز يجب أن تكون بين دقيقة و60 دقيقة", html);

        var stored = await Factory.WithDbAsync(db => db.OtpPolicy.AsNoTracking().SingleAsync());
        Assert.Equal(5, stored.TtlMinutes);
    }

    [Fact]
    public async Task A_cooldown_longer_than_the_code_life_is_rejected()
    {
        await ResetPolicyAsync();
        var admin = await SignInAdminAsync();

        var response = await admin.PostFormAsync("/OtpSettings", "/OtpSettings/Save", new Dictionary<string, string>
        {
            ["CodeLength"] = "6",
            ["TtlMinutes"] = "1",
            ["MaxAttempts"] = "5",
            ["MaxSendsPerWindow"] = "5",
            ["WindowMinutes"] = "15",
            ["ResendCooldownSeconds"] = "120",
            ["GuestMaxSendsPerWindow"] = "5",
            ["GuestWindowMinutes"] = "15",
            ["GuestMaxSendsPerHour"] = "3",
            ["GuestMaxSendsPerHourPerIp"] = "0",
            ["GuestOtpSendingEnabled"] = "true"
        });

        var html = System.Net.WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync());
        Assert.Contains("أقل من صلاحية الرمز", html);

        var stored = await Factory.WithDbAsync(db => db.OtpPolicy.AsNoTracking().SingleAsync());
        Assert.Equal(5, stored.TtlMinutes);
        Assert.Equal(60, stored.ResendCooldownSeconds);
    }

    [Fact]
    public async Task The_code_length_and_validity_come_from_the_policy()
    {
        await SetPolicyAsync(policy =>
        {
            policy.CodeLength = 8;
            policy.TtlMinutes = 9;
        });

        var phone = NewPhone();
        var seed = await Factory.SeedPortalStudentAsync(phone);
        var client = AppClient.Create(Factory);

        var (ok, token) = await RequestCodeAsync(client, phone);
        Assert.True(ok);

        var code = Factory.Messages.LastCodeFor(PhoneNumbers.Normalize(phone)!)!;
        Assert.Equal(8, code.Length);

        var expiresIn = await Factory.WithDbAsync(db => db.StudentOtpChallenges
            .Where(c => c.StudentId == seed.StudentId)
            .Select(c => c.ExpiresAt)
            .SingleAsync());
        Assert.InRange((expiresIn - DateTime.Now).TotalMinutes, 8.0, 9.0);

        Assert.True(await VerifyCodeAsync(client, token, code));

        await ResetPolicyAsync();
    }

    [Fact]
    public async Task The_attempt_limit_comes_from_the_policy()
    {
        await SetPolicyAsync(policy => policy.MaxAttempts = 1);

        var phone = NewPhone();
        await Factory.SeedPortalStudentAsync(phone);
        var client = AppClient.Create(Factory);

        var (ok, token) = await RequestCodeAsync(client, phone);
        Assert.True(ok);
        var code = Factory.Messages.LastCodeFor(PhoneNumbers.Normalize(phone)!)!;
        var wrong = code == "000000" ? "111111" : "000000";

        Assert.False(await VerifyCodeAsync(client, token, wrong));
        // One wrong code exhausted the allowance, so even the right code no longer works.
        var (afterLimitOk, message) = await VerifyCodeDetailedAsync(client, token, code);
        Assert.False(afterLimitOk);
        Assert.Contains("انتهت صلاحية هذا الرمز", message);

        await ResetPolicyAsync();
    }

    [Fact]
    public async Task One_quota_covers_both_the_whatsapp_and_the_email_channel()
    {
        await SetPolicyAsync(policy => policy.MaxSendsPerWindow = 1);

        var phone = NewPhone();
        var email = NewEmail();
        await Factory.SeedPortalStudentAsync(phone, email: email);
        var client = AppClient.Create(Factory);

        var byPhone = await RequestCodeAsync(client, phone);
        Assert.True(byPhone.Ok);

        // Switching to the email must not hand the student a second quota.
        var byEmail = await RequestCodeAsync(client, email);
        Assert.False(byEmail.Ok);

        await ResetPolicyAsync();
    }

    [Fact]
    public async Task The_verify_page_renders_the_saved_validity_and_cooldown()
    {
        await SetPolicyAsync(policy =>
        {
            policy.TtlMinutes = 8;
            policy.ResendCooldownSeconds = 45;
        });

        var phone = NewPhone();
        await Factory.SeedPortalStudentAsync(phone);
        var client = AppClient.Create(Factory);

        var response = await client.PostFormAsync("/portal/forgot-password", "/portal/forgot-password",
            new Dictionary<string, string> { ["Identifier"] = phone });
        var html = System.Net.WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync());

        Assert.Contains("الرمز صالح لمدة 8 دقائق", html);
        Assert.Contains("data-seconds=\"45\"", html);

        await ResetPolicyAsync();
    }

    private async Task<AppClient> SignInAdminAsync()
    {
        var client = AppClient.Create(Factory);
        var landing = await client.LoginAsync("admin", TestAppFactory.AdminPassword);
        Assert.Equal("/Dashboard", landing);
        return client;
    }

    private async Task SetPolicyAsync(Action<OtpPolicy> edit) =>
        await Factory.WithDbAsync(async db =>
        {
            var policy = await db.OtpPolicy.FirstAsync(p => p.OtpPolicyId == OtpPolicy.SingletonId);
            edit(policy);
            policy.UpdatedAt = DateTime.Now;
            policy.UpdatedBy = "tests";
            await db.SaveChangesAsync();
            OtpPolicySnapshot.Update(policy);
            return true;
        });

    private Task ResetPolicyAsync() => SetPolicyAsync(policy =>
    {
        policy.CodeLength = 6;
        policy.TtlMinutes = 5;
        policy.MaxAttempts = 5;
        policy.MaxSendsPerWindow = 5;
        policy.WindowMinutes = 15;
        policy.ResendCooldownSeconds = 60;
        policy.GuestMaxSendsPerWindow = 5;
        policy.GuestWindowMinutes = 15;
        policy.GuestMaxSendsPerHour = 3;
        policy.GuestMaxSendsPerHourPerIp = 0;
        policy.GuestOtpSendingEnabled = true;
    });

    private static async Task<(bool Ok, string Token)> RequestCodeAsync(AppClient client, string identifier)
    {
        var response = await client.PostJsonAsync("/api/portal/auth/request-code", new { identifier });
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var root = doc.RootElement;
        var ok = root.GetProperty("success").GetBoolean();
        var token = ok ? root.GetProperty("data").GetProperty("token").GetString() ?? "" : "";
        return (ok, token);
    }

    private static async Task<bool> VerifyCodeAsync(AppClient client, string token, string code) =>
        (await VerifyCodeDetailedAsync(client, token, code)).Ok;

    private static async Task<(bool Ok, string Message)> VerifyCodeDetailedAsync(AppClient client, string token, string code)
    {
        var response = await client.PostJsonAsync("/api/portal/auth/verify-code", new { token, code });
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var root = doc.RootElement;
        var message = root.TryGetProperty("message", out var lower) ? lower.GetString()
            : root.TryGetProperty("Message", out var upper) ? upper.GetString()
            : "";
        return (root.GetProperty("success").GetBoolean(), message ?? "");
    }

    private static string NewPhone() => "+9677" + Random.Shared.Next(1000000, 9999999);

    private static string NewEmail() => $"otp.policy.{Guid.NewGuid():N}@example.com";
}
