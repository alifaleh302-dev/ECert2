using System.Net;
using ECert.Data;
using ECert.Models;
using ECert.Services;
using ECert.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace ECert.Tests;

/// <summary>
/// End-to-end coverage for the exemption approval workflow: permissions, the pending reservation,
/// the batch-wide cap (including concurrent approvals), staff tasks and the legacy backfill.
/// </summary>
[Collection(AppCollection.Name)]
public class ExemptionApprovalTests
{
    private readonly AppFixture _fixture;

    public ExemptionApprovalTests(AppFixture fixture) => _fixture = fixture;

    [Fact]
    public async Task Unauthorized_user_cannot_change_cap_and_does_not_receive_cap_values()
    {
        var (_, batchId) = await CreateCourseWithBatchAsync(4321.99m);
        var (_, username) = await _fixture.Factory.CreateStaffUserAsync(
            "viewbatches", new[] { AdminPermissions.ManageBatches });
        var client = await SignInAsync(username);

        var html = WebUtility.HtmlDecode(await client.GetStringAsync($"/BatchesManage/Details/{batchId}"));
        Assert.DoesNotContain("4,321.99", html);
        Assert.DoesNotContain("إدارة الإعفاء", html);

        var token = await client.FetchTokenAsync($"/BatchesManage/Details/{batchId}");
        var response = await client.PostFormWithTokenAsync(token, "/BatchesManage/SetExemptionCap", new[]
        {
            new KeyValuePair<string, string>("id", batchId.ToString()),
            new KeyValuePair<string, string>("exemptionCapAmount", "100")
        });

        Assert.True(AppClient.IsDenied(response));
        var cap = await _fixture.Factory.WithDbAsync(db =>
            db.CourseBatches.Where(b => b.BatchId == batchId).Select(b => b.ExemptionCapAmount).SingleAsync());
        Assert.Equal(4321.99m, cap);
    }

    [Fact]
    public async Task View_exemptions_user_can_read_the_queue_and_cap_but_cannot_request()
    {
        var (courseId, batchId) = await CreateCourseWithBatchAsync(1000m);
        var seed = await SeedInvoiceAsync(courseId, 500m);
        var (_, username) = await _fixture.Factory.CreateStaffUserAsync(
            "viewexempt", new[] { AdminPermissions.ViewExemptions });
        var client = await SignInAsync(username);

        var queue = WebUtility.HtmlDecode(await client.GetStringAsync("/Exemptions"));
        Assert.Contains("الإعفاءات المالية", queue);

        var batchHtml = WebUtility.HtmlDecode(await client.GetStringAsync($"/BatchesManage/Details/{batchId}"));
        Assert.Contains("إدارة الإعفاء", batchHtml);
        Assert.Contains("1,000.00", batchHtml);

        var invoiceHtml = WebUtility.HtmlDecode(await client.GetStringAsync($"/Invoices/Details/{seed.InvoiceId}"));
        Assert.Contains("الإعفاء المالي", invoiceHtml);
        Assert.DoesNotContain("name=\"ExemptionAmount\"", invoiceHtml);

        var token = await client.FetchTokenAsync("/StaffTasks");
        var response = await client.PostFormWithTokenAsync(token, "/Invoices/RequestExemption", new[]
        {
            new KeyValuePair<string, string>("InvoiceId", seed.InvoiceId!.Value.ToString()),
            new KeyValuePair<string, string>("RegistrationId", seed.RegistrationId.ToString()),
            new KeyValuePair<string, string>("ExemptionAmount", "100"),
            new KeyValuePair<string, string>("Reason", "منحة")
        });
        Assert.True(AppClient.IsDenied(response));
        Assert.Equal(0, await _fixture.Factory.WithDbAsync(db =>
            db.ExemptionRequests.CountAsync(r => r.InvoiceId == seed.InvoiceId)));
    }

    [Fact]
    public async Task Requester_only_sees_and_opens_own_exemption_requests()
    {
        var (courseId, _) = await CreateCourseWithBatchAsync(1000m);
        var seedA = await SeedInvoiceAsync(courseId, 500m);
        var seedB = await SeedInvoiceAsync(courseId, 500m);
        var (_, requesterAName) = await _fixture.Factory.CreateStaffUserAsync(
            "ownreqa", new[] { AdminPermissions.RequestExemptions }, courseId);
        var (_, requesterBName) = await _fixture.Factory.CreateStaffUserAsync(
            "ownreqb", new[] { AdminPermissions.RequestExemptions }, courseId);

        var requesterA = await SignInAsync(requesterAName);
        var requesterB = await SignInAsync(requesterBName);
        await RequestExemptionAsync(requesterA, seedA, 100m, "طلب أ");
        await RequestExemptionAsync(requesterB, seedB, 150m, "طلب ب");

        var ids = await _fixture.Factory.WithDbAsync(db => db.ExemptionRequests.AsNoTracking()
            .Where(r => r.InvoiceId == seedA.InvoiceId || r.InvoiceId == seedB.InvoiceId)
            .Select(r => new { r.InvoiceId, r.ExemptionRequestId })
            .ToListAsync());
        var ownId = ids.Single(r => r.InvoiceId == seedA.InvoiceId).ExemptionRequestId;
        var otherId = ids.Single(r => r.InvoiceId == seedB.InvoiceId).ExemptionRequestId;

        var queue = WebUtility.HtmlDecode(await requesterA.GetStringAsync("/Exemptions"));
        Assert.Contains($"/Exemptions/Details/{ownId}", queue);
        Assert.DoesNotContain($"/Exemptions/Details/{otherId}", queue);

        Assert.False(AppClient.IsDenied(await requesterA.GetAsync($"/Exemptions/Details/{ownId}")));
        Assert.True(AppClient.IsDenied(await requesterA.GetAsync($"/Exemptions/Details/{otherId}")));
    }

