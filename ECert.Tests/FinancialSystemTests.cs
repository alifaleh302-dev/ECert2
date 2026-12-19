using System.Net;
using System.Reflection;
using ECert.Data;
using ECert.Models;
using ECert.Services;
using ECert.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace ECert.Tests;

/// <summary>
/// End-to-end tests for the financial v2 system: collections land in the collector's own custody
/// (separate from the main fund), a refund reduces the invoice balance and debits that custody, and
/// a custody handover only moves money to the main fund once a SuperAdmin approves it. Driven
/// through the real HTTP surface, exactly as an employee and an approver would use it.
/// </summary>
[Collection(AppCollection.Name)]
public class FinancialSystemTests
{
    private readonly AppFixture _fixture;

    public FinancialSystemTests(AppFixture fixture) => _fixture = fixture;

    [Fact]
    public async Task A_collection_lands_in_the_collectors_custody()
    {
        var invoiceId = await _fixture.Factory.CreateInvoiceAsync();
        var admin = await SignInAdminAsync();
        var adminId = await _fixture.Factory.AdminUserIdAsync();
        var custodyBefore = await _fixture.Factory.CustodyBalanceAsync(adminId);
        var collectionsBefore = await _fixture.Factory.CustodyEntryCountAsync(adminId, CustodyEntryTypes.Collection);

        var response = await admin.PostFormAsync($"/Payments/Add?invoiceId={invoiceId}", "/Payments/Add", new[]
        {
            new KeyValuePair<string, string>("InvoiceId", invoiceId.ToString()),
            new KeyValuePair<string, string>("Amount", "300"),
            new KeyValuePair<string, string>("PaymentMethod", "Cash")
        });
        response.EnsureSuccessStatusCode();

        Assert.Equal(300m, await _fixture.Factory.CustodyBalanceAsync(adminId) - custodyBefore);
        Assert.Equal(collectionsBefore + 1, await _fixture.Factory.CustodyEntryCountAsync(adminId, CustodyEntryTypes.Collection));
        Assert.True(await _fixture.Factory.FinancialAuditCountAsync(FinancialActionTypes.Collection) >= 1);
    }

    [Fact]
    public async Task The_receipt_page_renders_a_verification_qr_and_whatsapp_link()
    {
        var invoiceId = await _fixture.Factory.CreateInvoiceAsync();
        var admin = await SignInAdminAsync();

        // Capture the receipt id from the redirect target of a fresh payment.
        var response = await admin.PostFormAsync($"/Payments/Add?invoiceId={invoiceId}", "/Payments/Add", new[]
        {
            new KeyValuePair<string, string>("InvoiceId", invoiceId.ToString()),
            new KeyValuePair<string, string>("Amount", "150"),
            new KeyValuePair<string, string>("PaymentMethod", "Cash")
        });
        response.EnsureSuccessStatusCode();

        var receiptPath = response.RequestMessage?.RequestUri?.AbsolutePath ?? string.Empty;
        Assert.StartsWith("/Payments/Receipt", receiptPath);

        var html = await admin.GetStringAsync(receiptPath);
        var decoded = System.Net.WebUtility.HtmlDecode(html);
        Assert.Contains("سند قبض", decoded);
        Assert.Contains("data:image/png;base64,", html);
        Assert.Contains("wa.me", html);
        Assert.Contains("/r/", html);
    }

    /// <summary>
    /// A receipt shows the centre's uploaded logo when one is configured, so the voucher carries the
    /// centre's identity. The logo is read from the same SiteSettings the layout uses.
    /// </summary>
    [Fact]
    public async Task The_receipt_shows_the_centre_logo_when_one_is_configured()
    {
        const string logo = "/uploads/site/logo-test.png";
        await _fixture.Factory.SetSettingAsync("LogoUrl", logo);
        try
        {
            var invoiceId = await _fixture.Factory.CreateInvoiceAsync();
            var admin = await SignInAdminAsync();
            var response = await admin.PostFormAsync($"/Payments/Add?invoiceId={invoiceId}", "/Payments/Add", new[]
            {
                new KeyValuePair<string, string>("InvoiceId", invoiceId.ToString()),
                new KeyValuePair<string, string>("Amount", "150"),
                new KeyValuePair<string, string>("PaymentMethod", "Cash")
            });
            response.EnsureSuccessStatusCode();
            var receiptPath = response.RequestMessage?.RequestUri?.AbsolutePath ?? string.Empty;

            var html = await admin.GetStringAsync(receiptPath);
            Assert.Contains("rp-sheet__logo", html);
            Assert.Contains(logo, html);
        }
        finally
        {
            // The fixture database is shared, so clear the logo or it leaks into later receipts.
            await _fixture.Factory.SetSettingAsync("LogoUrl", string.Empty);
        }
    }

    [Fact]
    public async Task A_refund_reduces_the_invoice_balance_and_debits_the_custody()
    {
        var invoiceId = await _fixture.Factory.CreateInvoiceAsync();
        var admin = await SignInAdminAsync();
        var adminId = await _fixture.Factory.AdminUserIdAsync();
        var custodyBefore = await _fixture.Factory.CustodyBalanceAsync(adminId);

        // Collect 500 (fully pays the invoice), then refund 200.
        await admin.PostFormAsync($"/Payments/Add?invoiceId={invoiceId}", "/Payments/Add", new[]
        {
            new KeyValuePair<string, string>("InvoiceId", invoiceId.ToString()),
            new KeyValuePair<string, string>("Amount", "500"),
            new KeyValuePair<string, string>("PaymentMethod", "Cash")
        });
        var (paidAfterCollection, statusAfterCollection) = await _fixture.Factory.GetInvoiceAsync(invoiceId);
        Assert.Equal(500m, paidAfterCollection);
        Assert.Equal("Paid", statusAfterCollection);

        var refundResponse = await admin.PostFormAsync($"/Refunds/Create?invoiceId={invoiceId}", "/Refunds/Create", new[]
        {
            new KeyValuePair<string, string>("invoiceId", invoiceId.ToString()),
            new KeyValuePair<string, string>("amount", "200"),
            new KeyValuePair<string, string>("reason", "انسحاب المتدرب"),
            new KeyValuePair<string, string>("refundMethod", "Cash")
        });
        refundResponse.EnsureSuccessStatusCode();

        var (paidAfterRefund, statusAfterRefund) = await _fixture.Factory.GetInvoiceAsync(invoiceId);
        Assert.Equal(300m, paidAfterRefund);
        Assert.Equal("PartiallyPaid", statusAfterRefund);
        Assert.Equal(200m, await _fixture.Factory.RefundedTotalAsync(invoiceId));

        // Custody delta: +500 collection, -200 refund = +300.
        Assert.Equal(300m, await _fixture.Factory.CustodyBalanceAsync(adminId) - custodyBefore);
    }

    [Fact]
    public async Task A_refund_cannot_exceed_the_paid_amount()
    {
        var invoiceId = await _fixture.Factory.CreateInvoiceAsync();
        var admin = await SignInAdminAsync();

        await admin.PostFormAsync($"/Payments/Add?invoiceId={invoiceId}", "/Payments/Add", new[]
        {
            new KeyValuePair<string, string>("InvoiceId", invoiceId.ToString()),
            new KeyValuePair<string, string>("Amount", "100"),
            new KeyValuePair<string, string>("PaymentMethod", "Cash")
        });

        var refundResponse = await admin.PostFormAsync($"/Refunds/Create?invoiceId={invoiceId}", "/Refunds/Create", new[]
        {
            new KeyValuePair<string, string>("invoiceId", invoiceId.ToString()),
            new KeyValuePair<string, string>("amount", "999"),
            new KeyValuePair<string, string>("reason", "محاولة استرداد زائد"),
            new KeyValuePair<string, string>("refundMethod", "Cash")
        });
        refundResponse.EnsureSuccessStatusCode();

        Assert.Equal(0m, await _fixture.Factory.RefundedTotalAsync(invoiceId));
        Assert.Equal(100m, (await _fixture.Factory.GetInvoiceAsync(invoiceId)).PaidAmount);
    }

    [Fact]
    public async Task Cancelling_a_payment_reverses_the_custody()
    {
        var invoiceId = await _fixture.Factory.CreateInvoiceAsync();
        var admin = await SignInAdminAsync();
        var adminId = await _fixture.Factory.AdminUserIdAsync();
        var custodyBefore = await _fixture.Factory.CustodyBalanceAsync(adminId);

        var add = await admin.PostFormAsync($"/Payments/Add?invoiceId={invoiceId}", "/Payments/Add", new[]
        {
            new KeyValuePair<string, string>("InvoiceId", invoiceId.ToString()),
            new KeyValuePair<string, string>("Amount", "400"),
            new KeyValuePair<string, string>("PaymentMethod", "Cash")
        });
        add.EnsureSuccessStatusCode();
        Assert.Equal(400m, await _fixture.Factory.CustodyBalanceAsync(adminId) - custodyBefore);

        var paymentId = await _fixture.Factory.WithDbAsync(async db =>
            (await Microsoft.EntityFrameworkCore.EntityFrameworkQueryableExtensions.FirstAsync(
                db.Payments.Where(p => p.InvoiceId == invoiceId))).PaymentId);

        // The invoice details page carries the antiforgery token for the delete form.
        var token = await admin.FetchTokenAsync($"/Invoices/Details/{invoiceId}");
        var delete = await admin.PostFormWithTokenAsync(token, "/Payments/Delete", new[]
        {
            new KeyValuePair<string, string>("id", paymentId.ToString())
        });
        delete.EnsureSuccessStatusCode();

        // The collection's custody credit is reversed, and the invoice returns to unpaid.
        Assert.Equal(0m, await _fixture.Factory.CustodyBalanceAsync(adminId) - custodyBefore);
        Assert.Equal(0m, (await _fixture.Factory.GetInvoiceAsync(invoiceId)).PaidAmount);
    }

    /// <summary>
    /// Re-posting the cancel form (double-click, back button, retry) must not reverse the collector's
    /// custody a second time — the reversal is idempotent and the custody returns to its starting
    /// balance exactly once.
    /// </summary>
    [Fact]
    public async Task Cancelling_a_payment_twice_reverses_the_custody_only_once()
    {
        var invoiceId = await _fixture.Factory.CreateInvoiceAsync();
        var admin = await SignInAdminAsync();
        var adminId = await _fixture.Factory.AdminUserIdAsync();
        var custodyBefore = await _fixture.Factory.CustodyBalanceAsync(adminId);

        var add = await admin.PostFormAsync($"/Payments/Add?invoiceId={invoiceId}", "/Payments/Add", new[]
        {
            new KeyValuePair<string, string>("InvoiceId", invoiceId.ToString()),
            new KeyValuePair<string, string>("Amount", "300"),
            new KeyValuePair<string, string>("PaymentMethod", "Cash")
        });
        add.EnsureSuccessStatusCode();
        Assert.Equal(300m, await _fixture.Factory.CustodyBalanceAsync(adminId) - custodyBefore);

        var paymentId = await _fixture.Factory.WithDbAsync(async db =>
            (await Microsoft.EntityFrameworkCore.EntityFrameworkQueryableExtensions.FirstAsync(
                db.Payments.Where(p => p.InvoiceId == invoiceId))).PaymentId);

        var token = await admin.FetchTokenAsync($"/Invoices/Details/{invoiceId}");
        var form = new[] { new KeyValuePair<string, string>("id", paymentId.ToString()) };

        var first = await admin.PostFormWithTokenAsync(token, "/Payments/Cancel", form);
        first.EnsureSuccessStatusCode();
        var second = await admin.PostFormWithTokenAsync(token, "/Payments/Cancel", form);
        second.EnsureSuccessStatusCode();

        Assert.Equal(0m, await _fixture.Factory.CustodyBalanceAsync(adminId) - custodyBefore);
        var reversalEntries = await _fixture.Factory.WithDbAsync(db =>
            Microsoft.EntityFrameworkCore.EntityFrameworkQueryableExtensions.CountAsync(
                db.CustodyEntries.Where(e => e.ReferenceType == "Payment" && e.ReferenceId == paymentId
                    && e.EntryType == ECert.Models.CustodyEntryTypes.Adjustment)));
        Assert.Equal(1, reversalEntries);
    }

