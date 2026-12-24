using ECert.Models;
using ECert.Services;
using ECert.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace ECert.Tests;

/// <summary>Expenses belong to a batch (or are general), and course scope follows the batch.</summary>
[Collection(AppCollection.Name)]
public class BatchFinanceTests
{
    private readonly AppFixture _fixture;

    public BatchFinanceTests(AppFixture fixture) => _fixture = fixture;

    private async Task<(int CourseId, int BatchId, int InvoiceId)> SeedBatchAsync()
    {
        var courseId = await _fixture.Factory.CreateCourseAsync($"دورة مالية {Guid.NewGuid():N}"[..30]);
        var invoiceId = await _fixture.Factory.CreateInvoiceForCourseAsync(courseId);
        var batchId = await _fixture.Factory.WithDbAsync(async db =>
        {
            var batch = await TestAppFactory.EnsureBatchAsync(db, courseId);
            var registration = await db.Invoices.Where(i => i.InvoiceId == invoiceId)
                .Select(i => i.Registration!).FirstAsync();
            registration.BatchId = batch.BatchId;
            await db.SaveChangesAsync();
            return batch.BatchId;
        });
        return (courseId, batchId, invoiceId);
    }

    private async Task<int> SeedExpenseAsync(int? batchId, string description, string status)
    {
        var categoryId = await _fixture.Factory.CreateExpenseCategoryAsync($"بند {Guid.NewGuid():N}");
        var expenseId = await _fixture.Factory.CreateExpenseAsync(categoryId, 40m, status);
        await _fixture.Factory.WithDbAsync(async db =>
        {
            var expense = await db.Expenses.FirstAsync(e => e.ExpenseId == expenseId);
            expense.BatchId = batchId;
            expense.Description = description;
            return await db.SaveChangesAsync();
        });
        return expenseId;
    }

    private async Task<AppClient> SignInRestrictedAsync(int courseId)
    {
        var (_, username) = await _fixture.Factory.CreateStaffUserAsync("batchfin", new[]
        {
            AdminPermissions.ViewExpenses, AdminPermissions.ApproveExpenses, AdminPermissions.ViewInvoices
        });
        await _fixture.Factory.AssignCoursesAsync(username, courseId);
        var client = AppClient.Create(_fixture.Factory);
        await client.LoginAsync(username, TestAppFactory.AdminPassword);
        return client;
    }

    [Fact]
    public async Task Batch_page_shows_only_its_own_expenses()
    {
        var mine = await SeedBatchAsync();
        var other = await SeedBatchAsync();
        await SeedExpenseAsync(mine.BatchId, "مصروف-دفعتي", ExpenseStatus.Approved);
        await SeedExpenseAsync(other.BatchId, "مصروف-دفعة-أخرى", ExpenseStatus.Approved);

        var client = AppClient.Create(_fixture.Factory);
        await client.LoginAsync("admin", TestAppFactory.AdminPassword);
        var html = System.Net.WebUtility.HtmlDecode(await client.GetStringAsync($"/BatchFinance/Details/{mine.BatchId}"));

        Assert.Contains("مصروف-دفعتي", html);
        Assert.DoesNotContain("مصروف-دفعة-أخرى", html);
    }

    [Fact]
    public async Task Restricted_user_sees_neither_general_nor_foreign_expenses()
    {
        var mine = await SeedBatchAsync();
        var other = await SeedBatchAsync();
        await SeedExpenseAsync(mine.BatchId, "مسموح-للمقيد", ExpenseStatus.Approved);
        await SeedExpenseAsync(other.BatchId, "خارج-النطاق", ExpenseStatus.Approved);
        await SeedExpenseAsync(null, "عام-للمركز", ExpenseStatus.Approved);

        var client = await SignInRestrictedAsync(mine.CourseId);
        var html = System.Net.WebUtility.HtmlDecode(await client.GetStringAsync("/Expenses?pageSize=100"));

        Assert.Contains("مسموح-للمقيد", html);
        Assert.DoesNotContain("خارج-النطاق", html);
        Assert.DoesNotContain("عام-للمركز", html);
        Assert.True(await client.IsDeniedAsync($"/BatchFinance/Details/{other.BatchId}"));
    }

    [Fact]
    public async Task Restricted_approver_cannot_approve_a_general_expense()
    {
        var mine = await SeedBatchAsync();
        var general = await SeedExpenseAsync(null, "عام-معلق", ExpenseStatus.PendingApproval);
        // An in-scope pending row makes the page render the form that carries the antiforgery token.
        await SeedExpenseAsync(mine.BatchId, "دفعتي-معلق", ExpenseStatus.PendingApproval);

        var client = await SignInRestrictedAsync(mine.CourseId);
        var response = await client.PostFormAsync("/Expenses", "/Expenses/Approve", new[]
        {
            new KeyValuePair<string, string>("id", general.ToString())
        });

        Assert.True(AppClient.IsDenied(response));
        Assert.Equal(ExpenseStatus.PendingApproval, await _fixture.Factory.ExpenseStatusAsync(general));
    }
}