    [Fact]
    public async Task Authorized_cap_manager_can_set_cap_and_audit_is_written()
    {
        var (_, batchId) = await CreateCourseWithBatchAsync(500m);
        var (_, username) = await _fixture.Factory.CreateStaffUserAsync(
            "capmanager", new[] { AdminPermissions.ManageExemptionControl });
        var client = await SignInAsync(username);

        var token = await client.FetchTokenAsync($"/BatchesManage/Details/{batchId}");
        var response = await client.PostFormWithTokenAsync(token, "/BatchesManage/SetExemptionCap", new[]
        {
            new KeyValuePair<string, string>("id", batchId.ToString()),
            new KeyValuePair<string, string>("exemptionCapAmount", "1500")
        });
        Assert.False(AppClient.IsDenied(response));

        var result = await _fixture.Factory.WithDbAsync(async db => new
        {
            Batch = await db.CourseBatches.AsNoTracking().SingleAsync(b => b.BatchId == batchId),
            Audit = await db.AuditLogs.AsNoTracking()
                .Where(a => a.EntityType == "CourseBatch" && a.EntityId == batchId &&
                            a.Action == "UpdateExemptionCap")
                .OrderByDescending(a => a.AuditLogId).FirstOrDefaultAsync()
        });

        Assert.Equal(1500m, result.Batch.ExemptionCapAmount);
        Assert.Equal("Test capmanager", result.Batch.ExemptionCapUpdatedBy);
        Assert.NotNull(result.Audit);
        Assert.Contains("500", result.Audit!.OldValues);
        Assert.Contains("1,500", result.Audit.NewValues);
    }

    [Fact]
    public async Task Request_creates_pending_and_does_not_change_invoice()
    {
        var (courseId, _) = await CreateCourseWithBatchAsync(1000m);
        var seed = await SeedInvoiceAsync(courseId, 500m);
        var (requesterId, username) = await _fixture.Factory.CreateStaffUserAsync(
            "requester", new[] { AdminPermissions.RequestExemptions }, courseId);
        var client = await SignInAsync(username);

        var response = await RequestExemptionAsync(client, seed, 200m, "منحة");
        Assert.False(AppClient.IsDenied(response));

        var result = await _fixture.Factory.WithDbAsync(async db => new
        {
            Request = await db.ExemptionRequests.AsNoTracking().SingleAsync(r => r.InvoiceId == seed.InvoiceId),
            Invoice = await db.Invoices.AsNoTracking().SingleAsync(i => i.InvoiceId == seed.InvoiceId),
            Registration = await db.Registrations.AsNoTracking().SingleAsync(r => r.RegistrationId == seed.RegistrationId)
        });

        Assert.Equal(ExemptionRequestStatuses.Pending, result.Request.Status);
        Assert.Equal(200m, result.Request.Amount);
        Assert.Equal(requesterId, result.Request.RequestedByUserId);
        Assert.Equal(0m, result.Registration.ExemptionAmount);
        Assert.Equal(0m, result.Invoice.ExemptionAmount);
        Assert.Equal(500m, result.Invoice.TotalAmount);
        Assert.Equal(500m, result.Invoice.RemainingAmount);
    }

    [Fact]
    public async Task Requester_cannot_approve_own_request()
    {
        var (courseId, _) = await CreateCourseWithBatchAsync(1000m);
        var seed = await SeedInvoiceAsync(courseId, 500m);
        var (_, username) = await _fixture.Factory.CreateStaffUserAsync(
            "selfapprover", new[] { AdminPermissions.RequestExemptions, AdminPermissions.ApproveExemptions }, courseId);
        var client = await SignInAsync(username);

        await RequestExemptionAsync(client, seed, 200m, "منحة");
        var requestId = await _fixture.Factory.WithDbAsync(db =>
            db.ExemptionRequests.Where(r => r.InvoiceId == seed.InvoiceId).Select(r => r.ExemptionRequestId).SingleAsync());

        var token = await client.FetchTokenAsync("/StaffTasks");
        var response = await client.PostFormWithTokenAsync(token, "/Exemptions/Approve", new[]
        {
            new KeyValuePair<string, string>("id", requestId.ToString()),
            new KeyValuePair<string, string>("note", "محاولة اعتماد ذاتي")
        });
        Assert.False(AppClient.IsDenied(response));

        var result = await _fixture.Factory.WithDbAsync(async db => new
        {
            Request = await db.ExemptionRequests.AsNoTracking().SingleAsync(r => r.ExemptionRequestId == requestId),
            Invoice = await db.Invoices.AsNoTracking().SingleAsync(i => i.InvoiceId == seed.InvoiceId)
        });
        Assert.Equal(ExemptionRequestStatuses.Pending, result.Request.Status);
        Assert.Equal(0m, result.Invoice.ExemptionAmount);
        Assert.Equal(500m, result.Invoice.TotalAmount);
    }

