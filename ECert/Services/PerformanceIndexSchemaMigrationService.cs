using ECert.Data;
using Microsoft.EntityFrameworkCore;

namespace ECert.Services;

/// <summary>
/// Adds the indexes the application filters and sorts by most often, plus the
/// <c>Users.MustChangePassword</c> column. The Wave 1 screens page and order their lists in SQL, so
/// the entries here follow the actual <c>WHERE</c>/<c>ORDER BY</c> clauses of those queries:
/// <list type="bullet">
///   <item>Applications: stage/course filters with <c>SubmittedAt</c> ordering.</item>
///   <item>Students: status filter with <c>CreatedAt</c> ordering.</item>
///   <item>CourseBatches: course/status filters with <c>StartDate</c> ordering.</item>
///   <item>Registrations, Invoices, Refunds, Expenses, ContentItems: status plus date/amount
///   filters used by the finance and content lists.</item>
///   <item>FinancialAuditEntries: action/user filters with <c>Timestamp</c> ordering.</item>
/// </list>
/// Indexes that already exist on the model or in an earlier migration are intentionally omitted.
/// Every statement is idempotent, so it is safe to run on each startup.
/// </summary>
public class PerformanceIndexSchemaMigrationService
{
    private readonly ECertDbContext _db;
    public PerformanceIndexSchemaMigrationService(ECertDbContext db) => _db = db;

    public async Task EnsureAsync()
    {
        await AddColumnIfMissingAsync("Users", "MustChangePassword", "TINYINT(1) NOT NULL DEFAULT 0");

        // Status/type/stage columns are mapped as unbounded strings in older schemas, which MySQL
        // stores as LONGTEXT. A LONGTEXT column cannot be used in a key without a prefix length, so
        // every index below on such a column silently failed to create. Narrow them to a bounded
        // VARCHAR, which also matches the [StringLength] annotation now declared on the models.
        foreach (var column in new[] { "Status", "PostType" })
            await NarrowTextColumnAsync("Posts", column, 40);

        foreach (var table in new[] { "Registrations", "Courses", "Invoices", "Notifications" })
            await NarrowTextColumnAsync(table, "Status", 40);

        await NarrowTextColumnAsync("Applications", "Stage", 40);
        foreach (var table in new[] { "Students", "CourseBatches", "Expenses", "Refunds", "ContentItems" })
            await NarrowTextColumnAsync(table, "Status", 40);
        await NarrowTextColumnAsync("ContentItems", "Type", 40);
        await NarrowTextColumnAsync("FinancialAuditEntries", "ActionType", 40);
        await NarrowTextColumnAsync("FinancialAuditEntries", "UserName", 150);

        // MySQL has no CREATE INDEX IF NOT EXISTS, so each index is guarded by a check
        // against information_schema before it is created.
        var indexes = new (string Table, string Name, string Columns)[]
        {
            ("Registrations", "IX_Registrations_Status_RegistrationDate", "`Status`, `RegistrationDate`"),
            ("Registrations", "IX_Registrations_CourseId_Status", "`CourseId`, `Status`"),
            // Registration lookup by student is also status-filtered (active enrollment checks).
            ("Registrations", "IX_Registrations_StudentId_Status", "`StudentId`, `Status`"),
            ("Courses", "IX_Courses_Status_CreatedAt", "`Status`, `CreatedAt`"),
            ("Courses", "IX_Courses_CategoryId", "`CategoryId`"),
            ("Invoices", "IX_Invoices_Status_CreatedAt", "`Status`, `CreatedAt`"),
            // Refund picker: status filter with PaidAmount ordering.
            ("Invoices", "IX_Invoices_Status_PaidAmount", "`Status`, `PaidAmount`"),
            ("Invoices", "IX_Invoices_RegistrationId", "`RegistrationId`"),
            ("Payments", "IX_Payments_InvoiceId", "`InvoiceId`"),
            ("AuditLogs", "IX_AuditLogs_Timestamp", "`Timestamp`"),
            ("Notifications", "IX_Notifications_Status_CreatedAt", "`Status`, `CreatedAt`"),
            ("Certificates", "IX_Certificates_RegistrationId", "`RegistrationId`"),
            // Posts are filtered by PostType (news vs posts) and ordered by Status/date; the
            // table has no IsPublished column.
            ("Posts", "IX_Posts_PostType_Status", "`PostType`, `Status`"),
            // Applications list: stage/course filters, SubmittedAt ordering. BatchId+Stage already
            // exists as IX_Applications_BatchId_Stage.
            ("Applications", "IX_Applications_Stage_SubmittedAt", "`Stage`, `SubmittedAt`"),
            ("Applications", "IX_Applications_CourseId_SubmittedAt", "`CourseId`, `SubmittedAt`"),
            // Students list hides merged rows and orders by CreatedAt.
            ("Students", "IX_Students_Status_CreatedAt", "`Status`, `CreatedAt`"),
            // Batches list: course and status filters, StartDate ordering.
            ("CourseBatches", "IX_CourseBatches_CourseId_Status_StartDate", "`CourseId`, `Status`, `StartDate`"),
            // The financial reports filter/group by date; these keep them off full scans as the
            // ledgers grow.
            ("Expenses", "IX_Expenses_ExpenseDate", "`ExpenseDate`"),
            ("Expenses", "IX_Expenses_Status_ExpenseDate", "`Status`, `ExpenseDate`"),
            ("Expenses", "IX_Expenses_ExpenseCategoryId_ExpenseDate", "`ExpenseCategoryId`, `ExpenseDate`"),
            ("Refunds", "IX_Refunds_RefundDate", "`RefundDate`"),
            ("Refunds", "IX_Refunds_Status_RefundDate", "`Status`, `RefundDate`"),
            ("ContentItems", "IX_ContentItems_Status_UpdatedAt", "`Status`, `UpdatedAt`"),
            ("ContentItems", "IX_ContentItems_Type_Status", "`Type`, `Status`"),
            // Financial audit list: action/user filters with Timestamp ordering.
            ("FinancialAuditEntries", "IX_FinancialAuditEntries_ActionType_Timestamp", "`ActionType`, `Timestamp`"),
            ("FinancialAuditEntries", "IX_FinancialAuditEntries_UserName_Timestamp", "`UserName`, `Timestamp`"),
            // Installment plan list is paged newest first.
            ("InstallmentPlans", "IX_InstallmentPlans_CreatedAt", "`CreatedAt`"),
            ("CustodyEntries", "IX_CustodyEntries_UserId_CreatedAt", "`UserId`, `CreatedAt`"),
            ("CashboxTransfers", "IX_CashboxTransfers_CreatedAt", "`CreatedAt`")
        };

        foreach (var (table, name, columns) in indexes)
            await CreateIndexIfMissingAsync(table, name, columns);
    }