    /// <summary>
    /// A refund still awaiting approval must not affect the invoice: cancelling the payment that it
    /// was created against cannot drive the balance negative.
    /// </summary>
    [Fact]
    public async Task A_pending_refund_does_not_drive_the_invoice_balance_negative()
    {
        var invoiceId = await _fixture.Factory.CreateInvoiceAsync();
        var admin = await SignInAdminAsync();
        await _fixture.Factory.AddPaymentAsync(invoiceId, 200m);

        await _fixture.Factory.WithDbAsync(async db =>
        {
            var invoice = await Microsoft.EntityFrameworkCore.EntityFrameworkQueryableExtensions.FirstAsync(
                db.Invoices.Where(i => i.InvoiceId == invoiceId));
            db.Refunds.Add(new ECert.Models.Refund
            {
                InvoiceId = invoiceId,
                RegistrationId = invoice.RegistrationId,
                Amount = 150m,
                Reason = "اختبار استرداد معلّق",
                RefundMethod = "Cash",
                RefundDate = DateTime.Now,
                RefundedBy = "admin",
                Status = ECert.Models.RefundStatus.PendingApproval,
                CreatedAt = DateTime.Now
            });
            await db.SaveChangesAsync();
            return true;
        });

        var paymentId = await _fixture.Factory.WithDbAsync(async db =>
            (await Microsoft.EntityFrameworkCore.EntityFrameworkQueryableExtensions.FirstAsync(
                db.Payments.Where(p => p.InvoiceId == invoiceId))).PaymentId);

        var token = await admin.FetchTokenAsync($"/Invoices/Details/{invoiceId}");
        var cancel = await admin.PostFormWithTokenAsync(token, "/Payments/Cancel", new[]
        {
            new KeyValuePair<string, string>("id", paymentId.ToString())
        });
        cancel.EnsureSuccessStatusCode();

        var (paid, _) = await _fixture.Factory.GetInvoiceAsync(invoiceId);
        Assert.Equal(0m, paid);
    }

    [Fact]
    public async Task An_employee_requests_a_handover_and_a_super_admin_approves_it()
    {
        var invoiceId = await _fixture.Factory.CreateInvoiceAsync();
        var admin = await SignInAdminAsync();
        var adminId = await _fixture.Factory.AdminUserIdAsync();
        var custodyBefore = await _fixture.Factory.CustodyBalanceAsync(adminId);
        var handoversBefore = await _fixture.Factory.CustodyEntryCountAsync(adminId, CustodyEntryTypes.Handover);

        await admin.PostFormAsync($"/Payments/Add?invoiceId={invoiceId}", "/Payments/Add", new[]
        {
            new KeyValuePair<string, string>("InvoiceId", invoiceId.ToString()),
            new KeyValuePair<string, string>("Amount", "500"),
            new KeyValuePair<string, string>("PaymentMethod", "Cash")
        });

        // Request a handover of 500.
        var request = await admin.PostFormAsync("/Custody", "/Custody/RequestHandover", new[]
        {
            new KeyValuePair<string, string>("amount", "500"),
            new KeyValuePair<string, string>("note", "توريد تحصيل اليوم")
        });
        request.EnsureSuccessStatusCode();
        Assert.Equal(CustodyHandoverStatus.Pending, await _fixture.Factory.LatestHandoverStatusAsync(adminId));

        // Approve it as the SuperAdmin.
        var handoverId = await _fixture.Factory.WithDbAsync(async db =>
            (await Microsoft.EntityFrameworkCore.EntityFrameworkQueryableExtensions.FirstAsync(
                db.CustodyHandovers.Where(h => h.UserId == adminId && h.Status == CustodyHandoverStatus.Pending))).CustodyHandoverId);

        var approve = await admin.PostFormAsync("/Custody", "/Custody/Approve", new[]
        {
            new KeyValuePair<string, string>("id", handoverId.ToString()),
            new KeyValuePair<string, string>("note", "تم الاستلام")
        });
        approve.EnsureSuccessStatusCode();

        Assert.Equal(CustodyHandoverStatus.Approved, await _fixture.Factory.LatestHandoverStatusAsync(adminId));
        // The handover cancels out this test's collection, so the net delta is zero.
        Assert.Equal(0m, await _fixture.Factory.CustodyBalanceAsync(adminId) - custodyBefore);
        Assert.Equal(handoversBefore + 1, await _fixture.Factory.CustodyEntryCountAsync(adminId, CustodyEntryTypes.Handover));
    }

    [Fact]
    public async Task A_handover_beyond_the_custody_balance_is_rejected()
    {
        var admin = await SignInAdminAsync();
        var adminId = await _fixture.Factory.AdminUserIdAsync();

        var response = await admin.PostFormAsync("/Custody", "/Custody/RequestHandover", new[]
        {
            new KeyValuePair<string, string>("amount", "100000"),
            new KeyValuePair<string, string>("note", "مبلغ غير متاح")
        });
        response.EnsureSuccessStatusCode();

        Assert.Null(await _fixture.Factory.LatestHandoverStatusAsync(adminId));
    }

    [Fact]
    public async Task The_receivables_page_lists_an_unpaid_invoice_in_scope()
    {
        var invoiceId = await _fixture.Factory.CreateInvoiceAsync();
        var admin = await SignInAdminAsync();

        var html = System.Net.WebUtility.HtmlDecode(await admin.GetStringAsync("/Receivables"));
        Assert.Contains("المتأخرات", html);

        // The statement page for the invoice renders the account ledger.
        var statement = System.Net.WebUtility.HtmlDecode(await admin.GetStringAsync($"/Receivables/Statement?invoiceId={invoiceId}"));
        Assert.Contains("كشف حساب", statement);
    }

    [Fact]
    public async Task The_financial_audit_log_records_movements()
    {
        var invoiceId = await _fixture.Factory.CreateInvoiceAsync();
        var admin = await SignInAdminAsync();

        await admin.PostFormAsync($"/Payments/Add?invoiceId={invoiceId}", "/Payments/Add", new[]
        {
            new KeyValuePair<string, string>("InvoiceId", invoiceId.ToString()),
            new KeyValuePair<string, string>("Amount", "250"),
            new KeyValuePair<string, string>("PaymentMethod", "Cash")
        });

        var html = System.Net.WebUtility.HtmlDecode(await admin.GetStringAsync("/FinancialAudit"));
        Assert.Contains("سجل التدقيق المالي", html);
        Assert.Contains("قبض", html);
    }

    [Fact]
    public async Task The_public_receipt_verification_endpoint_confirms_a_receipt()
    {
        var invoiceId = await _fixture.Factory.CreateInvoiceAsync();
        var admin = await SignInAdminAsync();

        var add = await admin.PostFormAsync($"/Payments/Add?invoiceId={invoiceId}", "/Payments/Add", new[]
        {
            new KeyValuePair<string, string>("InvoiceId", invoiceId.ToString()),
            new KeyValuePair<string, string>("Amount", "120"),
            new KeyValuePair<string, string>("PaymentMethod", "Cash")
        });
        add.EnsureSuccessStatusCode();

        var receiptPath = add.RequestMessage?.RequestUri?.AbsolutePath ?? string.Empty;
        var html = await admin.GetStringAsync(receiptPath);

        // Extract the public verification URL from the receipt and fetch it anonymously.
        var match = System.Text.RegularExpressions.Regex.Match(html, "/r/[A-Z0-9]+\\?sig=[A-Za-z0-9_\\-]+");
        Assert.True(match.Success, "receipt should embed a public verification URL");

        var anon = AppClient.Create(_fixture.Factory);
        var verifyHtml = System.Net.WebUtility.HtmlDecode(await anon.GetStringAsync(match.Value));
        Assert.Contains("سند قبض", verifyHtml);
        Assert.Contains("صحيح", verifyHtml);
    }

