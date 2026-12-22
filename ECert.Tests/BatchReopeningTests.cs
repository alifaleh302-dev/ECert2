using System.Net;
using System.Text.Json;
using ECert.Models;
using ECert.Services;
using ECert.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace ECert.Tests;

[Collection(AppCollection.Name)]
public sealed class BatchReopeningTests(AppFixture fixture)
{
    private TestAppFactory Factory => fixture.Factory;

    [Fact]
    public async Task Reopening_completed_batch_keeps_registration_closed_and_preserves_enrollments_and_certificates()
    {
        var (courseId, id, _) = await MakeBatchAsync(BatchStatuses.Completed);
        var seed = await Factory.SeedPortalStudentAsync("+967777910065", courseId: courseId,
            withCertificate: true, status: EnrollmentStatuses.Completed);
        var reopen = await StaffAsync(AdminPermissions.ReopenBatch, courseId);
        var details = Details(id);
        var before = await reopen.GetStringAsync(details);
        Assert.Contains($"/BatchesManage/ReopenCompleted/{id}", before);
        await reopen.PostFormAsync(details, $"/BatchesManage/ReopenCompleted/{id}", Fields("reason", "  "));
        Assert.Equal(BatchStatuses.Completed, (await ReadBatchAsync(id)).Status);

        var token = await reopen.FetchTokenAsync(details);
        var response = await reopen.PostFormWithTokenAsync(token, $"/BatchesManage/ReopenCompleted/{id}", Fields("reason", "تصحيح سجل الحضور"));
        response.EnsureSuccessStatusCode();
        var stored = await ReadBatchAsync(id);
        Assert.Equal(BatchStatuses.InProgress, stored.Status);
        Assert.False(stored.IsAcceptingApplications);
        Assert.Null(stored.CompletedAt);
        Assert.Null(stored.CompletedBy);
        Assert.DoesNotContain("SetRegistrationDuringStudy", await reopen.GetStringAsync(details));
        Assert.True(AppClient.IsDenied(await reopen.PostFormWithTokenAsync(token,
            $"/BatchesManage/SetRegistrationDuringStudy/{id}", Fields("open", "true"))));
        await Factory.WithDbAsync(async db =>
        {
            Assert.Equal(EnrollmentStatuses.Completed, await db.Registrations.Where(r => r.RegistrationId == seed.RegistrationId)
                .Select(r => r.Status).SingleAsync());
            Assert.Equal("Valid", await db.Certificates.Where(c => c.CertificateId == seed.CertificateId)
                .Select(c => c.Status).SingleAsync());
            var audit = await db.AuditLogs.SingleAsync(a => a.EntityType == "Batch" && a.EntityId == id && a.Action == "Reopen");
            Assert.Contains("تصحيح سجل الحضور", audit.NewValues);
            return true;
        });
    }