    [Fact]
    public async Task Approver_can_approve_and_updates_invoice_registration_ledger_and_tasks()
    {
        var (courseId, batchId) = await CreateCourseWithBatchAsync(1000m);
        var seed = await SeedInvoiceAsync(courseId, 500m);
        var (requesterId, requesterName) = await _fixture.Factory.CreateStaffUserAsync(
            "reqapprove", new[] { AdminPermissions.RequestExemptions }, courseId);
        var (approver1Id, approver1) = await _fixture.Factory.CreateStaffUserAsync(
            "approver1", new[] { AdminPermissions.ApproveExemptions }, courseId);
        var (_, approver2) = await _fixture.Factory.CreateStaffUserAsync(
            "approver2", new[] { AdminPermissions.ApproveExemptions }, courseId);

        var requester = await SignInAsync(requesterName);
        await RequestExemptionAsync(requester, seed, 200m, "منحة");
        var requestId = await _fixture.Factory.WithDbAsync(db =>
            db.ExemptionRequests.Where(r => r.InvoiceId == seed.InvoiceId).Select(r => r.ExemptionRequestId).SingleAsync());

        var approver1Client = await SignInAsync(approver1);
        var token = await approver1Client.FetchTokenAsync($"/Exemptions/Details/{requestId}");
        var response = await approver1Client.PostFormWithTokenAsync(token, "/Exemptions/Approve", new[]
        {
            new KeyValuePair<string, string>("id", requestId.ToString()),
            new KeyValuePair<string, string>("note", "مستحق")
        });
        Assert.False(AppClient.IsDenied(response));

        var result = await _fixture.Factory.WithDbAsync(async db => new
        {
            Request = await db.ExemptionRequests.AsNoTracking().SingleAsync(r => r.ExemptionRequestId == requestId),
            Registration = await db.Registrations.AsNoTracking().SingleAsync(r => r.RegistrationId == seed.RegistrationId),
            Invoice = await db.Invoices.AsNoTracking().SingleAsync(i => i.InvoiceId == seed.InvoiceId),
            Ledger = await db.FinancialAuditEntries.AsNoTracking()
                .Where(e => e.ActionType == FinancialActionTypes.Exemption &&
                            e.ReferenceType == "ExemptionRequest" && e.ReferenceId == requestId)
                .SingleAsync(),
            Audit = await db.AuditLogs.AsNoTracking()
                .Where(a => a.EntityType == "ExemptionRequest" && a.EntityId == requestId &&
                            a.Action == "ApproveExemption")
                .SingleAsync(),
            RequesterTasks = await db.StaffTasks.AsNoTracking()
                .Where(t => t.UserId == requesterId && t.EntityType == "ExemptionRequest" && t.EntityId == requestId)
                .ToListAsync(),
            ApproverTasks = await db.StaffTasks.AsNoTracking()
                .Where(t => t.EntityType == "ExemptionRequest" && t.EntityId == requestId)
                .ToListAsync()
        });

        Assert.Equal(ExemptionRequestStatuses.Approved, result.Request.Status);
        Assert.Equal("Test approver1", result.Request.ReviewedBy);
        Assert.NotNull(result.Request.AppliedAt);
        Assert.Equal(200m, result.Registration.ExemptionAmount);
        Assert.Equal("مستحق", result.Request.DecisionNote);
        Assert.Equal(200m, result.Invoice.ExemptionAmount);
        Assert.Equal(300m, result.Invoice.TotalAmount);
        Assert.Equal(300m, result.Invoice.RemainingAmount);
        Assert.Equal(200m, result.Ledger.Amount);
        Assert.NotNull(result.Audit);
        Assert.Single(result.RequesterTasks);
        Assert.Equal(StaffTaskTypes.ExemptionDecision, result.RequesterTasks[0].Type);
        Assert.Equal(StaffTaskStatuses.Unread, result.RequesterTasks[0].Status);
        var requestTasks = result.ApproverTasks.Where(t => t.Type == StaffTaskTypes.ExemptionRequest).ToList();
        Assert.Contains(requestTasks, t => t.UserId == approver1Id && t.Status == StaffTaskStatuses.Actioned);
        Assert.All(requestTasks.Where(t => t.UserId != approver1Id),
            t => Assert.Equal(StaffTaskStatuses.Resolved, t.Status));

        var usage = await GetUsageAsync(batchId);
        Assert.Equal(200m, usage.Used);
        Assert.Equal(0m, usage.Reserved);
        Assert.Equal(800m, usage.Available);
    }

