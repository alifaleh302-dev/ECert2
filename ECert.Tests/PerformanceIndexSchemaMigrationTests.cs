using ECert.Services;
using ECert.Tests.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace ECert.Tests;

/// <summary>
/// Guards the pagination-driven indexes added by
/// <see cref="PerformanceIndexSchemaMigrationService"/>. The startup path must create them on the
/// real schema and stay idempotent, so a second run cannot fail a restart.
/// </summary>
[Collection(AppCollection.Name)]
public class PerformanceIndexSchemaMigrationTests
{
    private readonly AppFixture _fixture;

    public PerformanceIndexSchemaMigrationTests(AppFixture fixture) => _fixture = fixture;

    /// <summary>
    /// Every index the Wave 1 paginated screens depend on. They are created by startup already;
    /// this list is the contract, and the double call below proves re-running is harmless.
    /// </summary>
    private static readonly (string Table, string Index)[] ExpectedIndexes =
    {
        ("Applications", "IX_Applications_Stage_SubmittedAt"),
        ("Applications", "IX_Applications_CourseId_SubmittedAt"),
        ("Students", "IX_Students_Status_CreatedAt"),
        ("CourseBatches", "IX_CourseBatches_CourseId_Status_StartDate"),
        ("Registrations", "IX_Registrations_StudentId_Status"),
        ("Invoices", "IX_Invoices_Status_PaidAmount"),
        ("Refunds", "IX_Refunds_Status_RefundDate"),
        ("Expenses", "IX_Expenses_Status_ExpenseDate"),
        ("Expenses", "IX_Expenses_ExpenseCategoryId_ExpenseDate"),
        ("ContentItems", "IX_ContentItems_Status_UpdatedAt"),
        ("ContentItems", "IX_ContentItems_Type_Status"),
        ("FinancialAuditEntries", "IX_FinancialAuditEntries_ActionType_Timestamp"),
        ("FinancialAuditEntries", "IX_FinancialAuditEntries_UserName_Timestamp"),
        ("InstallmentPlans", "IX_InstallmentPlans_CreatedAt")
    };

    [Fact]
    public async Task Ensure_is_idempotent_and_creates_the_pagination_indexes()
    {
        // The host already ran EnsureAsync during startup; running it twice more must be a no-op.
        for (var run = 0; run < 2; run++)
        {
            using var scope = _fixture.Factory.Services.CreateScope();
            var migration = scope.ServiceProvider.GetRequiredService<PerformanceIndexSchemaMigrationService>();
            await migration.EnsureAsync();
        }

        foreach (var (table, index) in ExpectedIndexes)
            Assert.True(await _fixture.Factory.IndexExistsAsync(table, index), $"Missing index {index} on {table}.");
    }

    [Fact]
    public async Task Indexed_status_columns_are_bounded_varchar_not_text()
    {
        foreach (var (table, column) in new[]
                 {
                     ("Applications", "Stage"),
                     ("Students", "Status"),
                     ("CourseBatches", "Status"),
                     ("ContentItems", "Status"),
                     ("ContentItems", "Type"),
                     ("Expenses", "Status"),
                     ("Refunds", "Status"),
                     ("FinancialAuditEntries", "ActionType"),
                     ("FinancialAuditEntries", "UserName")
                 })
        {
            var dataType = Convert.ToString(await _fixture.Factory.ScalarAsync(
                "SELECT DATA_TYPE FROM INFORMATION_SCHEMA.COLUMNS WHERE TABLE_SCHEMA = DATABASE() " +
                $"AND TABLE_NAME = '{table}' AND COLUMN_NAME = '{column}'"));

            Assert.False(string.IsNullOrEmpty(dataType), $"Missing column {table}.{column}.");
            Assert.DoesNotContain("text", dataType, StringComparison.OrdinalIgnoreCase);
        }
    }

    /// <summary>
    /// An old database can still hold a paginated type column as LONGTEXT, which MySQL refuses to
    /// index. The migration must narrow it first, then create the composite index.
    /// </summary>
    [Fact]
    public async Task Legacy_text_type_column_is_narrowed_so_the_index_is_created()
    {
        await using var factory = new TestAppFactory();
        _ = factory.Services; // boots the host: schema plus every startup migration

        await factory.ExecuteRawAsync(@"
ALTER TABLE `ContentItems` DROP INDEX `IX_ContentItems_Type_Status`;
ALTER TABLE `ContentItems` MODIFY `Type` LONGTEXT NOT NULL;");

        Assert.False(await factory.IndexExistsAsync("ContentItems", "IX_ContentItems_Type_Status"));

        using (var scope = factory.Services.CreateScope())
        {
            var migration = scope.ServiceProvider.GetRequiredService<PerformanceIndexSchemaMigrationService>();
            await migration.EnsureAsync();
        }

        Assert.Equal("varchar", await factory.ScalarAsync(
            "SELECT DATA_TYPE FROM INFORMATION_SCHEMA.COLUMNS WHERE TABLE_SCHEMA = DATABASE() " +
            "AND TABLE_NAME = 'ContentItems' AND COLUMN_NAME = 'Type'"));
        Assert.True(await factory.IndexExistsAsync("ContentItems", "IX_ContentItems_Type_Status"));
    }
}
