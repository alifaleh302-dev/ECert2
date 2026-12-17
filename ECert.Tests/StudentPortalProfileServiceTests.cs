using System.Net;
using System.Text.Json;
using ECert.Models;
using ECert.Models.ViewModels;
using ECert.Services;
using ECert.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace ECert.Tests;

/// <summary>
/// Direct coverage for the services extracted out of <see cref="ECert.Controllers.StudentPortalController"/>,
/// plus one HTTP regression that proves the controller still maps their results to TempData and views.
/// </summary>
[Collection(AppCollection.Name)]
public class StudentPortalProfileServiceTests
{
    private readonly AppFixture _fixture;

    public StudentPortalProfileServiceTests(AppFixture fixture) => _fixture = fixture;

    private TestAppFactory Factory => _fixture.Factory;

    [Fact]
    public async Task Profile_update_service_reports_validation_errors_without_saving()
    {
        var seed = await Factory.SeedPortalStudentAsync(NewPhone(), fullName: "طالب خدمة الملف");

        await using var scope = Factory.Services.CreateAsyncScope();
        var service = scope.ServiceProvider.GetRequiredService<StudentProfileService>();

        var result = await service.UpdateAsync(seed.StudentId, new PortalProfileEditViewModel
        {
            FullNameArabic = "اسم مختلف",
            FullNameEnglish = "Different Name",
            Gender = "غير معروف"
        }, modelStateValid: true, clientIp: "127.0.0.1");

        Assert.Equal(ProfileUpdateStatus.ValidationFailed, result.Status);
        Assert.NotNull(result.Errors);
        Assert.Contains(result.Errors,
            e => e.Field == nameof(PortalProfileEditViewModel.Gender));

        var stored = await Factory.WithDbAsync(db => db.Students.AsNoTracking()
            .Where(s => s.StudentId == seed.StudentId)
            .Select(s => s.FullNameArabic)
            .SingleAsync());
        Assert.Equal("طالب خدمة الملف", stored);
    }

    [Fact]
    public async Task Contact_service_rejects_an_email_owned_by_another_student()
    {
        var existingEmail = NewEmail();
        await Factory.SeedPortalStudentAsync(NewPhone(), email: existingEmail);
        var seed = await Factory.SeedPortalStudentAsync(NewPhone());

        await using var scope = Factory.Services.CreateAsyncScope();
        var service = scope.ServiceProvider.GetRequiredService<StudentContactChangeService>();

        var result = await service.RequestEmailOtpAsync(
            seed.StudentId, existingEmail.ToUpperInvariant(), "127.0.0.1");

        Assert.Equal(ContactChangeStatus.ValidationFailed, result.Status);
        Assert.Equal("Email", result.Field);
        Assert.Equal(0, Factory.Messages.CountFor(existingEmail));
    }

    [Fact]
    public async Task Contact_service_changes_the_phone_only_after_the_code_sent_to_the_current_number()
    {
        var phone = NewPhone();
        var seed = await Factory.SeedPortalStudentAsync(phone);
        var newPhone = NewPhone();

        await using var scope = Factory.Services.CreateAsyncScope();
        var service = scope.ServiceProvider.GetRequiredService<StudentContactChangeService>();

        var requested = await service.RequestPhoneOtpAsync(seed.StudentId, newPhone, "127.0.0.1");

        Assert.Equal(ContactChangeStatus.Ok, requested.Status);
        Assert.Equal(StudentOtpChallenge.WhatsAppChannel, requested.Channel);
        Assert.False(string.IsNullOrWhiteSpace(requested.Token));

        var currentPhone = PhoneNumbers.Normalize(phone)!;
        var code = Factory.Messages.LastCodeFor(currentPhone);
        Assert.False(string.IsNullOrWhiteSpace(code));

        var unchanged = await Factory.WithDbAsync(db => db.Students.AsNoTracking()
            .Where(s => s.StudentId == seed.StudentId)
            .Select(s => s.Phone)
            .SingleAsync());
        Assert.Equal(currentPhone, unchanged);

        var verified = await service.VerifyPhoneOtpAsync(
            seed.StudentId, requested.Token, code, requested.PendingValue, "127.0.0.1");
        Assert.Equal(ContactChangeStatus.Ok, verified.Status);

        var updated = await Factory.WithDbAsync(db => db.Students.AsNoTracking()
            .Where(s => s.StudentId == seed.StudentId)
            .Select(s => s.Phone)
            .SingleAsync());
        Assert.Equal(PhoneNumbers.Normalize(newPhone), updated);
    }