    [Fact]
    public async Task Reject_releases_reservation_and_notifies_requester()
    {
        var (courseId, batchId) = await CreateCourseWithBatchAsync(1000m);
        var seed = await SeedInvoiceAsync(courseId, 500m);
        var (requesterId, requesterName) = await _fixture.Factory.CreateStaffUserAsync(
            "reqreject", new[] { AdminPermissions.RequestExemptions }, courseId);
        var (_, approver) = await _fixture.Factory.CreateStaffUserAsync(
            "rejecter", new[] { AdminPermissions.ApproveExemptions }, courseId);

        var requester = await SignInAsync(requesterName);
        await RequestExemptionAsync(requester, seed, 200m, "منحة");
        var requestId = await _fixture.Factory.WithDbAsync(db =>
            db.ExemptionRequests.Where(r => r.InvoiceId == seed.InvoiceId).Select(r => r.ExemptionRequestId).SingleAsync());
        Assert.Equal(200m, (await GetUsageAsync(batchId)).Reserved);

        var approverClient = await SignInAsync(approver);
        var token = await approverClient.FetchTokenAsync($"/Exemptions/Details/{requestId}");
        var response = await approverClient.PostFormWithTokenAsync(token, "/Exemptions/Reject", new[]
        {
            new KeyValuePair<string, string>("id", requestId.ToString()),
            new KeyValuePair<string, string>("note", "لا يستوفي الشروط")
        });
        Assert.False(AppClient.IsDenied(response));

        var result = await _fixture.Factory.WithDbAsync(async db => new
        {
            Request = await db.ExemptionRequests.AsNoTracking().SingleAsync(r => r.ExemptionRequestId == requestId),
            Invoice = await db.Invoices.AsNoTracking().SingleAsync(i => i.InvoiceId == seed.InvoiceId),
            RequesterTasks = await db.StaffTasks.AsNoTracking()
                .Where(t => t.UserId == requesterId && t.EntityType == "ExemptionRequest" && t.EntityId == requestId)
                .ToListAsync()
        });

        Assert.Equal(ExemptionRequestStatuses.Rejected, result.Request.Status);
        Assert.Equal(0m, result.Invoice.ExemptionAmount);
        Assert.Equal(500m, result.Invoice.TotalAmount);
        Assert.Single(result.RequesterTasks);
        Assert.Equal(StaffTaskTypes.ExemptionDecision, result.RequesterTasks[0].Type);
        Assert.Contains("رفض", result.RequesterTasks[0].Title);

        var usage = await GetUsageAsync(batchId);
        Assert.Equal(0m, usage.Used);
        Assert.Equal(0m, usage.Reserved);
        Assert.Equal(1000m, usage.Available);
    }

    [Fact]
    public async Task Cancel_releases_reservation_and_only_requester_can_cancel()
    {
        var (courseId, batchId) = await CreateCourseWithBatchAsync(1000m);
        var seed = await SeedInvoiceAsync(courseId, 500m);
        var (_, requester1) = await _fixture.Factory.CreateStaffUserAsync(
            "cancelowner", new[] { AdminPermissions.RequestExemptions }, courseId);
        var (_, requester2) = await _fixture.Factory.CreateStaffUserAsync(
            "cancelother", new[] { AdminPermissions.RequestExemptions }, courseId);
        var (_, approver) = await _fixture.Factory.CreateStaffUserAsync(
            "cancelapprover", new[] { AdminPermissions.ApproveExemptions }, courseId);

        var owner = await SignInAsync(requester1);
        await RequestExemptionAsync(owner, seed, 200m, "منحة");
        var requestId = await _fixture.Factory.WithDbAsync(db =>
            db.ExemptionRequests.Where(r => r.InvoiceId == seed.InvoiceId).Select(r => r.ExemptionRequestId).SingleAsync());

        var other = await SignInAsync(requester2);
        var otherToken = await other.FetchTokenAsync("/StaffTasks");
        var otherResponse = await other.PostFormWithTokenAsync(otherToken, "/Exemptions/Cancel", new[]
        {
            new KeyValuePair<string, string>("id", requestId.ToString())
        });
        Assert.True(AppClient.IsDenied(otherResponse));
        Assert.Equal(ExemptionRequestStatuses.Pending, await _fixture.Factory.WithDbAsync(db =>
            db.ExemptionRequests.Where(r => r.ExemptionRequestId == requestId).Select(r => r.Status).SingleAsync()));

        var approverClient = await SignInAsync(approver);
        var approverToken = await approverClient.FetchTokenAsync("/StaffTasks");
        var approverResponse = await approverClient.PostFormWithTokenAsync(approverToken, "/Exemptions/Cancel", new[]
        {
            new KeyValuePair<string, string>("id", requestId.ToString())
        });
        Assert.True(AppClient.IsDenied(approverResponse));

        var ownerToken = await owner.FetchTokenAsync($"/Exemptions/Details/{requestId}");
        var ownerResponse = await owner.PostFormWithTokenAsync(ownerToken, "/Exemptions/Cancel", new[]
        {
            new KeyValuePair<string, string>("id", requestId.ToString())
        });
        Assert.False(AppClient.IsDenied(ownerResponse));

        var status = await _fixture.Factory.WithDbAsync(db =>
            db.ExemptionRequests.Where(r => r.ExemptionRequestId == requestId).Select(r => r.Status).SingleAsync());
        Assert.Equal(ExemptionRequestStatuses.Cancelled, status);
        var usage = await GetUsageAsync(batchId);
        Assert.Equal(0m, usage.Reserved);
        Assert.Equal(1000m, usage.Available);
    }