    /// <summary>
    /// Converts a text/longtext column to <c>VARCHAR(length)</c> so it can participate in an
    /// index. No-op once the column is already a bounded varchar.
    /// </summary>
    private async Task NarrowTextColumnAsync(string table, string column, int length)
    {
        if (!await ColumnExistsAsync(table, column))
            return;

        var currentType = await GetColumnTypeAsync(table, column);
        if (currentType is null || currentType.StartsWith("varchar", StringComparison.OrdinalIgnoreCase))
            return;

        if (!currentType.Contains("text", StringComparison.OrdinalIgnoreCase))
            return;

        try
        {
            await _db.Database.ExecuteSqlRawAsync(
                $"ALTER TABLE `{table}` MODIFY COLUMN `{column}` VARCHAR({length}) NOT NULL;");
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"Skipped narrowing {table}.{column}: {ex.Message}");
        }
    }

    private async Task<string?> GetColumnTypeAsync(string table, string column)
    {
        var connection = _db.Database.GetDbConnection();
        var shouldClose = connection.State != System.Data.ConnectionState.Open;
        if (shouldClose) await connection.OpenAsync();

        try
        {
            await using var command = connection.CreateCommand();
            command.CommandText =
                "SELECT DATA_TYPE FROM information_schema.COLUMNS " +
                "WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = @table AND COLUMN_NAME = @column";
            AddParameter(command, "@table", table);
            AddParameter(command, "@column", column);
            var result = await command.ExecuteScalarAsync();
            return result as string;
        }
        finally
        {
            if (shouldClose) await connection.CloseAsync();
        }
    }

    private async Task AddColumnIfMissingAsync(string table, string column, string definition)
    {
        if (await ColumnExistsAsync(table, column))
            return;

        await _db.Database.ExecuteSqlRawAsync($"ALTER TABLE `{table}` ADD COLUMN `{column}` {definition};");
    }

    private async Task CreateIndexIfMissingAsync(string table, string indexName, string columns)
    {
        if (await IndexExistsAsync(table, indexName))
            return;

        // A missing table or column (an older deployment) must not abort startup.
        try
        {
            await _db.Database.ExecuteSqlRawAsync($"CREATE INDEX `{indexName}` ON `{table}` ({columns});");
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"Skipped index {indexName} on {table}: {ex.Message}");
        }
    }

    private async Task<bool> IndexExistsAsync(string table, string indexName)
    {
        var connection = _db.Database.GetDbConnection();
        var shouldClose = connection.State != System.Data.ConnectionState.Open;
        if (shouldClose) await connection.OpenAsync();

        try
        {
            await using var command = connection.CreateCommand();
            command.CommandText =
                "SELECT COUNT(*) FROM information_schema.STATISTICS " +
                "WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = @table AND INDEX_NAME = @index";
            AddParameter(command, "@table", table);
            AddParameter(command, "@index", indexName);
            var result = await command.ExecuteScalarAsync();
            return Convert.ToInt64(result) > 0;
        }
        finally
        {
            if (shouldClose) await connection.CloseAsync();
        }
    }

    private async Task<bool> ColumnExistsAsync(string table, string column)
    {
        var connection = _db.Database.GetDbConnection();
        var shouldClose = connection.State != System.Data.ConnectionState.Open;
        if (shouldClose) await connection.OpenAsync();

        try
        {
            await using var command = connection.CreateCommand();
            command.CommandText =
                "SELECT COUNT(*) FROM information_schema.COLUMNS " +
                "WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = @table AND COLUMN_NAME = @column";
            AddParameter(command, "@table", table);
            AddParameter(command, "@column", column);
            var result = await command.ExecuteScalarAsync();
            return Convert.ToInt64(result) > 0;
        }
        finally
        {
            if (shouldClose) await connection.CloseAsync();
        }
    }

    private static void AddParameter(System.Data.Common.DbCommand command, string name, string value)
    {
        var parameter = command.CreateParameter();
        parameter.ParameterName = name;
        parameter.Value = value;
        command.Parameters.Add(parameter);
    }
}