    [Fact]
    public async Task Password_service_consumes_the_code_and_checks_the_current_password()
    {
        var phone = NewPhone();
        var seed = await Factory.SeedPortalStudentAsync(phone);
        var currentPhone = PhoneNumbers.Normalize(phone)!;

        await using var scope = Factory.Services.CreateAsyncScope();
        var service = scope.ServiceProvider.GetRequiredService<StudentPasswordChangeService>();

        var first = await service.RequestOtpAsync(seed.StudentId, "127.0.0.1");
        Assert.Equal(PasswordChangeStatus.Ok, first.Status);
        var firstCode = Factory.Messages.LastCodeFor(currentPhone);

        var wrongCurrent = await service.ChangeAsync(
            seed.StudentId, first.Token, firstCode, "Wrong@12345", "NewPortal@12345",
            modelStateValid: true);

        Assert.Equal(PasswordChangeStatus.ValidationFailed, wrongCurrent.Status);
        Assert.Equal(nameof(PortalPasswordChangeViewModel.CurrentPassword), wrongCurrent.Field);

        var second = await service.RequestOtpAsync(seed.StudentId, "127.0.0.1");
        Assert.Equal(PasswordChangeStatus.Ok, second.Status);
        var secondCode = Factory.Messages.LastCodeFor(currentPhone);

        var changed = await service.ChangeAsync(
            seed.StudentId, second.Token, secondCode, TestAppFactory.PortalPassword,
            "NewPortal@12345", modelStateValid: true);

        Assert.Equal(PasswordChangeStatus.Ok, changed.Status);
        Assert.NotNull(changed.Student);
        Assert.True(StudentAuthService.VerifyPassword(changed.Student, "NewPortal@12345"));
    }

    [Fact]
    public async Task Valid_profile_update_creates_a_pending_admin_request()
    {
        var phone = NewPhone();
        var seed = await Factory.SeedPortalStudentAsync(phone);
        var client = await SignInAsync(phone);

        var token = await client.FetchTokenAsync("/portal/profile");
        var response = await client.PostFormWithTokenAsync(token, "/portal/profile", new[]
        {
            new KeyValuePair<string, string>("FullNameArabic", "اسم محدث"),
            new KeyValuePair<string, string>("FullNameEnglish", "Updated Name"),
            new KeyValuePair<string, string>("Gender", "Female")
        });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("/portal/profile", response.RequestMessage?.RequestUri?.AbsolutePath);

        var pending = await Factory.WithDbAsync(db => db.StudentProfileChangeRequests.AsNoTracking()
            .Where(r => r.StudentId == seed.StudentId &&
                        r.Kind == StudentProfileChangeRequestKinds.Profile &&
                        r.Status == StudentProfileChangeRequestStatuses.Pending)
            .Select(r => new { r.RequestedFullNameArabic, r.RequestedGender })
            .SingleAsync());
        Assert.Equal("اسم محدث", pending.RequestedFullNameArabic);
        Assert.Equal("Female", pending.RequestedGender);

        var stored = await Factory.WithDbAsync(db => db.Students.AsNoTracking()
            .Where(s => s.StudentId == seed.StudentId)
            .Select(s => new { s.FullNameArabic, s.Gender })
            .SingleAsync());
        Assert.NotEqual("اسم محدث", stored.FullNameArabic);
        Assert.NotEqual("Female", stored.Gender);
    }

    [Fact]
    public async Task Phone_admin_approval_creates_one_pending_request_and_rejects_a_second()
    {
        var phone = NewPhone();
        var seed = await Factory.SeedPortalStudentAsync(phone);
        var client = await SignInAsync(phone);
        var newPhone = NewPhone();

        var token = await client.FetchTokenAsync("/portal/profile/contact");
        var first = await client.PostFormWithTokenAsync(token, "/portal/profile/phone/request-admin",
            new[] { new KeyValuePair<string, string>("NewPhone", newPhone) });

        Assert.Equal("/portal/profile/contact", first.RequestMessage?.RequestUri?.AbsolutePath);

        var pending = await Factory.WithDbAsync(db => db.StudentProfileChangeRequests.AsNoTracking()
            .CountAsync(r => r.StudentId == seed.StudentId &&
                             r.Kind == StudentProfileChangeRequestKinds.Phone &&
                             r.Status == StudentProfileChangeRequestStatuses.Pending));
        Assert.Equal(1, pending);

        var secondToken = await client.FetchTokenAsync("/portal/profile/contact");
        var second = await client.PostFormWithTokenAsync(secondToken, "/portal/profile/phone/request-admin",
            new[] { new KeyValuePair<string, string>("NewPhone", NewPhone()) });

        Assert.Equal(HttpStatusCode.OK, second.StatusCode);
        Assert.Contains("لديك طلب تغيير رقم قيد المراجعة بالفعل.",
            Decode(await second.Content.ReadAsStringAsync()));
    }

    private async Task<AppClient> SignInAsync(string phone)
    {
        var client = AppClient.Create(Factory);
        var request = await client.PostJsonAsync("/api/portal/auth/request-code", new { identifier = phone });
        using var requestDoc = JsonDocument.Parse(await request.Content.ReadAsStringAsync());
        Assert.True(requestDoc.RootElement.GetProperty("success").GetBoolean());
        var token = requestDoc.RootElement.GetProperty("data").GetProperty("token").GetString();
        Assert.False(string.IsNullOrWhiteSpace(token));

        var code = Factory.Messages.LastCodeFor(PhoneNumbers.Normalize(phone)!)!;
        var verify = await client.PostJsonAsync("/api/portal/auth/verify-code", new { token, code });
        using var verifyDoc = JsonDocument.Parse(await verify.Content.ReadAsStringAsync());
        Assert.True(verifyDoc.RootElement.GetProperty("success").GetBoolean());
        return client;
    }

    private static string Decode(string html) => WebUtility.HtmlDecode(html);

    private static string NewPhone() => "+9677" + Random.Shared.Next(1000000, 9999999);

    private static string NewEmail() => $"portal.{Guid.NewGuid():N}@example.com";
}