    [Fact]
    public async Task Cap_enforcement_blocks_over_cap_requests()
    {
        var (courseId, batchId) = await CreateCourseWithBatchAsync(150m);
        var first = await SeedInvoiceAsync(courseId, 500m);
        var second = await SeedInvoiceAsync(courseId, 500m);
        var (_, username) = await _fixture.Factory.CreateStaffUserAsync(
            "capenforce", new[] { AdminPermissions.RequestExemptions }, courseId);
        var client = await SignInAsync(username);

        var firstResponse = await RequestExemptionAsync(client, first, 100m, "منحة");
        Assert.False(AppClient.IsDenied(firstResponse));

        var secondResponse = await RequestExemptionAsync(client, second, 100m, "منحة");
        Assert.False(AppClient.IsDenied(secondResponse));

        var requests = await _fixture.Factory.WithDbAsync(db =>
            db.ExemptionRequests.AsNoTracking()
                .Where(r => r.InvoiceId == first.InvoiceId || r.InvoiceId == second.InvoiceId)
                .ToListAsync());
        Assert.Single(requests);
        Assert.Equal(first.InvoiceId, requests[0].InvoiceId);

        var usage = await GetUsageAsync(batchId);
        Assert.Equal(100m, usage.Reserved);
        Assert.Equal(50m, usage.Available);
    }

    [Fact]
    public async Task Null_or_zero_cap_blocks_requests()
    {
        var (courseId, batchId) = await CreateCourseWithBatchAsync(null);
        var seed = await SeedInvoiceAsync(courseId, 500m);
        var (_, username) = await _fixture.Factory.CreateStaffUserAsync(
            "nocap", new[] { AdminPermissions.RequestExemptions }, courseId);
        var client = await SignInAsync(username);

        await RequestExemptionAsync(client, seed, 100m, "منحة");
        Assert.Equal(0, await _fixture.Factory.WithDbAsync(db =>
            db.ExemptionRequests.CountAsync(r => r.InvoiceId == seed.InvoiceId)));

        await _fixture.Factory.WithDbAsync(async db =>
        {
            var batch = await db.CourseBatches.SingleAsync(b => b.BatchId == batchId);
            batch.ExemptionCapAmount = 0m;
            await db.SaveChangesAsync();
            return true;
        });

        await RequestExemptionAsync(client, seed, 100m, "منحة");
        Assert.Equal(0, await _fixture.Factory.WithDbAsync(db =>
            db.ExemptionRequests.CountAsync(r => r.InvoiceId == seed.InvoiceId)));
    }

    [Fact]
    public async Task Lowering_cap_below_used_plus_reserved_requires_superadmin_confirmation()
    {
        var (courseId, batchId) = await CreateCourseWithBatchAsync(1000m);
        var seed = await SeedInvoiceAsync(courseId, 500m);
        var (_, requesterName) = await _fixture.Factory.CreateStaffUserAsync(
            "lowcapreq", new[] { AdminPermissions.RequestExemptions }, courseId);
        var (_, capManager) = await _fixture.Factory.CreateStaffUserAsync(
            "lowcapmanager", new[] { AdminPermissions.ManageExemptionControl }, courseId);

        var requester = await SignInAsync(requesterName);
        await RequestExemptionAsync(requester, seed, 400m, "منحة");

        var manager = await SignInAsync(capManager);
        var managerToken = await manager.FetchTokenAsync($"/BatchesManage/Details/{batchId}");
        await manager.PostFormWithTokenAsync(managerToken, "/BatchesManage/SetExemptionCap", new[]
        {
            new KeyValuePair<string, string>("id", batchId.ToString()),
            new KeyValuePair<string, string>("exemptionCapAmount", "300")
        });
        Assert.Equal(1000m, await GetCapAsync(batchId));

        await manager.PostFormWithTokenAsync(managerToken, "/BatchesManage/SetExemptionCap", new[]
        {
            new KeyValuePair<string, string>("id", batchId.ToString()),
            new KeyValuePair<string, string>("exemptionCapAmount", "300"),
            new KeyValuePair<string, string>("confirmBelowUsage", "true")
        });
        Assert.Equal(1000m, await GetCapAsync(batchId));

        var admin = await SignInAdminAsync();
        var adminToken = await admin.FetchTokenAsync($"/BatchesManage/Details/{batchId}");
        await admin.PostFormWithTokenAsync(adminToken, "/BatchesManage/SetExemptionCap", new[]
        {
            new KeyValuePair<string, string>("id", batchId.ToString()),
            new KeyValuePair<string, string>("exemptionCapAmount", "300"),
            new KeyValuePair<string, string>("confirmBelowUsage", "true")
        });
        Assert.Equal(300m, await GetCapAsync(batchId));
    }