    [Fact]
    public async Task Separate_window_updates_public_catalog_mobile_api_and_form_without_changing_study_state()
    {
        var (courseId, id, code) = await MakeBatchAsync(BatchStatuses.InProgress);
        var staff = await StaffAsync(AdminPermissions.ManageBatchRegistrationDuringStudy, courseId);
        var student = await Factory.SeedPortalStudentAsync("+967777910066");
        using var publicClient = Factory.CreateClient();
        var catalog = $"/PublicCourses/Details/{courseId}";
        var api = $"/api/v1/public/courses/{courseId}";
        var registration = $"/Registration/Register?courseId={courseId}&batchId={id}";
        Assert.DoesNotContain(code, await publicClient.GetStringAsync(catalog));
        Assert.DoesNotContain(code, await publicClient.GetStringAsync(api));
        Assert.False(await PortalOffersAsync(student.StudentId, courseId, id));
        var page = await staff.GetStringAsync(Details(id));
        Assert.Contains($"/BatchesManage/SetRegistrationDuringStudy/{id}", page);
        Assert.DoesNotContain("ReopenCompleted", page);

        await staff.PostFormAsync(Details(id), $"/BatchesManage/SetRegistrationDuringStudy/{id}", Fields("open", "true"));
        var opened = await ReadBatchAsync(id);
        Assert.Equal(BatchStatuses.InProgress, opened.Status);
        Assert.True(opened.IsAcceptingApplications);
        Assert.Contains(code, await publicClient.GetStringAsync(catalog));
        Assert.True(await PortalOffersAsync(student.StudentId, courseId, id));
        using (var document = JsonDocument.Parse(await publicClient.GetStringAsync(api)))
        {
            var batch = document.RootElement.GetProperty("data").GetProperty("batches").EnumerateArray().Single();
            Assert.True(batch.GetProperty("isAcceptingApplications").GetBoolean());
        }
        using (var form = await publicClient.GetAsync(registration))
        {
            Assert.Equal("/Registration/Register", form.RequestMessage!.RequestUri!.AbsolutePath);
            Assert.Contains(code, await form.Content.ReadAsStringAsync());
        }

        await staff.PostFormAsync(Details(id), $"/BatchesManage/SetRegistrationDuringStudy/{id}", Fields("open", "false"));
        var closed = await ReadBatchAsync(id);
        Assert.Equal(BatchStatuses.InProgress, closed.Status);
        Assert.False(closed.IsAcceptingApplications);
        Assert.DoesNotContain(code, await publicClient.GetStringAsync(catalog));
        Assert.DoesNotContain(code, await publicClient.GetStringAsync(api));
        Assert.False(await PortalOffersAsync(student.StudentId, courseId, id));
        using var blocked = await publicClient.GetAsync(registration);
        Assert.Equal($"/PublicCourses/Details/{courseId}", blocked.RequestMessage!.RequestUri!.AbsolutePath);
    }

    [Fact]
    public async Task Broad_management_and_out_of_scope_grants_cannot_use_either_reopen_action()
    {
        var (courseId, completed, _) = await MakeBatchAsync(BatchStatuses.Completed);
        var (runningCourse, running, _) = await MakeBatchAsync(BatchStatuses.InProgress);
        var manager = await StaffAsync(AdminPermissions.ManageBatches, null);
        var completedPage = await manager.GetStringAsync(Details(completed));
        Assert.DoesNotContain("ReopenCompleted", completedPage);
        Assert.DoesNotContain("SetRegistrationDuringStudy", await manager.GetStringAsync(Details(running)));
        Assert.True(AppClient.IsDenied(await manager.PostFormAsync(Details(running),
            $"/BatchesManage/ReopenCompleted/{completed}", Fields("reason", "تصحيح"))));
        Assert.True(AppClient.IsDenied(await manager.PostFormAsync(Details(running),
            $"/BatchesManage/SetRegistrationDuringStudy/{running}", Fields("open", "true"))));
        await manager.PostFormAsync(Details(running), $"/BatchesManage/ChangeStatus/{completed}",
            Fields("status", BatchStatuses.InProgress));
        Assert.Equal(BatchStatuses.Completed, (await ReadBatchAsync(completed)).Status);

        var (_, theirClosed, _) = await MakeBatchAsync(BatchStatuses.Completed, runningCourse);
        var reopenOutside = await StaffAsync(AdminPermissions.ReopenBatch, runningCourse);
        Assert.True(AppClient.IsDenied(await reopenOutside.PostFormAsync(Details(theirClosed),
            $"/BatchesManage/ReopenCompleted/{completed}", Fields("reason", "تصحيح"))));
        var (_, theirRunning, _) = await MakeBatchAsync(BatchStatuses.InProgress, courseId);
        var toggleOutside = await StaffAsync(AdminPermissions.ManageBatchRegistrationDuringStudy, courseId);
        Assert.True(AppClient.IsDenied(await toggleOutside.PostFormAsync(Details(theirRunning),
            $"/BatchesManage/SetRegistrationDuringStudy/{running}", Fields("open", "true"))));
        Assert.False((await ReadBatchAsync(running)).IsAcceptingApplications);
    }