    [Fact]
    public async Task The_public_receipt_verification_endpoint_rejects_a_bad_signature()
    {
        var anon = AppClient.Create(_fixture.Factory);
        var response = await anon.GetAsync("/r/ABCDEFGH12345678?sig=wrong-signature");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var html = System.Net.WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync());
        Assert.Contains("غير صالح", html);
    }

    [Fact]
    public async Task Custody_permission_gates_the_custody_section()
    {
        // A user granted only the custody permission can open /Custody but not /Refunds.
        var user = await CreateUserWithRoleAsync(new[] { AdminPermissions.ViewCustody });
        var client = await SignInAsync(user.Username, user.Password);

        Assert.True(await client.CanOpenAsync("/Custody"));
        Assert.False(await client.CanOpenAsync("/Refunds"));
        Assert.False(await client.CanOpenAsync("/FinancialAudit"));
    }

    // ===== Refund entry points: the refunds page =====

    /// <summary>
    /// The payments list offers a print-receipt button on each row that opens the payment's own
    /// receipt (سند القبض) in a new tab, so a receipt can be reprinted straight from the payment.
    /// Refunds are no longer started from here — they begin on the refunds page.
    /// </summary>
    [Fact]
    public async Task The_payments_tab_offers_a_print_receipt_button_for_each_payment()
    {
        var invoiceId = await _fixture.Factory.CreateInvoiceAsync();
        var admin = await SignInAdminAsync();
        await admin.PostFormAsync($"/Payments/Add?invoiceId={invoiceId}", "/Payments/Add", new[]
        {
            new KeyValuePair<string, string>("InvoiceId", invoiceId.ToString()),
            new KeyValuePair<string, string>("Amount", "200"),
            new KeyValuePair<string, string>("PaymentMethod", "Cash")
        });

        var html = await admin.GetStringAsync("/Payments");
        var paymentId = (await _fixture.Factory.LatestPaymentAsync(invoiceId))!.PaymentId;
        Assert.Contains($"/Payments/Receipt/{paymentId}", html);
        // The old refund shortcut is gone from the payments tab.
        Assert.DoesNotContain($"/Refunds/Create?invoiceId={invoiceId}", html);
    }

    /// <summary>
    /// The refunds page now opens an invoice picker, so a refund can be started without first
    /// locating the invoice elsewhere. Only invoices with a positive refundable balance appear.
    /// </summary>
    [Fact]
    public async Task The_refunds_page_links_to_a_refund_invoice_picker()
    {
        var admin = await SignInAdminAsync();
        var html = await admin.GetStringAsync("/Refunds");
        Assert.Contains("/Refunds/NewRefund", html);
    }

    [Fact]
    public async Task The_refund_invoice_picker_lists_a_paid_invoice_and_omits_an_unpaid_one()
    {
        var paidInvoiceId = await _fixture.Factory.CreateInvoiceAsync();
        var unpaidInvoiceId = await _fixture.Factory.CreateInvoiceAsync();
        var admin = await SignInAdminAsync();
        await admin.PostFormAsync($"/Payments/Add?invoiceId={paidInvoiceId}", "/Payments/Add", new[]
        {
            new KeyValuePair<string, string>("InvoiceId", paidInvoiceId.ToString()),
            new KeyValuePair<string, string>("Amount", "300"),
            new KeyValuePair<string, string>("PaymentMethod", "Cash")
        });

        var html = await admin.GetStringAsync("/Refunds/NewRefund");
        Assert.Contains($"/Refunds/Create?invoiceId={paidInvoiceId}", html);
        Assert.DoesNotContain($"/Refunds/Create?invoiceId={unpaidInvoiceId}", html);
    }

    /// <summary>
    /// The refunds list no longer offers a further-refund button on a row: a new refund is started from
    /// the invoice picker (طلب استرداد جديد), not by re-refunding a row already shown in the list.
    /// </summary>
    [Fact]
    public async Task The_refunds_list_no_longer_offers_a_further_refund_button()
    {
        var invoiceId = await _fixture.Factory.CreateInvoiceAsync();
        var admin = await SignInAdminAsync();
        await admin.PostFormAsync($"/Payments/Add?invoiceId={invoiceId}", "/Payments/Add", new[]
        {
            new KeyValuePair<string, string>("InvoiceId", invoiceId.ToString()),
            new KeyValuePair<string, string>("Amount", "500"),
            new KeyValuePair<string, string>("PaymentMethod", "Cash")
        });
        await admin.PostFormAsync($"/Refunds/Create?invoiceId={invoiceId}", "/Refunds/Create", new[]
        {
            new KeyValuePair<string, string>("invoiceId", invoiceId.ToString()),
            new KeyValuePair<string, string>("amount", "100"),
            new KeyValuePair<string, string>("reason", "استرداد جزئي"),
            new KeyValuePair<string, string>("refundMethod", "Cash")
        });

        var html = await admin.GetStringAsync("/Refunds");
        // The refund still appears in the list (with its receipt link), but not a further-refund button.
        Assert.Contains($"/Refunds/Receipt/", html);
        Assert.DoesNotContain($"/Refunds/Create?invoiceId={invoiceId}", html);
    }

    /// <summary>
    /// The approval queue lets an approver choose the enrollment outcome, and an approver who is not
    /// the requester can still withdraw the pending request from the refunds list.
    /// </summary>
    [Fact]
    public async Task The_refunds_list_offers_the_enrollment_outcome_and_cancel_to_an_approver()
    {
        var invoiceId = await _fixture.Factory.CreateInvoiceAsync(1_000m);
        var requesterId = await _fixture.Factory.AdminUserIdAsync();
        var refundId = await _fixture.Factory.WithDbAsync(async db =>
        {
            var invoice = await db.Invoices.FirstAsync(i => i.InvoiceId == invoiceId);
            var refund = new Refund
            {
                InvoiceId = invoiceId,
                RegistrationId = invoice.RegistrationId,
                Amount = 200m,
                Reason = "انسحاب المتدرب",
                RefundMethod = "Cash",
                ReceiptNumber = $"R-{Guid.NewGuid():N}"[..12],
                RefundDate = DateTime.Now,
                RefundedBy = "اختبار",
                RequestedByUserId = requesterId,
                Status = RefundStatus.PendingApproval
            };
            db.Refunds.Add(refund);
            await db.SaveChangesAsync();
            return refund.RefundId;
        });
        var approver = await CreateUserWithRoleAsync(new[] { AdminPermissions.ApproveRefunds });
        var client = await SignInAsync(approver.Username, approver.Password);

        var html = await client.GetStringAsync("/Refunds");

        // The approve control is a single hidden field plus a button that opens the shared dialog.
        Assert.Contains("name=\"enrollmentOutcome\"", html);
        Assert.Contains("value=\"hold\"", html);
        Assert.Contains("role=\"dialog\"", html);
        Assert.Contains("aria-modal=\"true\"", html);
        Assert.Contains("اعتماد الاسترداد", html);
        Assert.Contains("إعادة القيد إلى بانتظار السداد", html);
        Assert.Contains("إلغاء القيد فوراً", html);
        Assert.Contains("رجوع", html);
        Assert.DoesNotContain("<select", html);
        Assert.DoesNotContain("value=\"hold\" selected", html);
        Assert.Contains($"/Refunds/Cancel/{refundId}", html);
    }

    /// <summary>
    /// A pending refund request can be withdrawn by the employee who created it — the row shows an
    /// إلغاء button only to the requester, so they can pull the request back before it is approved.
    /// </summary>
    [Fact]
    public async Task The_refunds_list_offers_a_cancel_button_to_the_requester_of_a_pending_refund()
    {
        // A 20,000 refund on a 20,000 collection is above the default ceiling, so it waits for approval.
        var invoiceId = await _fixture.Factory.CreateInvoiceAsync(20_000m);
        var collector = await CreateUserWithRoleAsync(new[]
        {
            AdminPermissions.ManagePayments, AdminPermissions.ManageRefunds, AdminPermissions.ViewCustody
        });
        var client = await SignInAsync(collector.Username, collector.Password);

        await client.PostFormAsync($"/Payments/Add?invoiceId={invoiceId}", "/Payments/Add", new[]
        {
            new KeyValuePair<string, string>("InvoiceId", invoiceId.ToString()),
            new KeyValuePair<string, string>("Amount", "20000"),
            new KeyValuePair<string, string>("PaymentMethod", "Cash")
        });
        await client.PostFormAsync($"/Refunds/Create?invoiceId={invoiceId}", "/Refunds/Create", new[]
        {
            new KeyValuePair<string, string>("invoiceId", invoiceId.ToString()),
            new KeyValuePair<string, string>("amount", "20000"),
            new KeyValuePair<string, string>("reason", "انسحاب المتدرب"),
            new KeyValuePair<string, string>("refundMethod", "Cash")
        });
        var refundId = (await _fixture.Factory.LatestRefundAsync(invoiceId))!.RefundId;
        Assert.Equal(RefundStatus.PendingApproval, (await _fixture.Factory.LatestRefundAsync(invoiceId))!.Status);

        var html = await client.GetStringAsync("/Refunds");
        Assert.Contains($"/Refunds/Cancel/{refundId}", html);
    }

    /// <summary>
    /// Withdrawing a pending refund request deletes the row outright — no «ملغى» record is left
    /// behind — and its voucher dies with it: the public verification link no longer resolves.
    /// Nothing moved, so the custody and the invoice are untouched.
    /// </summary>
    [Fact]
    public async Task Withdrawing_a_pending_refund_deletes_it_and_voids_its_voucher()
    {
        var invoiceId = await _fixture.Factory.CreateInvoiceAsync(20_000m);
        var collector = await CreateUserWithRoleAsync(new[]
        {
            AdminPermissions.ManagePayments, AdminPermissions.ManageRefunds, AdminPermissions.ViewCustody
        });
        var client = await SignInAsync(collector.Username, collector.Password);
        var collectorId = await _fixture.Factory.UserIdAsync(collector.Username);

        await client.PostFormAsync($"/Payments/Add?invoiceId={invoiceId}", "/Payments/Add", new[]
        {
            new KeyValuePair<string, string>("InvoiceId", invoiceId.ToString()),
            new KeyValuePair<string, string>("Amount", "20000"),
            new KeyValuePair<string, string>("PaymentMethod", "Cash")
        });
        Assert.Equal(20_000m, await _fixture.Factory.CustodyBalanceAsync(collectorId));

        await client.PostFormAsync($"/Refunds/Create?invoiceId={invoiceId}", "/Refunds/Create", new[]
        {
            new KeyValuePair<string, string>("invoiceId", invoiceId.ToString()),
            new KeyValuePair<string, string>("amount", "20000"),
            new KeyValuePair<string, string>("reason", "انسحاب المتدرب"),
            new KeyValuePair<string, string>("refundMethod", "Cash")
        });
        var refundId = (await _fixture.Factory.LatestRefundAsync(invoiceId))!.RefundId;
        Assert.Equal(RefundStatus.PendingApproval, (await _fixture.Factory.LatestRefundAsync(invoiceId))!.Status);

        // The pending voucher carries a live public verification link.
        var voucher = await client.GetStringAsync($"/Refunds/Receipt/{refundId}");
        var match = System.Text.RegularExpressions.Regex.Match(voucher, "/r/[A-Za-z0-9]+\\?sig=[A-Za-z0-9_\\-]+");
        Assert.True(match.Success, "a pending refund voucher should embed a verification link");
        var anon = AppClient.Create(_fixture.Factory);
        Assert.Contains("سند استرداد", System.Net.WebUtility.HtmlDecode(await anon.GetStringAsync(match.Value)));

        var cancel = await client.PostFormAsync("/Refunds", $"/Refunds/Cancel/{refundId}", new[]
        {
            new KeyValuePair<string, string>("id", refundId.ToString())
        });
        cancel.EnsureSuccessStatusCode();

        // The row is deleted, so nothing lingers as a cancelled record and its link stops resolving.
        Assert.Null(await _fixture.Factory.LatestRefundAsync(invoiceId));
        Assert.DoesNotContain("سند استرداد صحيح",
            System.Net.WebUtility.HtmlDecode(await anon.GetStringAsync(match.Value)));

        // Nothing moved: the collection stays in the custody and the invoice keeps its paid amount.
        Assert.Equal(20_000m, await _fixture.Factory.CustodyBalanceAsync(collectorId));
        Assert.Equal(20_000m, (await _fixture.Factory.GetInvoiceAsync(invoiceId)).PaidAmount);
    }

    /// <summary>
    /// Cancelling a payment voids its receipt: the public id is cleared, so the printed QR and the
    /// <c>/r/{id}</c> link stop resolving and the voucher can no longer be printed.
    /// </summary>
    [Fact]
    public async Task Cancelling_a_payment_voids_its_receipt_link()
    {
        var invoiceId = await _fixture.Factory.CreateInvoiceAsync();
        var admin = await SignInAdminAsync();

        await admin.PostFormAsync($"/Payments/Add?invoiceId={invoiceId}", "/Payments/Add", new[]
        {
            new KeyValuePair<string, string>("InvoiceId", invoiceId.ToString()),
            new KeyValuePair<string, string>("Amount", "400"),
            new KeyValuePair<string, string>("PaymentMethod", "Cash")
        });

        var paymentId = (await _fixture.Factory.LatestPaymentAsync(invoiceId))!.PaymentId;
        var receiptHtml = await admin.GetStringAsync($"/Payments/Receipt/{paymentId}");
        var match = System.Text.RegularExpressions.Regex.Match(receiptHtml, "/r/[A-Za-z0-9]+\\?sig=[A-Za-z0-9_\\-]+");
        Assert.True(match.Success, "an active payment receipt should embed a verification link");

        // The link verifies while the payment is active.
        var anon = AppClient.Create(_fixture.Factory);
        Assert.Contains("سند قبض صحيح", System.Net.WebUtility.HtmlDecode(await anon.GetStringAsync(match.Value)));

        var token = await admin.FetchTokenAsync($"/Invoices/Details/{invoiceId}");
        var cancel = await admin.PostFormWithTokenAsync(token, "/Payments/Cancel", new[]
        {
            new KeyValuePair<string, string>("id", paymentId.ToString())
        });
        cancel.EnsureSuccessStatusCode();

        // The public id is cleared, so the old link no longer resolves to a valid receipt.
        Assert.True(await _fixture.Factory.WithDbAsync(async db =>
            string.IsNullOrWhiteSpace((await Microsoft.EntityFrameworkCore.EntityFrameworkQueryableExtensions
                .FirstAsync(db.Payments.Where(p => p.PaymentId == paymentId))).PublicId)));
        Assert.DoesNotContain("سند قبض صحيح",
            System.Net.WebUtility.HtmlDecode(await anon.GetStringAsync(match.Value)));

        // And the receipt page refuses to print a dead voucher.
        var blocked = await admin.GetAsync($"/Payments/Receipt/{paymentId}");
        Assert.Equal($"/Invoices/Details/{invoiceId}", blocked.RequestMessage?.RequestUri?.AbsolutePath);
    }

    /// <summary>
    /// Cancelling an invoice voids every receipt issued against it, so a cancelled invoice's vouchers
    /// can never verify as genuine money received.
    /// </summary>
    [Fact]
    public async Task Cancelling_an_invoice_voids_its_payment_receipts()
    {
        var invoiceId = await _fixture.Factory.CreateInvoiceAsync();
        var admin = await SignInAdminAsync();

        await admin.PostFormAsync($"/Payments/Add?invoiceId={invoiceId}", "/Payments/Add", new[]
        {
            new KeyValuePair<string, string>("InvoiceId", invoiceId.ToString()),
            new KeyValuePair<string, string>("Amount", "150"),
            new KeyValuePair<string, string>("PaymentMethod", "Cash")
        });

        var paymentId = (await _fixture.Factory.LatestPaymentAsync(invoiceId))!.PaymentId;
        var receiptHtml = await admin.GetStringAsync($"/Payments/Receipt/{paymentId}");
        var match = System.Text.RegularExpressions.Regex.Match(receiptHtml, "/r/[A-Za-z0-9]+\\?sig=[A-Za-z0-9_\\-]+");
        Assert.True(match.Success, "the receipt should embed a verification link");

        // An invoice with an active payment cannot be cancelled, so delete the payment first.
        var token = await admin.FetchTokenAsync($"/Invoices/Details/{invoiceId}");
        var del = await admin.PostFormWithTokenAsync(token, "/Payments/Delete", new[]
        {
            new KeyValuePair<string, string>("id", paymentId.ToString())
        });
        del.EnsureSuccessStatusCode();

        // Deleting the payment clears its public id, so the voucher it printed stops verifying.
        var anon = AppClient.Create(_fixture.Factory);
        Assert.DoesNotContain("سند قبض صحيح",
            System.Net.WebUtility.HtmlDecode(await anon.GetStringAsync(match.Value)));

        // The invoice can now be cancelled.
        var cancelToken = await admin.FetchTokenAsync($"/Invoices/Details/{invoiceId}");
        var cancel = await admin.PostFormWithTokenAsync(cancelToken, "/Invoices/Cancel", new[]
        {
            new KeyValuePair<string, string>("id", invoiceId.ToString())
        });
        cancel.EnsureSuccessStatusCode();
        Assert.Equal("Cancelled", (await _fixture.Factory.GetInvoiceAsync(invoiceId)).Status);
    }

    /// <summary>
    /// A pending refund may be withdrawn by the employee who requested it, or cancelled by a holder of
    /// <c>approve-refunds</c> (a SuperAdmin). A staff member with neither role cannot cancel it: the row
    /// shows no cancel button and a crafted POST leaves the request pending.
    /// </summary>
    [Fact]
    public async Task A_pending_refund_cannot_be_cancelled_by_a_user_who_may_not_approve_refunds()
    {
        var invoiceId = await _fixture.Factory.CreateInvoiceAsync(20_000m);
        var collector = await CreateUserWithRoleAsync(new[]
        {
            AdminPermissions.ManagePayments, AdminPermissions.ManageRefunds, AdminPermissions.ViewCustody
        });
        var collectorClient = await SignInAsync(collector.Username, collector.Password);

        await collectorClient.PostFormAsync($"/Payments/Add?invoiceId={invoiceId}", "/Payments/Add", new[]
        {
            new KeyValuePair<string, string>("InvoiceId", invoiceId.ToString()),
            new KeyValuePair<string, string>("Amount", "20000"),
            new KeyValuePair<string, string>("PaymentMethod", "Cash")
        });
        await collectorClient.PostFormAsync($"/Refunds/Create?invoiceId={invoiceId}", "/Refunds/Create", new[]
        {
            new KeyValuePair<string, string>("invoiceId", invoiceId.ToString()),
            new KeyValuePair<string, string>("amount", "20000"),
            new KeyValuePair<string, string>("reason", "انسحاب المتدرب"),
            new KeyValuePair<string, string>("refundMethod", "Cash")
        });
        var refundId = (await _fixture.Factory.LatestRefundAsync(invoiceId))!.RefundId;

        // Another staff member with refund access but no approve-refunds is not the requester, so the
        // row shows no cancel button and a crafted POST is refused.
        var other = await CreateUserWithRoleAsync(new[]
        {
            AdminPermissions.ManagePayments, AdminPermissions.ManageRefunds
        });
        var otherClient = await SignInAsync(other.Username, other.Password);
        var html = await otherClient.GetStringAsync("/Refunds");
        Assert.DoesNotContain($"/Refunds/Cancel/{refundId}", html);

        var response = await otherClient.PostFormAsync($"/Payments/Add?invoiceId={invoiceId}",
            $"/Refunds/Cancel/{refundId}", new[]
            {
                new KeyValuePair<string, string>("id", refundId.ToString())
            });
        response.EnsureSuccessStatusCode();
        Assert.Equal(RefundStatus.PendingApproval, (await _fixture.Factory.LatestRefundAsync(invoiceId))!.Status);

        // A holder of approve-refunds may cancel it on the requester's behalf.
        var admin = await SignInAdminAsync();
        var cancelled = await admin.PostFormAsync("/Refunds", $"/Refunds/Cancel/{refundId}", new[]
        {
            new KeyValuePair<string, string>("id", refundId.ToString())
        });
        cancelled.EnsureSuccessStatusCode();
        Assert.Null(await _fixture.Factory.LatestRefundAsync(invoiceId));
    }

    /// <summary>A refund started from the picker reaches the same working form and moves the money.</summary>
    [Fact]
    public async Task A_refund_started_from_the_picker_form_reduces_the_invoice()
    {
        var invoiceId = await _fixture.Factory.CreateInvoiceAsync();
        var admin = await SignInAdminAsync();
        await admin.PostFormAsync($"/Payments/Add?invoiceId={invoiceId}", "/Payments/Add", new[]
        {
            new KeyValuePair<string, string>("InvoiceId", invoiceId.ToString()),
            new KeyValuePair<string, string>("Amount", "500"),
            new KeyValuePair<string, string>("PaymentMethod", "Cash")
        });

        // The picker links to /Refunds/Create?invoiceId=…; follow it and confirm the form renders.
        var picker = await admin.GetStringAsync("/Refunds/NewRefund");
        Assert.Contains($"/Refunds/Create?invoiceId={invoiceId}", picker);
        var formHtml = await admin.GetStringAsync($"/Refunds/Create?invoiceId={invoiceId}");
        Assert.Contains("سند استرداد جديد", System.Net.WebUtility.HtmlDecode(formHtml));

        var response = await admin.PostFormAsync($"/Refunds/Create?invoiceId={invoiceId}", "/Refunds/Create", new[]
        {
            new KeyValuePair<string, string>("invoiceId", invoiceId.ToString()),
            new KeyValuePair<string, string>("amount", "120"),
            new KeyValuePair<string, string>("reason", "انسحاب من الدورة"),
            new KeyValuePair<string, string>("refundMethod", "Cash")
        });
        response.EnsureSuccessStatusCode();

        Assert.Equal(120m, await _fixture.Factory.RefundedTotalAsync(invoiceId));
        Assert.Equal(380m, (await _fixture.Factory.GetInvoiceAsync(invoiceId)).PaidAmount);
    }

    /// <summary>
    /// The refund form must quote the ceiling it actually enforces: the amount input's <c>max</c> and
    /// the hint line carry the same number, so a cashier is never stopped by a browser message that
    /// contradicts the page.
    /// </summary>
    [Fact]
    public async Task The_refund_form_quotes_the_same_ceiling_that_it_enforces()
    {
        var (_, username) = await _fixture.Factory.CreateStaffUserAsync("refundform",
            new[] { AdminPermissions.ManageRefunds, AdminPermissions.ManagePayments });
        var invoiceId = await _fixture.Factory.CreateInvoiceAsync();
        var cashier = await SignInAsync(username, TestAppFactory.AdminPassword);
        var collected = await cashier.PostFormAsync($"/Payments/Add?invoiceId={invoiceId}", "/Payments/Add", new[]
        {
            new KeyValuePair<string, string>("InvoiceId", invoiceId.ToString()),
            new KeyValuePair<string, string>("Amount", "500"),
            new KeyValuePair<string, string>("PaymentMethod", "Cash")
        });
        collected.EnsureSuccessStatusCode();

        var html = System.Net.WebUtility.HtmlDecode(
            await cashier.GetStringAsync($"/Refunds/Create?invoiceId={invoiceId}"));

        Assert.Contains("max=\"500.00\"", html);
        Assert.Contains("أقصى مبلغ قابل للاسترداد الآن: <strong>500.00</strong>", html);
        Assert.DoesNotContain("data-refund-blocked", html);
    }

    /// <summary>
    /// When the invoice holds paid money but nothing can pay it out (no custody, no fund), the form
    /// explains that in Arabic and disables itself — instead of rendering a <c>max="0"</c> amount field
    /// that the browser rejects with an English "minimum must be less than the maximum" message.
    /// </summary>
    [Fact]
    public async Task The_refund_form_explains_in_arabic_when_no_money_can_be_paid_out()
    {
        var (_, username) = await _fixture.Factory.CreateStaffUserAsync("refundnomoney",
            new[] { AdminPermissions.ManageRefunds });
        var invoiceId = await _fixture.Factory.CreateInvoiceAsync();
        await _fixture.Factory.AddPaymentAsync(invoiceId, 500m); // paid, but no custody was credited
        var cashier = await SignInAsync(username, TestAppFactory.AdminPassword);

        var html = System.Net.WebUtility.HtmlDecode(
            await cashier.GetStringAsync($"/Refunds/Create?invoiceId={invoiceId}"));

        Assert.Contains("لا يمكن تسجيل استرداد على هذه الفاتورة الآن", html);
        Assert.Contains("data-refund-blocked=\"true\"", html);
        Assert.DoesNotContain("max=\"0.00\"", html);
    }

    /// <summary>The picker is gated on manage-refunds: a user without it cannot open it.</summary>
    [Fact]
    public async Task The_refund_invoice_picker_is_gated_on_manage_refunds()
    {
        var user = await CreateUserWithRoleAsync(new[] { AdminPermissions.ManagePayments });
        var client = await SignInAsync(user.Username, user.Password);

        Assert.True(await client.CanOpenAsync("/Payments"));
        Assert.False(await client.CanOpenAsync("/Refunds/NewRefund"));
    }

    /// <summary>
    /// The print-receipt button on the payments list is available to anyone who may view payments,
    /// and it links to that row's own receipt (not to a refund form, which now lives on the refunds page).
    /// </summary>
    [Fact]
    public async Task The_print_receipt_button_follows_the_view_payment_permission()
    {
        var invoiceId = await _fixture.Factory.CreateInvoiceAsync();
        var admin = await SignInAdminAsync();
        await admin.PostFormAsync($"/Payments/Add?invoiceId={invoiceId}", "/Payments/Add", new[]
        {
            new KeyValuePair<string, string>("InvoiceId", invoiceId.ToString()),
            new KeyValuePair<string, string>("Amount", "150"),
            new KeyValuePair<string, string>("PaymentMethod", "Cash")
        });
        var paymentId = (await _fixture.Factory.LatestPaymentAsync(invoiceId))!.PaymentId;

        var user = await CreateUserWithRoleAsync(new[] { AdminPermissions.ViewPayments });
        var client = await SignInAsync(user.Username, user.Password);

        var html = await client.GetStringAsync("/Payments");
        Assert.Contains($"/Payments/Receipt/{paymentId}", html);
        Assert.DoesNotContain("/Refunds/Create?invoiceId=", html);
    }

    // ===== Refund approval funding + competing custody claims =====

    /// <summary>
    /// A refund above the ceiling waits for approval. When it is approved it must debit the custody of
    /// the employee who requested it — that is where the collected money sits — not the approver's
    /// custody. A SuperAdmin who holds no custody must still be able to approve, and the requester's
    /// balance must drop by the refund amount.
    /// </summary>
    [Fact]
    public async Task Approving_a_pending_refund_debits_the_requesters_custody_not_the_approvers()
    {
        // A collector records 20,000 (custody +20,000). The ceiling is 500, so a 20,000 refund waits.
        var invoiceId = await _fixture.Factory.CreateInvoiceAsync(20_000m);
        var collector = await CreateUserWithRoleAsync(new[]
        {
            AdminPermissions.ManagePayments, AdminPermissions.ManageRefunds, AdminPermissions.ViewCustody
        });
        var collectorClient = await SignInAsync(collector.Username, collector.Password);
        var collectorId = await _fixture.Factory.UserIdAsync(collector.Username);

        var collect = await collectorClient.PostFormAsync($"/Payments/Add?invoiceId={invoiceId}", "/Payments/Add", new[]
        {
            new KeyValuePair<string, string>("InvoiceId", invoiceId.ToString()),
            new KeyValuePair<string, string>("Amount", "20000"),
            new KeyValuePair<string, string>("PaymentMethod", "Cash")
        });
        collect.EnsureSuccessStatusCode();
        Assert.Equal(20_000m, await _fixture.Factory.CustodyBalanceAsync(collectorId));

        var refund = await collectorClient.PostFormAsync($"/Refunds/Create?invoiceId={invoiceId}", "/Refunds/Create", new[]
        {
            new KeyValuePair<string, string>("invoiceId", invoiceId.ToString()),
            new KeyValuePair<string, string>("amount", "20000"),
            new KeyValuePair<string, string>("reason", "انسحاب المتدرب"),
            new KeyValuePair<string, string>("refundMethod", "Cash")
        });
        refund.EnsureSuccessStatusCode();
        Assert.Equal(RefundStatus.PendingApproval, (await _fixture.Factory.LatestRefundAsync(invoiceId))!.Status);

        // The SuperAdmin approves; they hold no custody of their own and the fund is empty.
        var admin = await SignInAdminAsync();
        var adminId = await _fixture.Factory.AdminUserIdAsync();
        var adminCustodyBefore = await _fixture.Factory.CustodyBalanceAsync(adminId);

        var refundId = (await _fixture.Factory.LatestRefundAsync(invoiceId))!.RefundId;
        var approve = await admin.PostFormAsync("/Refunds", $"/Refunds/Approve/{refundId}", new[]
        {
            new KeyValuePair<string, string>("id", refundId.ToString())
        });
        approve.EnsureSuccessStatusCode();

        var approved = await _fixture.Factory.LatestRefundAsync(invoiceId);
        Assert.Equal(RefundStatus.Approved, approved!.Status);
        Assert.False(approved.PaidFromFund);
        // The requester's custody paid the refund; the approver's custody is untouched.
        Assert.Equal(0m, await _fixture.Factory.CustodyBalanceAsync(collectorId));
        Assert.Equal(adminCustodyBefore, await _fixture.Factory.CustodyBalanceAsync(adminId));
        Assert.Equal(0m, (await _fixture.Factory.GetInvoiceAsync(invoiceId)).PaidAmount);
    }

    /// <summary>
    /// Two operations must not claim the same custody money. While a 20,000 refund is pending
    /// approval it is a claim against the requester's 20,000 custody, so the requester cannot also
    /// hand over 20,000 — otherwise approving the refund would drive the custody negative.
    /// </summary>
    [Fact]
    public async Task A_pending_refund_reserves_the_custody_so_a_handover_cannot_over_claim_it()
    {
        var invoiceId = await _fixture.Factory.CreateInvoiceAsync(20_000m);
        var collector = await CreateUserWithRoleAsync(new[]
        {
            AdminPermissions.ManagePayments, AdminPermissions.ManageRefunds,
            AdminPermissions.ViewCustody, AdminPermissions.ApproveCustody
        });
        var client = await SignInAsync(collector.Username, collector.Password);
        var collectorId = await _fixture.Factory.UserIdAsync(collector.Username);

        await client.PostFormAsync($"/Payments/Add?invoiceId={invoiceId}", "/Payments/Add", new[]
        {
            new KeyValuePair<string, string>("InvoiceId", invoiceId.ToString()),
            new KeyValuePair<string, string>("Amount", "20000"),
            new KeyValuePair<string, string>("PaymentMethod", "Cash")
        });
        Assert.Equal(20_000m, await _fixture.Factory.CustodyBalanceAsync(collectorId));

        // A 20,000 refund waits for approval, reserving the whole custody.
        await client.PostFormAsync($"/Refunds/Create?invoiceId={invoiceId}", "/Refunds/Create", new[]
        {
            new KeyValuePair<string, string>("invoiceId", invoiceId.ToString()),
            new KeyValuePair<string, string>("amount", "20000"),
            new KeyValuePair<string, string>("reason", "انسحاب المتدرب"),
            new KeyValuePair<string, string>("refundMethod", "Cash")
        });
        Assert.Equal(RefundStatus.PendingApproval, (await _fixture.Factory.LatestRefundAsync(invoiceId))!.Status);

        // Handing over the same 20,000 must be refused: it is already claimed by the pending refund.
        var handover = await client.PostFormAsync("/Custody", "/Custody/RequestHandover", new[]
        {
            new KeyValuePair<string, string>("amount", "20000"),
            new KeyValuePair<string, string>("note", "توريد كامل العهدة")
        });
        handover.EnsureSuccessStatusCode();
        Assert.Null(await _fixture.Factory.LatestHandoverStatusAsync(collectorId));

        // The refund can still be approved, and the custody lands exactly at zero — never negative.
        var refundId = (await _fixture.Factory.LatestRefundAsync(invoiceId))!.RefundId;
        var admin = await SignInAdminAsync();
        await admin.PostFormAsync("/Refunds", $"/Refunds/Approve/{refundId}", new[]
        {
            new KeyValuePair<string, string>("id", refundId.ToString())
        });
        Assert.Equal(RefundStatus.Approved, (await _fixture.Factory.LatestRefundAsync(invoiceId))!.Status);
        Assert.Equal(0m, await _fixture.Factory.CustodyBalanceAsync(collectorId));
    }

    /// <summary>
    /// The reverse order of the race: a handover request also reserves the custody, so a refund
    /// cannot claim money that a pending handover already set aside.
    /// </summary>
    [Fact]
    public async Task A_pending_handover_reserves_the_custody_so_a_refund_cannot_over_claim_it()
    {
        var invoiceId = await _fixture.Factory.CreateInvoiceAsync(20_000m);
        var collector = await CreateUserWithRoleAsync(new[]
        {
            AdminPermissions.ManagePayments, AdminPermissions.ManageRefunds,
            AdminPermissions.ViewCustody, AdminPermissions.ApproveCustody
        });
        var client = await SignInAsync(collector.Username, collector.Password);
        var collectorId = await _fixture.Factory.UserIdAsync(collector.Username);

        await client.PostFormAsync($"/Payments/Add?invoiceId={invoiceId}", "/Payments/Add", new[]
        {
            new KeyValuePair<string, string>("InvoiceId", invoiceId.ToString()),
            new KeyValuePair<string, string>("Amount", "20000"),
            new KeyValuePair<string, string>("PaymentMethod", "Cash")
        });

        // Hand over the whole 20,000 first; it now reserves the custody while pending.
        await client.PostFormAsync("/Custody", "/Custody/RequestHandover", new[]
        {
            new KeyValuePair<string, string>("amount", "20000"),
            new KeyValuePair<string, string>("note", "توريد كامل العهدة")
        });
        Assert.Equal(CustodyHandoverStatus.Pending, await _fixture.Factory.LatestHandoverStatusAsync(collectorId));

        // A refund that would dip into the reserved money must be refused at creation.
        var refund = await client.PostFormAsync($"/Refunds/Create?invoiceId={invoiceId}", "/Refunds/Create", new[]
        {
            new KeyValuePair<string, string>("invoiceId", invoiceId.ToString()),
            new KeyValuePair<string, string>("amount", "20000"),
            new KeyValuePair<string, string>("reason", "انسحاب المتدرب"),
            new KeyValuePair<string, string>("refundMethod", "Cash")
        });
        refund.EnsureSuccessStatusCode();
        Assert.Null(await _fixture.Factory.LatestRefundAsync(invoiceId));
        // The custody is unchanged and still fully reserved for the handover.
        Assert.Equal(20_000m, await _fixture.Factory.CustodyBalanceAsync(collectorId));
    }

    /// <summary>
    /// The reported scenario: an employee holds 22,000 of custody, hands over 2,000 to the fund, then
    /// refunds 20,000. Every step must succeed and the custody must land exactly at zero — never
    /// negative — with the fund receiving exactly the 2,000 that was handed over.
    /// </summary>
    [Fact]
    public async Task Scenario_custody_22000_handover_2000_then_refund_20000_settles_to_zero()
    {
        var invoiceId = await _fixture.Factory.CreateInvoiceAsync(22_000m);
        var admin = await SignInAdminAsync();
        var collector = await CreateUserWithRoleAsync(new[]
        {
            AdminPermissions.ManagePayments, AdminPermissions.ManageRefunds, AdminPermissions.ViewCustody
        });
        var client = await SignInAsync(collector.Username, collector.Password);
        var collectorId = await _fixture.Factory.UserIdAsync(collector.Username);
        var fundBefore = await _fixture.Factory.MainFundBalanceAsync();

        // The collector records the full 22,000 into their custody.
        await client.PostFormAsync($"/Payments/Add?invoiceId={invoiceId}", "/Payments/Add", new[]
        {
            new KeyValuePair<string, string>("InvoiceId", invoiceId.ToString()),
            new KeyValuePair<string, string>("Amount", "22000"),
            new KeyValuePair<string, string>("PaymentMethod", "Cash")
        });
        Assert.Equal(22_000m, await _fixture.Factory.CustodyBalanceAsync(collectorId));

        // They hand over 2,000 to the main fund, which the SuperAdmin approves.
        await client.PostFormAsync("/Custody", "/Custody/RequestHandover", new[]
        {
            new KeyValuePair<string, string>("amount", "2000"),
            new KeyValuePair<string, string>("note", "توريد جزئي")
        });
        var handoverId = await _fixture.Factory.LatestHandoverIdAsync(collectorId);
        await admin.PostFormAsync("/Custody", $"/Custody/Approve/{handoverId}", new[]
        {
            new KeyValuePair<string, string>("id", handoverId.ToString())
        });
        Assert.Equal(20_000m, await _fixture.Factory.CustodyBalanceAsync(collectorId));
        Assert.Equal(2_000m, await _fixture.Factory.MainFundBalanceAsync() - fundBefore);

        // A 20,000 refund is above the 500 ceiling, so it waits; the SuperAdmin approves it. The
        // remaining 20,000 of custody covers it exactly and it debits the requester, not the approver.
        await client.PostFormAsync($"/Refunds/Create?invoiceId={invoiceId}", "/Refunds/Create", new[]
        {
            new KeyValuePair<string, string>("invoiceId", invoiceId.ToString()),
            new KeyValuePair<string, string>("amount", "20000"),
            new KeyValuePair<string, string>("reason", "انسحاب المتدرب"),
            new KeyValuePair<string, string>("refundMethod", "Cash")
        });
        var refundId = (await _fixture.Factory.LatestRefundAsync(invoiceId))!.RefundId;
        var approve = await admin.PostFormAsync("/Refunds", $"/Refunds/Approve/{refundId}", new[]
        {
            new KeyValuePair<string, string>("id", refundId.ToString())
        });
        approve.EnsureSuccessStatusCode();

        Assert.Equal(RefundStatus.Approved, (await _fixture.Factory.LatestRefundAsync(invoiceId))!.Status);
        Assert.Equal(0m, await _fixture.Factory.CustodyBalanceAsync(collectorId));
        // The trainee paid a net 22,000 − 20,000 refund = 2,000, which matches the fund's 2,000.
        Assert.Equal(2_000m, (await _fixture.Factory.GetInvoiceAsync(invoiceId)).PaidAmount);
        // The fund holds exactly the handed-over 2,000 — the refund did not touch it.
        Assert.Equal(2_000m, await _fixture.Factory.MainFundBalanceAsync() - fundBefore);
    }

    // ===== Financial system settings: automation + handover cap =====

    /// <summary>
    /// The settings page exposes the three new controls and a save round-trips each one, so an
    /// administrator can turn refund auto-approval and handover auto-approval on and cap the number of
    /// open handovers per employee.
    /// </summary>
    [Fact]
    public async Task Finance_settings_expose_and_save_the_automation_controls()
    {
        var admin = await SignInAdminAsync();

        var html = await admin.GetStringAsync("/FinanceSettings");
        Assert.Contains("SaveRefundAutoApproval", html);
        Assert.Contains("SaveHandoverAutoApproval", html);
        Assert.Contains("SaveMaxOpenHandovers", html);
        try
        {
            foreach (var (action, field, value) in new[]
            {
                ("SaveRefundAutoApproval", "refundAutoApproval", "true"),
                ("SaveHandoverAutoApproval", "handoverAutoApproval", "true"),
                ("SaveMaxOpenHandovers", "maxOpenHandovers", "3")
            })
            {
                var response = await admin.PostFormAsync("/FinanceSettings", $"/FinanceSettings/{action}", new[]
                {
                    new KeyValuePair<string, string>(field, value)
                });
                response.EnsureSuccessStatusCode();
            }

            Assert.Equal("true", await SettingAsync(SystemSettingsService.RefundAutoApprovalKey));
            Assert.Equal("true", await SettingAsync(SystemSettingsService.HandoverAutoApprovalKey));
            Assert.Equal("3", await SettingAsync(SystemSettingsService.MaxOpenHandoversPerEmployeeKey));
        }
        finally
        {
            await ResetAutomationSettingsAsync();
        }
    }

    /// <summary>
    /// With refund auto-approval on, a refund that would otherwise wait for approval applies at once:
    /// no pending row is left and the custody moves immediately.
    /// </summary>
    [Fact]
    public async Task Refund_auto_approval_applies_a_large_refund_immediately()
    {
        var invoiceId = await _fixture.Factory.CreateInvoiceAsync(20_000m);
        var admin = await SignInAdminAsync();
        var collector = await CreateUserWithRoleAsync(new[]
        {
            AdminPermissions.ManagePayments, AdminPermissions.ManageRefunds
        });
        var collectorClient = await SignInAsync(collector.Username, collector.Password);
        var collectorId = await _fixture.Factory.UserIdAsync(collector.Username);

        try
        {
            // Turn the ceiling gate off, then refund well above the 500 ceiling.
            await admin.PostFormAsync("/FinanceSettings", "/FinanceSettings/SaveRefundAutoApproval", new[]
            {
                new KeyValuePair<string, string>("refundAutoApproval", "true")
            });
            await collectorClient.PostFormAsync($"/Payments/Add?invoiceId={invoiceId}", "/Payments/Add", new[]
            {
                new KeyValuePair<string, string>("InvoiceId", invoiceId.ToString()),
                new KeyValuePair<string, string>("Amount", "20000"),
                new KeyValuePair<string, string>("PaymentMethod", "Cash")
            });
            Assert.Equal(20_000m, await _fixture.Factory.CustodyBalanceAsync(collectorId));

            await collectorClient.PostFormAsync($"/Refunds/Create?invoiceId={invoiceId}", "/Refunds/Create", new[]
            {
                new KeyValuePair<string, string>("invoiceId", invoiceId.ToString()),
                new KeyValuePair<string, string>("amount", "20000"),
                new KeyValuePair<string, string>("reason", "انسحاب المتدرب"),
                new KeyValuePair<string, string>("refundMethod", "Cash")
            });

            var refund = await _fixture.Factory.LatestRefundAsync(invoiceId);
            Assert.NotNull(refund);
            Assert.Equal(RefundStatus.Approved, refund!.Status);
            Assert.Equal(0m, await _fixture.Factory.CustodyBalanceAsync(collectorId));
            Assert.Equal(0m, (await _fixture.Factory.GetInvoiceAsync(invoiceId)).PaidAmount);
        }
        finally
        {
            await ResetAutomationSettingsAsync();
        }
    }

    /// <summary>
    /// A refund that waits for approval raises one <c>RefundRequest</c> inbox task per eligible
    /// approver, carrying the trainee, course, amount and reason. An auto-approved refund moves the
    /// money at once and never creates a review task.
    /// </summary>
    [Fact]
    public async Task A_pending_refund_notifies_an_approver_and_auto_approved_refunds_do_not()
    {
        var admin = await SignInAdminAsync();
        var approver = await CreateUserWithRoleAsync(new[] { AdminPermissions.ApproveExemptions });
        var approverId = await _fixture.Factory.UserIdAsync(approver.Username);
        var collector = await CreateUserWithRoleAsync(new[]
        {
            AdminPermissions.ManagePayments, AdminPermissions.ManageRefunds
        });
        var collectorClient = await SignInAsync(collector.Username, collector.Password);

        // A 20,000 refund on a 20,000 collection is above the default ceiling, so it waits for approval.
        var pendingInvoiceId = await _fixture.Factory.CreateInvoiceAsync(20_000m);
        await collectorClient.PostFormAsync($"/Payments/Add?invoiceId={pendingInvoiceId}", "/Payments/Add", new[]
        {
            new KeyValuePair<string, string>("InvoiceId", pendingInvoiceId.ToString()),
            new KeyValuePair<string, string>("Amount", "20000"),
            new KeyValuePair<string, string>("PaymentMethod", "Cash")
        });
        await collectorClient.PostFormAsync($"/Refunds/Create?invoiceId={pendingInvoiceId}", "/Refunds/Create", new[]
        {
            new KeyValuePair<string, string>("invoiceId", pendingInvoiceId.ToString()),
            new KeyValuePair<string, string>("amount", "20000"),
            new KeyValuePair<string, string>("reason", "انسحاب المتدرب"),
            new KeyValuePair<string, string>("refundMethod", "Cash")
        });

        var pendingRefund = await _fixture.Factory.LatestRefundAsync(pendingInvoiceId);
        Assert.NotNull(pendingRefund);
        Assert.Equal(RefundStatus.PendingApproval, pendingRefund!.Status);

        var task = await _fixture.Factory.WithDbAsync(db => db.StaffTasks.AsNoTracking()
            .FirstOrDefaultAsync(t => t.UserId == approverId
                && t.Type == StaffTaskTypes.RefundRequest
                && t.EntityType == nameof(Refund)
                && t.EntityId == pendingRefund.RefundId));
        Assert.NotNull(task);
        Assert.Equal("طلب استرداد بانتظار الاعتماد", task!.Title);
        Assert.Contains("انسحاب المتدرب", task.Body);
        Assert.Equal("/Refunds", task.Url);
        Assert.Equal(ContentPriorities.High, task.Priority);

        // With auto-approval on, the same-size refund applies immediately and leaves no task.
        var autoInvoiceId = await _fixture.Factory.CreateInvoiceAsync(20_000m);
        try
        {
            await admin.PostFormAsync("/FinanceSettings", "/FinanceSettings/SaveRefundAutoApproval", new[]
            {
                new KeyValuePair<string, string>("refundAutoApproval", "true")
            });
            await collectorClient.PostFormAsync($"/Payments/Add?invoiceId={autoInvoiceId}", "/Payments/Add", new[]
            {
                new KeyValuePair<string, string>("InvoiceId", autoInvoiceId.ToString()),
                new KeyValuePair<string, string>("Amount", "20000"),
                new KeyValuePair<string, string>("PaymentMethod", "Cash")
            });
            await collectorClient.PostFormAsync($"/Refunds/Create?invoiceId={autoInvoiceId}", "/Refunds/Create", new[]
            {
                new KeyValuePair<string, string>("invoiceId", autoInvoiceId.ToString()),
                new KeyValuePair<string, string>("amount", "20000"),
                new KeyValuePair<string, string>("reason", "انسحاب المتدرب"),
                new KeyValuePair<string, string>("refundMethod", "Cash")
            });

            var autoRefund = await _fixture.Factory.LatestRefundAsync(autoInvoiceId);
            Assert.NotNull(autoRefund);
            Assert.Equal(RefundStatus.Approved, autoRefund!.Status);
            Assert.Equal(0, await _fixture.Factory.WithDbAsync(db => db.StaffTasks
                .CountAsync(t => t.Type == StaffTaskTypes.RefundRequest && t.EntityId == autoRefund.RefundId)));
        }
        finally
        {
            await ResetAutomationSettingsAsync();
        }
    }

    /// <summary>
    /// With handover auto-approval on, a handover request settles at once: the custody is debited and
    /// the main fund credited without a separate approval step.
    /// </summary>
    [Fact]
    public async Task Handover_auto_approval_settles_the_request_immediately()
    {
        var invoiceId = await _fixture.Factory.CreateInvoiceAsync();
        var admin = await SignInAdminAsync();
        var collector = await CreateUserWithRoleAsync(new[]
        {
            AdminPermissions.ManagePayments, AdminPermissions.ViewCustody
        });
        var collectorClient = await SignInAsync(collector.Username, collector.Password);
        var collectorId = await _fixture.Factory.UserIdAsync(collector.Username);
        var fundBefore = await _fixture.Factory.MainFundBalanceAsync();

        try
        {
            await admin.PostFormAsync("/FinanceSettings", "/FinanceSettings/SaveHandoverAutoApproval", new[]
            {
                new KeyValuePair<string, string>("handoverAutoApproval", "true")
            });
            await collectorClient.PostFormAsync($"/Payments/Add?invoiceId={invoiceId}", "/Payments/Add", new[]
            {
                new KeyValuePair<string, string>("InvoiceId", invoiceId.ToString()),
                new KeyValuePair<string, string>("Amount", "400"),
                new KeyValuePair<string, string>("PaymentMethod", "Cash")
            });

            var response = await collectorClient.PostFormAsync("/Custody", "/Custody/RequestHandover", new[]
            {
                new KeyValuePair<string, string>("amount", "400"),
                new KeyValuePair<string, string>("note", "توريد تلقائي")
            });
            response.EnsureSuccessStatusCode();

            // It was approved on the spot: no request is left pending.
            Assert.Equal(CustodyHandoverStatus.Approved, await _fixture.Factory.LatestHandoverStatusAsync(collectorId));
            Assert.Equal(0, await _fixture.Factory.PendingHandoverCountAsync(collectorId));
            Assert.Equal(0m, await _fixture.Factory.CustodyBalanceAsync(collectorId));
            Assert.Equal(400m, await _fixture.Factory.MainFundBalanceAsync() - fundBefore);
        }
        finally
        {
            await ResetAutomationSettingsAsync();
        }
    }

    /// <summary>
    /// The handover cap is enforced: with a cap of 1, a second open request is refused while the first
    /// is still pending.
    /// </summary>
    [Fact]
    public async Task The_handover_cap_limits_open_requests_per_employee()
    {
        var invoiceId = await _fixture.Factory.CreateInvoiceAsync();
        var admin = await SignInAdminAsync();
        var adminId = await _fixture.Factory.AdminUserIdAsync();

        await admin.PostFormAsync($"/Payments/Add?invoiceId={invoiceId}", "/Payments/Add", new[]
        {
            new KeyValuePair<string, string>("InvoiceId", invoiceId.ToString()),
            new KeyValuePair<string, string>("Amount", "500"),
            new KeyValuePair<string, string>("PaymentMethod", "Cash")
        });

        // First request is accepted and stays pending.
        await admin.PostFormAsync("/Custody", "/Custody/RequestHandover", new[]
        {
            new KeyValuePair<string, string>("amount", "100"),
            new KeyValuePair<string, string>("note", "أول طلب")
        });
        Assert.Equal(1, await _fixture.Factory.PendingHandoverCountAsync(adminId));

        // A second request is refused while the first is open (default cap 1).
        await admin.PostFormAsync("/Custody", "/Custody/RequestHandover", new[]
        {
            new KeyValuePair<string, string>("amount", "100"),
            new KeyValuePair<string, string>("note", "ثاني طلب")
        });
        Assert.Equal(1, await _fixture.Factory.PendingHandoverCountAsync(adminId));

        // Leave no pending request behind: it would keep reserving the admin's custody for later tests.
        await _fixture.Factory.ClearPendingHandoversAsync(adminId);
    }

    [Fact]
    public async Task A_full_refund_approved_with_cancel_cancels_the_enrollment_application_and_invoice()
    {
        var scenario = await CreatePendingRefundAsync();

        var result = await ApprovePendingRefundAsync(scenario.RefundId, "cancel");
        Assert.True(result.Success, result.Message);

        var state = await ReadRefundStateAsync(scenario);
        Assert.Equal(EnrollmentStatuses.Cancelled, state.Enrollment.Status);
        Assert.NotNull(state.Enrollment.WithdrawnAt);
        Assert.Equal(ApplicationStages.Cancelled, state.App.Stage);
        Assert.Equal("Cancelled", state.Invoice.Status);
        Assert.NotNull(state.Invoice.CancelledAt);
        Assert.Equal(0m, state.Invoice.PaidAmount);
        Assert.Equal(RefundStatus.Approved, state.Request.Status);
    }

    [Fact]
    public async Task A_full_refund_approved_with_hold_or_no_outcome_returns_the_enrollment_to_pending_payment()
    {
        foreach (var outcome in new[] { "hold", null })
        {
            var scenario = await CreatePendingRefundAsync(holdHours: 24);

            var startedAt = DateTime.Now;
            var result = await ApprovePendingRefundAsync(scenario.RefundId, outcome);
            Assert.True(result.Success, result.Message);

            var state = await ReadRefundStateAsync(scenario);
            Assert.Equal(EnrollmentStatuses.PendingPayment, state.Enrollment.Status);
            Assert.Null(state.Enrollment.AcceptedDate);
            Assert.Equal(ApplicationStages.Approved, state.App.Stage);
            Assert.NotNull(state.App.SeatHeldUntil);
            Assert.InRange(state.App.SeatHeldUntil!.Value,
                startedAt.AddHours(23), DateTime.Now.AddHours(25));
            Assert.Equal("Unpaid", state.Invoice.Status);
        }
    }

    [Fact]
    public async Task A_partial_refund_holds_under_full_payment_but_keeps_the_enrollment_under_any_payment()
    {
        var fullPayment = await CreatePendingRefundAsync(
            paid: 500m, refundAmount: 200m, policy: PaymentPolicies.FullPayment);
        var fullResult = await ApprovePendingRefundAsync(fullPayment.RefundId, "hold");
        Assert.True(fullResult.Success, fullResult.Message);

        var fullState = await ReadRefundStateAsync(fullPayment);
        Assert.Equal(EnrollmentStatuses.PendingPayment, fullState.Enrollment.Status);
        Assert.Equal(ApplicationStages.Approved, fullState.App.Stage);
        Assert.NotNull(fullState.App.SeatHeldUntil);
        Assert.Equal(300m, fullState.Invoice.PaidAmount);

        var anyPayment = await CreatePendingRefundAsync(
            paid: 500m, refundAmount: 200m, policy: PaymentPolicies.AnyPayment);
        var anyResult = await ApprovePendingRefundAsync(anyPayment.RefundId, "hold");
        Assert.True(anyResult.Success, anyResult.Message);

        var anyState = await ReadRefundStateAsync(anyPayment);
        Assert.Equal(EnrollmentStatuses.Accepted, anyState.Enrollment.Status);
        Assert.Equal(ApplicationStages.Enrolled, anyState.App.Stage);
        Assert.Null(anyState.App.SeatHeldUntil);
        Assert.Equal(300m, anyState.Invoice.PaidAmount);
    }

    [Fact]
    public async Task Approving_a_pending_refund_is_refused_while_the_financial_period_is_locked()
    {
        var scenario = await CreatePendingRefundAsync();

        try
        {
            using (var scope = _fixture.Factory.Services.CreateScope())
                await scope.ServiceProvider.GetRequiredService<PeriodLockService>()
                    .LockAsync(DateTime.Today, "اختبار قفل الفترة", "test");

            var result = await ApprovePendingRefundAsync(scenario.RefundId, "cancel");
            Assert.False(result.Success);
            Assert.False(string.IsNullOrWhiteSpace(result.Message));

            var state = await ReadRefundStateAsync(scenario);
            Assert.Equal(RefundStatus.PendingApproval, state.Request.Status);
            Assert.Equal(500m, state.Invoice.PaidAmount);
            Assert.Equal(EnrollmentStatuses.Accepted, state.Enrollment.Status);
        }
        finally
        {
            using var scope = _fixture.Factory.Services.CreateScope();
            await scope.ServiceProvider.GetRequiredService<PeriodLockService>()
                .ReopenAsync("test", "cleanup");
        }
    }

    [Fact]
    public async Task A_pending_refund_older_than_seven_days_expires_and_unblocks_certificate_eligibility()
    {
        var scenario = await CreatePendingRefundAsync(
            enrollmentStatus: EnrollmentStatuses.Completed,
            batchStatus: BatchStatuses.Completed,
            refundCreatedAt: DateTime.Now.AddDays(-8));

        var blocked = await EvaluateCertificateEligibilityAsync(scenario.EnrollmentId);
        Assert.Equal(CertificateEligibilityCode.PendingRefund, blocked.Code);

        var expired = await RunRefundExpirySweepAsync();
        Assert.True(expired >= 1);

        var state = await ReadRefundStateAsync(scenario);
        Assert.Equal(RefundStatus.Expired, state.Request.Status);
        Assert.NotNull(state.Request.ClosedAt);
        Assert.Equal("system", state.Request.ClosedBy);
        Assert.Equal(500m, state.Invoice.PaidAmount);

        var eligible = await EvaluateCertificateEligibilityAsync(scenario.EnrollmentId);
        Assert.True(eligible.Eligible);
    }

    [Fact]
    public async Task An_approve_refunds_holder_can_cancel_someone_elses_pending_refund_but_a_plain_user_cannot()
    {
        var requester = await _fixture.Factory.CreateStaffUserAsync("refundreq", Array.Empty<string>());
        var colleague = await _fixture.Factory.CreateStaffUserAsync("refundcol", Array.Empty<string>());
        var adminId = await _fixture.Factory.AdminUserIdAsync();
        var scenario = await CreatePendingRefundAsync(requesterUserId: requester.UserId);

        using (var scope = _fixture.Factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ECertDbContext>();
            var finance = scope.ServiceProvider.GetRequiredService<FinancialService>();
            var refund = await db.Refunds.FirstAsync(r => r.RefundId == scenario.RefundId);

            var denied = await finance.CancelRefundAsync(refund, colleague.UserId, "colleague",
                canCancelAny: false);
            Assert.False(denied.Success);
        }

        Assert.Equal(1, await _fixture.Factory.WithDbAsync(db =>
            db.Refunds.CountAsync(r => r.RefundId == scenario.RefundId)));

        using (var scope = _fixture.Factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ECertDbContext>();
            var finance = scope.ServiceProvider.GetRequiredService<FinancialService>();
            var refund = await db.Refunds.FirstAsync(r => r.RefundId == scenario.RefundId);

            var allowed = await finance.CancelRefundAsync(refund, adminId, "admin", canCancelAny: true);
            Assert.True(allowed.Success, allowed.Message);
        }

        Assert.Equal(0, await _fixture.Factory.WithDbAsync(db =>
            db.Refunds.CountAsync(r => r.RefundId == scenario.RefundId)));
    }

    [Fact]
    public async Task A_full_refund_on_a_certified_enrollment_creates_a_review_task_and_keeps_the_certificate_valid()
    {
        var scenario = await CreatePendingRefundAsync(withCertificate: true);

        var result = await ApprovePendingRefundAsync(scenario.RefundId, "cancel");
        Assert.True(result.Success, result.Message);

        var state = await _fixture.Factory.WithDbAsync(async db => new
        {
            Certificate = await db.Certificates.AsNoTracking()
                .FirstAsync(c => c.RegistrationId == scenario.EnrollmentId),
            ReviewTasks = await db.StaffTasks.AsNoTracking()
                .Where(t => t.Type == StaffTaskTypes.RefundCertificateReview
                    && t.EntityType == nameof(Refund)
                    && t.EntityId == scenario.RefundId)
                .ToListAsync(),
            Notifications = await db.Notifications.AsNoTracking()
                .Where(n => n.StudentId == scenario.StudentId
                    && n.NotificationType == NotificationTypes.RefundIssued)
                .ToListAsync()
        });

        Assert.Equal("Valid", state.Certificate.Status);
        Assert.Null(state.Certificate.RevokedAt);
        Assert.NotEmpty(state.ReviewTasks);
        Assert.All(state.ReviewTasks, task => Assert.Equal(StaffTaskStatuses.Unread, task.Status));

        var notification = Assert.Single(state.Notifications);
        Assert.Equal(NotificationChannels.WhatsApp, notification.Channel);
        Assert.Contains("استرداد", notification.Message);
    }

    /// <summary>
    /// Builds a real application → enrollment → invoice → pending refund chain through the workflow
    /// service, then moves the invoice and enrollment into the state the scenario needs. The refund is
    /// paid out of the requester's custody, so that custody is given cover.
    /// </summary>
    private async Task<RefundScenario> CreatePendingRefundAsync(
        decimal price = 500m,
        decimal paid = 500m,
        decimal refundAmount = 500m,
        string policy = PaymentPolicies.AnyPayment,
        int holdHours = 24,
        string enrollmentStatus = EnrollmentStatuses.Accepted,
        string applicationStage = ApplicationStages.Enrolled,
        string batchStatus = BatchStatuses.Open,
        bool withCertificate = false,
        bool verifiedStudent = true,
        DateTime? refundCreatedAt = null,
        int? requesterUserId = null)
    {
        var courseId = await _fixture.Factory.CreateCourseAsync($"دورة استرداد {Guid.NewGuid():N}"[..30]);

        var batchId = await _fixture.Factory.WithDbAsync(async db =>
        {
            var batch = new CourseBatch
            {
                CourseId = courseId,
                BatchCode = $"B-{Guid.NewGuid():N}"[..12],
                Name = "دفعة استرداد",
                Capacity = 10,
                Status = BatchStatuses.Open,
                DeliveryMode = DeliveryModes.InPerson,
                Price = price,
                SeatHoldHours = holdHours,
                PaymentPolicy = policy,
                StartDate = DateTime.Today.AddDays(30),
                CreatedAt = DateTime.Now
            };
            db.CourseBatches.Add(batch);
            await db.SaveChangesAsync();
            return batch.BatchId;
        });

        var phone = $"077{Random.Shared.Next(1000000, 9999999)}";
        int applicationId;
        int enrollmentId;
        using (var scope = _fixture.Factory.Services.CreateScope())
        {
            var workflow = scope.ServiceProvider.GetRequiredService<EnrollmentWorkflowService>();
            var application = await workflow.SubmitAsync(new ApplicationSubmission
            {
                Profile = new StudentProfile
                {
                    FullNameArabic = "طالب استرداد",
                    FullNameEnglish = "Refund Student",
                    Gender = "Male",
                    Phone = phone,
                    Email = $"refund-{Guid.NewGuid():N}@example.com"
                },
                BatchId = batchId
            });
            applicationId = application.ApplicationId;

            var approved = await workflow.ApproveAsync(applicationId, "test");
            Assert.NotNull(approved.EnrollmentId);
            enrollmentId = approved.EnrollmentId!.Value;
        }

        var requester = requesterUserId ?? await _fixture.Factory.AdminUserIdAsync();

        return await _fixture.Factory.WithDbAsync(async db =>
        {
            var enrollment = await db.Registrations.Include(r => r.Invoice)
                .FirstAsync(r => r.RegistrationId == enrollmentId);
            var invoice = enrollment.Invoice!;
            var application = await db.Applications.FirstAsync(a => a.ApplicationId == applicationId);
            var student = await db.Students.FirstAsync(s => s.StudentId == enrollment.StudentId!.Value);
            var batch = await db.CourseBatches.FirstAsync(b => b.BatchId == batchId);

            batch.Status = batchStatus;
            enrollment.Status = enrollmentStatus;
            if (enrollmentStatus == EnrollmentStatuses.Accepted) enrollment.AcceptedDate = DateTime.Now;

            application.Stage = applicationStage;
            if (applicationStage == ApplicationStages.Enrolled) application.SeatHeldUntil = null;

            if (verifiedStudent) student.PhoneVerifiedAt = DateTime.Now;

            if (paid > 0)
            {
                db.Payments.Add(new Payment
                {
                    InvoiceId = invoice.InvoiceId,
                    Amount = paid,
                    PaymentMethod = "Cash",
                    PaymentDate = DateTime.Now,
                    RecordedBy = "seed",
                    CreatedAt = DateTime.Now
                });
            }

            invoice.PaidAmount = paid;
            invoice.Status = paid >= invoice.TotalAmount ? "Paid" : paid > 0 ? "PartiallyPaid" : "Unpaid";

            var refund = new Refund
            {
                InvoiceId = invoice.InvoiceId,
                RegistrationId = enrollment.RegistrationId,
                Amount = refundAmount,
                Reason = "طلب استرداد اختباري",
                RefundMethod = "Cash",
                RefundDate = DateTime.Now,
                RefundedBy = "requester",
                RequestedByUserId = requester,
                Status = RefundStatus.PendingApproval,
                CreatedAt = refundCreatedAt ?? DateTime.Now
            };
            db.Refunds.Add(refund);

            if (withCertificate)
            {
                db.Certificates.Add(new Certificate
                {
                    CertificateNumber = $"CERT-{Guid.NewGuid():N}"[..20],
                    PublicId = Guid.NewGuid().ToString("N"),
                    RegistrationId = enrollment.RegistrationId,
                    BatchId = batchId,
                    TraineeName = student.FullName,
                    CourseName = "دورة استرداد",
                    IssueDate = DateTime.Now,
                    IssuedBy = "seed",
                    VerificationCode = Guid.NewGuid().ToString("N")[..12],
                    Status = "Valid",
                    Source = "New",
                    CreatedAt = DateTime.Now
                });
            }

            db.CustodyEntries.Add(new CustodyEntry
            {
                UserId = requester,
                Amount = Math.Max(paid, refundAmount) + 100m,
                EntryType = CustodyEntryTypes.Collection,
                Note = "عهدة اختبار",
                CreatedBy = "seed",
                CreatedAt = DateTime.Now
            });

            await db.SaveChangesAsync();

            return new RefundScenario(student.StudentId, enrollment.RegistrationId, applicationId,
                invoice.InvoiceId, refund.RefundId, requester);
        });
    }

    private async Task<RefundResult> ApprovePendingRefundAsync(int refundId, string? enrollmentOutcome)
    {
        var approverId = await _fixture.Factory.AdminUserIdAsync();
        using var scope = _fixture.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ECertDbContext>();
        var finance = scope.ServiceProvider.GetRequiredService<FinancialService>();
        var refund = await db.Refunds.FirstAsync(r => r.RefundId == refundId);
        return await finance.ApproveRefundAsync(refund, approverId, "admin", enrollmentOutcome);
    }

    private Task<RefundState> ReadRefundStateAsync(RefundScenario scenario) =>
        _fixture.Factory.WithDbAsync(async db => new RefundState(
            await db.Registrations.AsNoTracking()
                .FirstAsync(r => r.RegistrationId == scenario.EnrollmentId),
            await db.Applications.AsNoTracking()
                .FirstAsync(a => a.ApplicationId == scenario.ApplicationId),
            await db.Invoices.AsNoTracking()
                .FirstAsync(i => i.InvoiceId == scenario.InvoiceId),
            await db.Refunds.AsNoTracking()
                .FirstAsync(r => r.RefundId == scenario.RefundId)));

    private async Task<CertificateEligibilityResult> EvaluateCertificateEligibilityAsync(int enrollmentId)
    {
        using var scope = _fixture.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ECertDbContext>();
        var enrollment = await db.Registrations
            .Include(r => r.Course)
            .Include(r => r.Batch)
            .Include(r => r.Invoice)!.ThenInclude(i => i!.Items)
            .FirstAsync(r => r.RegistrationId == enrollmentId);
        var eligibility = scope.ServiceProvider.GetRequiredService<CertificateEligibilityService>();
        return await eligibility.EvaluateAsync(enrollment);
    }

    /// <summary>The expiry sweep is a private static step of the background service, so invoke it directly.</summary>
    private async Task<int> RunRefundExpirySweepAsync()
    {
        var method = typeof(RefundExpirySweeperService)
            .GetMethod("ExpirePendingAsync", BindingFlags.NonPublic | BindingFlags.Static);
        Assert.NotNull(method);

        using var scope = _fixture.Factory.Services.CreateScope();
        var sweep = (Task<int>)method!.Invoke(null, new object?[] { scope.ServiceProvider, CancellationToken.None })!;
        return await sweep;
    }

    private sealed record RefundScenario(
        int StudentId, int EnrollmentId, int ApplicationId, int InvoiceId, int RefundId, int RequesterId);

    private sealed record RefundState(
        Registration Enrollment, ECert.Models.Application App, Invoice Invoice, Refund Request);

    private Task<string> SettingAsync(string key) =>
        _fixture.Factory.WithDbAsync(async db =>
        {
            var setting = await Microsoft.EntityFrameworkCore.EntityFrameworkQueryableExtensions
                .FirstOrDefaultAsync(db.SiteSettings.Where(s => s.Key == key));
            return setting?.Value ?? string.Empty;
        });

    /// <summary>
    /// Restores the automation settings to their defaults. The settings live in the shared fixture
    /// database, so a test that turns one on must turn it back off or it leaks into later tests.
    /// </summary>
    private async Task ResetAutomationSettingsAsync()
    {
        await _fixture.Factory.SetSettingAsync(SystemSettingsService.RefundAutoApprovalKey, "false");
        await _fixture.Factory.SetSettingAsync(SystemSettingsService.HandoverAutoApprovalKey, "false");
        await _fixture.Factory.SetSettingAsync(SystemSettingsService.MaxOpenHandoversPerEmployeeKey, "1");
    }

    private async Task<AppClient> SignInAdminAsync()
    {
        var client = AppClient.Create(_fixture.Factory);
        var landing = await client.LoginAsync("admin", TestAppFactory.AdminPassword);
        Assert.Equal("/Dashboard", landing);
        return client;
    }

    private async Task<AppClient> SignInAsync(string username, string password)
    {
        var client = AppClient.Create(_fixture.Factory);
        var landing = await client.LoginAsync(username, password);
        Assert.Equal("/Dashboard", landing);
        return client;
    }

    private async Task<TestUser> CreateUserWithRoleAsync(IEnumerable<string> permissionNames)
    {
        var admin = await SignInAdminAsync();
        var suffix = Guid.NewGuid().ToString("N")[..8];
        var roleName = $"دور {suffix}";
        var username = $"user{suffix}";

        var permissionIds = new List<int>();
        foreach (var name in permissionNames)
            permissionIds.Add(await _fixture.Factory.PermissionIdAsync(name));

        var roleFields = new List<KeyValuePair<string, string>>
        {
            new("RoleName", roleName),
            new("Description", "دور اختبار آلي")
        };
        roleFields.AddRange(permissionIds.Select(id => new KeyValuePair<string, string>("PermissionIds", id.ToString())));

        var roleResponse = await admin.PostFormAsync("/Roles/Create", "/Roles/Create", roleFields);
        roleResponse.EnsureSuccessStatusCode();
        var roleId = await _fixture.Factory.RoleIdAsync(roleName);

        var userFields = new List<KeyValuePair<string, string>>
        {
            new("Username", username),
            new("FullName", "مستخدم اختبار"),
            new("Email", $"{username}@example.com"),
            new("Phone", "0500000000"),
            new("Password", "User@12345"),
            new("RoleId", roleId.ToString())
        };
        var userResponse = await admin.PostFormAsync("/Users/Create", "/Users/Create", userFields);
        userResponse.EnsureSuccessStatusCode();

        return new TestUser(username, "User@12345");
    }

    private sealed record TestUser(string Username, string Password);
}