    [Fact]
    public async Task Concurrent_approvals_cannot_exceed_cap()
    {
        var (courseId, batchId) = await CreateCourseWithBatchAsync(1200m);
        var first = await SeedInvoiceAsync(courseId, 1000m);
        var second = await SeedInvoiceAsync(courseId, 1000m);
        var (_, requesterName) = await _fixture.Factory.CreateStaffUserAsync(
            "concurrentreq", new[] { AdminPermissions.RequestExemptions }, courseId);
        var (_, approver1) = await _fixture.Factory.CreateStaffUserAsync(
            "concurrenta1", new[] { AdminPermissions.ApproveExemptions }, courseId);
        var (_, approver2) = await _fixture.Factory.CreateStaffUserAsync(
            "concurrenta2", new[] { AdminPermissions.ApproveExemptions }, courseId);

        var requester = await SignInAsync(requesterName);
        await RequestExemptionAsync(requester, first, 600m, "منحة أولى");
        await RequestExemptionAsync(requester, second, 600m, "منحة ثانية");

        var requestIds = await _fixture.Factory.WithDbAsync(db =>
            db.ExemptionRequests.AsNoTracking()
                .Where(r => r.InvoiceId == first.InvoiceId || r.InvoiceId == second.InvoiceId)
                .OrderBy(r => r.ExemptionRequestId)
                .Select(r => r.ExemptionRequestId)
                .ToListAsync());
        Assert.Equal(2, requestIds.Count);

        var admin = await SignInAdminAsync();
        var adminToken = await admin.FetchTokenAsync($"/BatchesManage/Details/{batchId}");
        await admin.PostFormWithTokenAsync(adminToken, "/BatchesManage/SetExemptionCap", new[]
        {
            new KeyValuePair<string, string>("id", batchId.ToString()),
            new KeyValuePair<string, string>("exemptionCapAmount", "600"),
            new KeyValuePair<string, string>("confirmBelowUsage", "true")
        });
        Assert.Equal(600m, await GetCapAsync(batchId));

        var client1 = await SignInAsync(approver1);
        var client2 = await SignInAsync(approver2);
        var token1 = await client1.FetchTokenAsync($"/Exemptions/Details/{requestIds[0]}");
        var token2 = await client2.FetchTokenAsync($"/Exemptions/Details/{requestIds[1]}");

        var responses = await Task.WhenAll(
            client1.PostFormWithTokenAsync(token1, "/Exemptions/Approve", new[]
            {
                new KeyValuePair<string, string>("id", requestIds[0].ToString())
            }),
            client2.PostFormWithTokenAsync(token2, "/Exemptions/Approve", new[]
            {
                new KeyValuePair<string, string>("id", requestIds[1].ToString())
            }));

        Assert.All(responses, response => Assert.False(AppClient.IsDenied(response)));

        var result = await _fixture.Factory.WithDbAsync(db => db.ExemptionRequests.AsNoTracking()
            .Where(r => r.InvoiceId == first.InvoiceId || r.InvoiceId == second.InvoiceId)
            .GroupBy(r => r.Status)
            .Select(g => new { Status = g.Key, Count = g.Count(), Total = g.Sum(r => r.Amount) })
            .ToListAsync());

        var approved = result.SingleOrDefault(r => r.Status == ExemptionRequestStatuses.Approved);
        Assert.NotNull(approved);
        Assert.Equal(1, approved!.Count);
        Assert.Equal(600m, approved.Total);
        Assert.Equal(1, result.Single(r => r.Status == ExemptionRequestStatuses.Pending).Count);
        Assert.True(result.Where(r => r.Status == ExemptionRequestStatuses.Approved).Sum(r => r.Total) <= 600m);
    }

    [Fact]
    public async Task Staff_task_is_created_for_eligible_approvers_only_deduped_and_resolved()
    {
        var (courseId, _) = await CreateCourseWithBatchAsync(1000m);
        var otherCourseId = await _fixture.Factory.CreateCourseAsync(UniqueName("دورة أخرى"));
        var seed = await SeedInvoiceAsync(courseId, 500m);
        var (requesterId, requesterName) = await _fixture.Factory.CreateStaffUserAsync(
            "taskrequester", new[] { AdminPermissions.RequestExemptions }, courseId);
        var (approverA1Id, approverA1) = await _fixture.Factory.CreateStaffUserAsync(
            "taskapprover1", new[] { AdminPermissions.ApproveExemptions }, courseId);
        var (approverA2Id, approverA2) = await _fixture.Factory.CreateStaffUserAsync(
            "taskapprover2", new[] { AdminPermissions.ApproveExemptions }, courseId);
        var (approverBId, _) = await _fixture.Factory.CreateStaffUserAsync(
            "taskapprover3", new[] { AdminPermissions.ApproveExemptions }, otherCourseId);

        var requester = await SignInAsync(requesterName);
        await RequestExemptionAsync(requester, seed, 200m, "منحة");
        var requestId = await _fixture.Factory.WithDbAsync(db =>
            db.ExemptionRequests.Where(r => r.InvoiceId == seed.InvoiceId).Select(r => r.ExemptionRequestId).SingleAsync());

        var before = await TaskCountsAsync(requestId);
        Assert.Equal(1, before.GetValueOrDefault(approverA1Id));
        Assert.Equal(1, before.GetValueOrDefault(approverA2Id));
        Assert.Equal(0, before.GetValueOrDefault(approverBId));
        Assert.Equal(0, before.GetValueOrDefault(requesterId));

        // Calling the fan-out again must not create a second row for the same recipient.
        using (var scope = _fixture.Factory.Services.CreateScope())
        {
            var staff = scope.ServiceProvider.GetRequiredService<StaffTaskService>();
            var request = await _fixture.Factory.WithDbAsync(db =>
                db.ExemptionRequests.AsNoTracking().SingleAsync(r => r.ExemptionRequestId == requestId));
            var outcome = await staff.NotifyExemptionRequestAsync(request, courseId,
                "طالب", "دورة", "B-TEST", requesterId);
            Assert.True(outcome.RecipientCount >= 2);
            Assert.False(outcome.SuperAdminFallback);
        }

        Assert.Equal(1, (await TaskCountsAsync(requestId)).GetValueOrDefault(approverA1Id));

        var approverClient = await SignInAsync(approverA1);
        var token = await approverClient.FetchTokenAsync($"/Exemptions/Details/{requestId}");
        await approverClient.PostFormWithTokenAsync(token, "/Exemptions/Approve", new[]
        {
            new KeyValuePair<string, string>("id", requestId.ToString())
        });

        var tasks = await _fixture.Factory.WithDbAsync(db =>
            db.StaffTasks.AsNoTracking()
                .Where(t => t.EntityType == "ExemptionRequest" && t.EntityId == requestId)
                .ToListAsync());
        var requestTasks = tasks.Where(t => t.Type == StaffTaskTypes.ExemptionRequest).ToList();
        Assert.Contains(requestTasks, t => t.UserId == approverA1Id && t.Status == StaffTaskStatuses.Actioned);
        Assert.All(requestTasks.Where(t => t.UserId != approverA1Id),
            t => Assert.Equal(StaffTaskStatuses.Resolved, t.Status));
        Assert.Single(tasks, t => t.UserId == requesterId && t.Type == StaffTaskTypes.ExemptionDecision);
        Assert.DoesNotContain(tasks, t => t.UserId == approverBId);
        Assert.DoesNotContain(tasks, t => t.UserId == requesterId && t.Type == StaffTaskTypes.ExemptionRequest);
    }