    [Fact]
    public async Task Closing_an_open_running_batch_resets_window_and_it_can_only_be_opened_again_separately()
    {
        var (_, id, _) = await MakeBatchAsync(BatchStatuses.InProgress);
        var admin = AppClient.Create(Factory);
        await admin.LoginAsync("admin", TestAppFactory.AdminPassword);
        var details = Details(id);
        using (var invalid = await admin.PostWithoutTokenAsync($"/BatchesManage/SetRegistrationDuringStudy/{id}", Fields("open", "true")))
            Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        await admin.PostFormAsync(details, $"/BatchesManage/SetRegistrationDuringStudy/{id}", Fields("open", "true"));
        await admin.PostFormAsync(details, $"/BatchesManage/ChangeStatus/{id}", Fields("status", BatchStatuses.Completed));
        var closed = await ReadBatchAsync(id);
        Assert.Equal(BatchStatuses.Completed, closed.Status);
        Assert.False(closed.RegistrationOpenDuringStudy);
        await admin.PostFormAsync(details, $"/BatchesManage/SetRegistrationDuringStudy/{id}", Fields("open", "true"));
        Assert.False((await ReadBatchAsync(id)).IsAcceptingApplications);
        await admin.PostFormAsync(details, $"/BatchesManage/ReopenCompleted/{id}", Fields("reason", "تصحيح"));
        Assert.False((await ReadBatchAsync(id)).IsAcceptingApplications);
        await admin.PostFormAsync(details, $"/BatchesManage/SetRegistrationDuringStudy/{id}", Fields("open", "true"));
        var afterBoth = await ReadBatchAsync(id);
        Assert.Equal(BatchStatuses.InProgress, afterBoth.Status);
        Assert.True(afterBoth.IsAcceptingApplications);
    }

    [Fact]
    public async Task Existing_database_is_upgraded_with_all_registration_overrides_closed()
    {
        await using var older = new TestAppFactory();
        _ = older.Services;
        await older.ExecuteRawAsync("ALTER TABLE `CourseBatches` DROP COLUMN `RegistrationOpenDuringStudy`;");
        await older.ExecuteRawAsync("DELETE FROM `__EFMigrationsHistory` WHERE `MigrationId` = '20261223010500_AddBatchRegistrationOverride';");
        await using var upgraded = new TestAppFactory(older.DatabaseName);
        _ = upgraded.Services;
        Assert.True(await upgraded.ColumnExistsAsync("CourseBatches", "RegistrationOpenDuringStudy"));
        Assert.Equal(0, await upgraded.WithDbAsync(db => db.CourseBatches.CountAsync(b => b.RegistrationOpenDuringStudy)));
    }

    private async Task<AppClient> StaffAsync(string permission, int? courseId)
    {
        var (_, name) = await Factory.CreateStaffUserAsync("batch-gate", [permission], courseId);
        var client = AppClient.Create(Factory);
        await client.LoginAsync(name, TestAppFactory.AdminPassword);
        return client;
    }

    private async Task<(int CourseId, int BatchId, string Code)> MakeBatchAsync(string state, int? existingCourseId = null)
    {
        var courseId = existingCourseId ?? await Factory.CreateCourseAsync($"دورة تحقق {Guid.NewGuid():N}"[..25]);
        return await Factory.WithDbAsync(async db =>
        {
            var batch = new CourseBatch
            {
                CourseId = courseId, BatchCode = $"REOPEN-{Guid.NewGuid():N}"[..20], Status = state,
                Capacity = 12, StartDate = DateTime.Today, EndDate = DateTime.Today.AddDays(7),
                CompletedAt = state == BatchStatuses.Completed ? DateTime.Now : null,
                CompletedBy = state == BatchStatuses.Completed ? "اختبار" : null
            };
            db.CourseBatches.Add(batch);
            await db.SaveChangesAsync();
            return (courseId, batch.BatchId, batch.BatchCode);
        });
    }

    private async Task<bool> PortalOffersAsync(int studentId, int courseId, int batchId)
    {
        using var scope = Factory.Services.CreateScope();
        var service = scope.ServiceProvider.GetRequiredService<StudentPortalRegistrationService>();
        var form = await service.BuildFormAsync(studentId, courseId);
        return form?.Batches.Any(batch => batch.BatchId == batchId) == true;
    }

    private Task<CourseBatch> ReadBatchAsync(int id) => Factory.WithDbAsync(db =>
        db.CourseBatches.AsNoTracking().SingleAsync(b => b.BatchId == id));

    private static string Details(int id) => $"/BatchesManage/Details/{id}";
    private static Dictionary<string, string> Fields(string key, string value) => new() { [key] = value };
}
