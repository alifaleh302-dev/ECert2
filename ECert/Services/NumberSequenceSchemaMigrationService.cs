using System.Data;
using ECert.Data;
using Microsoft.EntityFrameworkCore;

namespace ECert.Services;

/// <summary>
/// Creates the <c>NumberSequences</c> counter table and adds a unique index on
/// <c>Registrations.RequestNumber</c>. The counter table is the shared, concurrency-safe source of
/// application, registration and student numbers. The unique index is a data guarantee: numbers
/// are now allocated atomically, but legacy rows may still collide, so the index is only created
/// once the column is collision-free.
/// </summary>
/// <remarks>
/// <c>Registrations.RequestNumber</c> has no length in the model, so older databases map it as
/// <c>LONGTEXT</c> and MySQL refuses to index a TEXT column without a prefix length. It is narrowed
/// to <see cref="RequestNumberColumnLength"/> first — only when every stored value still fits — so
/// the index is what a deployment actually ends up with.
/// </remarks>
public sealed class NumberSequenceSchemaMigrationService
{
    private const string IndexName = "UX_Registrations_RequestNumber";
    private const int RequestNumberColumnLength = 40;

    private readonly ECertDbContext _db;

    public NumberSequenceSchemaMigrationService(ECertDbContext db) => _db = db;

    public async Task EnsureAsync()
    {
        await _db.Database.ExecuteSqlRawAsync(@"
CREATE TABLE IF NOT EXISTS `NumberSequences` (
    `Name` VARCHAR(50) NOT NULL,
    `Year` INT NOT NULL,
    `NextValue` BIGINT NOT NULL,
    PRIMARY KEY (`Name`, `Year`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_ci;");

        if (!await TableExistsAsync("Registrations")) return;
        if (!await EnsureIndexableColumnAsync()) return;
        if (await IndexExistsAsync("Registrations", IndexName)) return;

        if (await HasDuplicateRequestNumbersAsync())
        {
            Console.Error.WriteLine(
                $"Skipped unique index {IndexName}: duplicate RequestNumber values exist. " +
                "Resolve the duplicates, then restart to apply the constraint.");
            return;
        }

        try
        {
            await _db.Database.ExecuteSqlRawAsync(
                $"CREATE UNIQUE INDEX `{IndexName}` ON `Registrations` (`RequestNumber`);");
            Console.WriteLine($"Created unique index {IndexName} on Registrations.RequestNumber.");
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"Skipped unique index on Registrations.RequestNumber: {ex.Message}");
        }
    }

    /// <summary>
    /// MySQL cannot index a TEXT/BLOB column, so a legacy <c>LONGTEXT</c> column is rewritten as
    /// <c>VARCHAR(40)</c>. Returns false when the column cannot be narrowed (a stored value is too
    /// long, or the rewrite failed), in which case the index is skipped instead of failing startup.
    /// </summary>
    private async Task<bool> EnsureIndexableColumnAsync()
    {
        var dataType = Convert.ToString(await ScalarAsync(
            "SELECT DATA_TYPE FROM INFORMATION_SCHEMA.COLUMNS " +
            "WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = 'Registrations' AND COLUMN_NAME = 'RequestNumber'"));
        if (string.IsNullOrEmpty(dataType)) return false;
        if (!dataType.EndsWith("text", StringComparison.OrdinalIgnoreCase)) return true;

        var longest = Convert.ToInt64(await ScalarAsync(
            "SELECT COALESCE(MAX(CHAR_LENGTH(`RequestNumber`)), 0) FROM `Registrations`"));
        if (longest > RequestNumberColumnLength)
        {
            Console.Error.WriteLine(
                $"Skipped unique index {IndexName}: Registrations.RequestNumber is {dataType} and holds a " +
                $"value of {longest} characters, which does not fit VARCHAR({RequestNumberColumnLength}).");
            return false;
        }

        try
        {
            await _db.Database.ExecuteSqlRawAsync(
                $"ALTER TABLE `Registrations` MODIFY `RequestNumber` VARCHAR({RequestNumberColumnLength}) NOT NULL;");
            Console.WriteLine(
                $"Narrowed Registrations.RequestNumber from {dataType} to VARCHAR({RequestNumberColumnLength}).");
            return true;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(
                $"Could not narrow Registrations.RequestNumber to VARCHAR({RequestNumberColumnLength}): {ex.Message}");
            return false;
        }
    }

    private async Task<bool> HasDuplicateRequestNumbersAsync() =>
        Convert.ToInt64(await ScalarAsync(
            "SELECT COUNT(*) FROM (SELECT `RequestNumber` FROM `Registrations` " +
            "GROUP BY `RequestNumber` HAVING COUNT(*) > 1) AS d")) > 0;

    private Task<bool> TableExistsAsync(string tableName) =>
        ExistsAsync(
            "SELECT COUNT(*) FROM INFORMATION_SCHEMA.TABLES " +
            "WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = @name", tableName);

    private Task<bool> IndexExistsAsync(string tableName, string indexName) =>
        ExistsAsync(
            "SELECT COUNT(*) FROM INFORMATION_SCHEMA.STATISTICS " +
            "WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = @name AND INDEX_NAME = @index",
            tableName, indexName);

    private async Task<bool> ExistsAsync(string sql, string name, string? index = null)
    {
        var connection = _db.Database.GetDbConnection();
        var shouldClose = connection.State != ConnectionState.Open;
        if (shouldClose) await connection.OpenAsync();
        try
        {
            await using var command = connection.CreateCommand();
            command.CommandText = sql;
            AddParameter(command, "@name", name);
            if (index != null) AddParameter(command, "@index", index);
            return Convert.ToInt64(await command.ExecuteScalarAsync()) > 0;
        }
        finally
        {
            if (shouldClose && connection.State == ConnectionState.Open)
                await connection.CloseAsync();
        }
    }

    private async Task<object?> ScalarAsync(string sql)
    {
        var connection = _db.Database.GetDbConnection();
        var shouldClose = connection.State != ConnectionState.Open;
        if (shouldClose) await connection.OpenAsync();
        try
        {
            await using var command = connection.CreateCommand();
            command.CommandText = sql;
            return await command.ExecuteScalarAsync();
        }
        finally
        {
            if (shouldClose && connection.State == ConnectionState.Open)
                await connection.CloseAsync();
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