    [Fact]
    public async Task Course_scope_hides_requests_and_blocks_decisions()
    {
        var (courseId, _) = await CreateCourseWithBatchAsync(1000m);
        var otherCourseId = await _fixture.Factory.CreateCourseAsync(UniqueName("دورة نطاق"));
        var seed = await SeedInvoiceAsync(courseId, 500m);
        var (_, requesterName) = await _fixture.Factory.CreateStaffUserAsync(
            "scoperequester", new[] { AdminPermissions.RequestExemptions }, courseId);
        var (_, outsider) = await _fixture.Factory.CreateStaffUserAsync(
            "scopeapprover", new[] { AdminPermissions.ApproveExemptions }, otherCourseId);

        var requester = await SignInAsync(requesterName);
        await RequestExemptionAsync(requester, seed, 200m, "منحة");
        var requestId = await _fixture.Factory.WithDbAsync(db =>
            db.ExemptionRequests.Where(r => r.InvoiceId == seed.InvoiceId).Select(r => r.ExemptionRequestId).SingleAsync());

        var outsiderClient = await SignInAsync(outsider);
        var details = await outsiderClient.GetAsync($"/Exemptions/Details/{requestId}");
        Assert.True(AppClient.IsDenied(details));

        var queue = WebUtility.HtmlDecode(await outsiderClient.GetStringAsync("/Exemptions"));
        Assert.DoesNotContain($"/Exemptions/Details/{requestId}", queue);

        var token = await outsiderClient.FetchTokenAsync("/StaffTasks");
        var response = await outsiderClient.PostFormWithTokenAsync(token, "/Exemptions/Approve", new[]
        {
            new KeyValuePair<string, string>("id", requestId.ToString())
        });
        Assert.True(AppClient.IsDenied(response));
        Assert.Equal(ExemptionRequestStatuses.Pending, await _fixture.Factory.WithDbAsync(db =>
            db.ExemptionRequests.Where(r => r.ExemptionRequestId == requestId).Select(r => r.Status).SingleAsync()));
    }

    [Fact]
    public async Task Legacy_exemption_is_backfilled_once_and_counts_toward_cap()
    {
        var (courseId, batchId) = await CreateCourseWithBatchAsync(1000m);
        var seed = await SeedInvoiceAsync(courseId, 500m);
        await _fixture.Factory.WithDbAsync(async db =>
        {
            var registration = await db.Registrations.SingleAsync(r => r.RegistrationId == seed.RegistrationId);
            registration.ExemptionAmount = 100m;
            registration.ExemptionReason = "إعفاء قديم";
            registration.ExemptionAppliedBy = "legacy-admin";
            registration.ExemptionAppliedAt = DateTime.Now.AddDays(-10);
            await db.SaveChangesAsync();
            return true;
        });

        using (var scope = _fixture.Factory.Services.CreateScope())
        {
            var migration = scope.ServiceProvider.GetRequiredService<ExemptionApprovalSchemaMigrationService>();
            await migration.EnsureAsync();
            await migration.EnsureAsync();
        }

        var legacy = await _fixture.Factory.WithDbAsync(db => db.ExemptionRequests.AsNoTracking()
            .Where(r => r.RegistrationId == seed.RegistrationId && r.LegacySource == "Legacy")
            .ToListAsync());
        Assert.Single(legacy);
        Assert.Equal(ExemptionRequestStatuses.Approved, legacy[0].Status);
        Assert.Equal(100m, legacy[0].Amount);
        Assert.Equal(seed.InvoiceId, legacy[0].InvoiceId);

        var usage = await GetUsageAsync(batchId);
        Assert.Equal(100m, usage.Used);
        Assert.Equal(0m, usage.Reserved);
        Assert.Equal(900m, usage.Available);
    }

    [Fact]
    public async Task Restart_backfill_does_not_duplicate_a_workflow_approved_exemption()
    {
        var (courseId, batchId) = await CreateCourseWithBatchAsync(1000m);
        var seed = await SeedInvoiceAsync(courseId, 500m);
        var (_, requesterName) = await _fixture.Factory.CreateStaffUserAsync(
            "reqrestart", new[] { AdminPermissions.RequestExemptions }, courseId);
        var (_, approverName) = await _fixture.Factory.CreateStaffUserAsync(
            "apprestart", new[] { AdminPermissions.ApproveExemptions }, courseId);

        var requester = await SignInAsync(requesterName);
        await RequestExemptionAsync(requester, seed, 200m, "منحة");
        var requestId = await _fixture.Factory.WithDbAsync(db =>
            db.ExemptionRequests.Where(r => r.InvoiceId == seed.InvoiceId)
                .Select(r => r.ExemptionRequestId).SingleAsync());

        var approver = await SignInAsync(approverName);
        var token = await approver.FetchTokenAsync($"/Exemptions/Details/{requestId}");
        var response = await approver.PostFormWithTokenAsync(token, "/Exemptions/Approve", new[]
        {
            new KeyValuePair<string, string>("id", requestId.ToString())
        });
        Assert.False(AppClient.IsDenied(response));

        using (var scope = _fixture.Factory.Services.CreateScope())
        {
            var migration = scope.ServiceProvider.GetRequiredService<ExemptionApprovalSchemaMigrationService>();
            await migration.EnsureAsync();
            await migration.EnsureAsync();
        }

        var requests = await _fixture.Factory.WithDbAsync(db => db.ExemptionRequests.AsNoTracking()
            .Where(r => r.RegistrationId == seed.RegistrationId)
            .ToListAsync());
        Assert.Single(requests);
        Assert.Null(requests[0].LegacySource);
        Assert.Equal(ExemptionRequestStatuses.Approved, requests[0].Status);

        var usage = await GetUsageAsync(batchId);
        Assert.Equal(200m, usage.Used);
        Assert.Equal(800m, usage.Available);
    }

    private async Task<(int CourseId, int BatchId)> CreateCourseWithBatchAsync(decimal? cap)
    {
        var courseId = await _fixture.Factory.CreateCourseAsync(UniqueName("دورة إعفاء"));
        var batchId = await _fixture.Factory.WithDbAsync(async db =>
        {
            var batch = await TestAppFactory.EnsureBatchAsync(db, courseId, status: BatchStatuses.Open);
            batch.ExemptionCapAmount = cap;
            batch.ExemptionCapUpdatedBy = cap.HasValue ? "test" : null;
            batch.ExemptionCapUpdatedAt = cap.HasValue ? DateTime.Now : null;
            await db.SaveChangesAsync();
            return batch.BatchId;
        });
        return (courseId, batchId);
    }

    private async Task<PortalSeed> SeedInvoiceAsync(int courseId, decimal total)
    {
        var phone = $"+9677{Random.Shared.Next(10000000, 99999999)}";
        return await _fixture.Factory.SeedPortalStudentAsync(
            phone, courseId: courseId, invoiceTotal: total, invoicePaid: 0m,
            status: EnrollmentStatuses.Accepted);
    }

    private async Task<AppClient> SignInAsync(string username)
    {
        var client = AppClient.Create(_fixture.Factory);
        var landing = await client.LoginAsync(username, TestAppFactory.AdminPassword);
        Assert.DoesNotContain("/Auth/Login", landing);
        return client;
    }

    private async Task<AppClient> SignInAdminAsync()
    {
        var client = AppClient.Create(_fixture.Factory);
        var landing = await client.LoginAsync("admin", TestAppFactory.AdminPassword);
        Assert.Equal("/Dashboard", landing);
        return client;
    }

    private async Task<HttpResponseMessage> RequestExemptionAsync(
        AppClient client, PortalSeed seed, decimal amount, string reason)
    {
        var token = await client.FetchTokenAsync($"/Invoices/Details/{seed.InvoiceId}");
        return await client.PostFormWithTokenAsync(token, "/Invoices/RequestExemption", new[]
        {
            new KeyValuePair<string, string>("InvoiceId", seed.InvoiceId!.Value.ToString()),
            new KeyValuePair<string, string>("RegistrationId", seed.RegistrationId.ToString()),
            new KeyValuePair<string, string>("ExemptionAmount", amount.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture)),
            new KeyValuePair<string, string>("Reason", reason)
        });
    }

    private async Task<ExemptionCapUsage> GetUsageAsync(int batchId)
    {
        using var scope = _fixture.Factory.Services.CreateScope();
        var service = scope.ServiceProvider.GetRequiredService<ExemptionService>();
        return await service.GetUsageAsync(batchId);
    }

    private Task<decimal?> GetCapAsync(int batchId) =>
        _fixture.Factory.WithDbAsync(db => db.CourseBatches
            .Where(b => b.BatchId == batchId).Select(b => b.ExemptionCapAmount).SingleAsync());

    private Task<Dictionary<int, int>> TaskCountsAsync(int requestId) =>
        _fixture.Factory.WithDbAsync(db => db.StaffTasks.AsNoTracking()
            .Where(t => t.EntityType == "ExemptionRequest" && t.EntityId == requestId)
            .GroupBy(t => t.UserId)
            .Select(g => new { UserId = g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.UserId, x => x.Count));

    private static string UniqueName(string prefix) =>
        $"{prefix} {Guid.NewGuid():N}"[..Math.Min(prefix.Length + 9, 30)];
}
