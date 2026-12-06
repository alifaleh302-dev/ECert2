using System.Data;
using System.Data.Common;
using ECert.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Logging;

namespace ECert.Services;

/// <summary>
/// Hands out the human-facing document numbers (application, registration, student). Unlike the
/// old <c>max+1</c> scans, the counter lives in a single <c>NumberSequences</c> row that is
/// incremented under an InnoDB row lock, so concurrent submissions across different batches cannot
/// compute the same value and fail with a duplicate-key error.
/// </summary>
public sealed class NumberSequenceService
{
    private const string Applications = "Application";
    private const string Registrations = "Registration";
    private const string Students = "Student";
    private const string Batches = "Batch";

    private readonly ECertDbContext _db;
    private readonly ILogger<NumberSequenceService> _logger;

    public NumberSequenceService(ECertDbContext db, ILogger<NumberSequenceService> logger)
    {
        _db = db;
        _logger = logger;
    }

    public Task<string> NextApplicationNumberAsync(CancellationToken ct = default) =>
        NextAsync(Applications, "APP", "Applications", "ApplicationNumber", ct);

    public Task<string> NextEnrollmentNumberAsync(CancellationToken ct = default) =>
        NextAsync(Registrations, "REG", "Registrations", "RequestNumber", ct);

    public Task<string> NextStudentNumberAsync(CancellationToken ct = default) =>
        NextAsync(Students, "STU", "Students", "StudentNumber", ct);

    /// <summary>
    /// Allocates the next batch code in <c>YYYY-NNN</c> form. The counter is shared by every course,
    /// so the year's sequence is global. The existence check only matters when a code was inserted
    /// outside the generator (for example, an old manual row); the database's unique index remains
    /// the final guarantee.
    /// </summary>
    public async Task<string> NextBatchCodeAsync(CancellationToken ct = default)
    {
        var year = DateTime.Now.Year;
        for (var attempt = 0; attempt < 20; attempt++)
        {
            var code = await NextCoreAsync(
                Batches, $"{year}-", year, "CourseBatches", "BatchCode", 3, ct);
            if (!await _db.CourseBatches.AnyAsync(b => b.BatchCode == code, ct))
                return code;
        }

        throw new InvalidOperationException("Unable to allocate a unique batch code.");
    }

    private Task<string> NextAsync(
        string name, string prefix, string table, string column, CancellationToken ct)
    {
        var year = DateTime.Now.Year;
        return NextCoreAsync(name, $"{prefix}-{year}-", year, table, column, 5, ct);
    }

    private async Task<string> NextCoreAsync(
        string name, string effectivePrefix, int year, string table, string column, int digits,
        CancellationToken ct)
    {
        var connection = _db.Database.GetDbConnection();
        var openedHere = false;
        if (connection.State != ConnectionState.Open)
        {
            await connection.OpenAsync(ct);
            openedHere = true;
        }

        DbTransaction? localTransaction = null;
        try
        {
            // Reuse the caller's transaction when one exists; otherwise open our own so the row
            // lock taken by the upsert is held until the value has been read back.
            var transaction = _db.Database.CurrentTransaction?.GetDbTransaction();
            if (transaction is null)
            {
                // READ COMMITTED so a concurrent insert of the counter row is visible to the
                // read-back; REPEATABLE READ can return the pre-insert snapshot value.
                localTransaction = await connection.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
                transaction = localTransaction;
            }

            // Seed only when the counter row is missing. Concurrent first callers both compute a
            // seed and race on the single upsert; InnoDB makes one insert and the other increment,
            // so they still receive distinct values. A single upsert also avoids the gap-lock
            // deadlocks of an UPDATE-then-INSERT sequence.
            var existing = await ReadValueAsync(connection, transaction, name, year, ct);
            var seed = existing is null
                ? await ReadMaxAsync(connection, transaction, effectivePrefix, table, column, ct) + 1
                : 1;

            await using (var upsert = connection.CreateCommand())
            {
                upsert.Transaction = transaction;
                upsert.CommandText =
                    "INSERT INTO `NumberSequences` (`Name`, `Year`, `NextValue`) " +
                    "VALUES (@name, @year, @seed) " +
                    "ON DUPLICATE KEY UPDATE `NextValue` = `NextValue` + 1;";
                AddParameter(upsert, "@name", name);
                AddParameter(upsert, "@year", year);
                AddParameter(upsert, "@seed", seed);
                await upsert.ExecuteNonQueryAsync(ct);
            }

            // Always read the row back. Rows-affected for INSERT ... ON DUPLICATE KEY UPDATE is
            // driver/flag dependent (1 vs 2), so it cannot tell an insert from an update.
            var value = await ReadValueAsync(connection, transaction, name, year, ct)
                ?? throw new InvalidOperationException($"Number sequence {name}/{year} disappeared.");

            if (localTransaction is not null)
                await localTransaction.CommitAsync(ct);

            _logger.LogDebug(
                "Allocated {Name} number {Value} for {Year} ({Path}).",
                name, value, year, existing is null ? "insert" : "update");

            return $"{effectivePrefix}{value.ToString($"D{digits}")}";
        }
        catch
        {
            if (localTransaction is not null)
                await localTransaction.RollbackAsync(ct);
            throw;
        }
        finally
        {
            if (localTransaction is not null)
                await localTransaction.DisposeAsync();
            if (openedHere)
                await connection.CloseAsync();
        }
    }

    private static async Task<long?> ReadValueAsync(
        DbConnection connection, DbTransaction transaction, string name, int year, CancellationToken ct)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText =
            "SELECT `NextValue` FROM `NumberSequences` WHERE `Name` = @name AND `Year` = @year;";
        AddParameter(command, "@name", name);
        AddParameter(command, "@year", year);
        var result = await command.ExecuteScalarAsync(ct);
        return result is null or DBNull ? null : Convert.ToInt64(result);
    }

    /// <summary>
    /// Reads the highest number already stored for the prefix so a database that predates the
    /// sequence table starts after its existing rows instead of colliding with them.
    /// </summary>
    private static async Task<long> ReadMaxAsync(
        DbConnection connection, DbTransaction transaction, string prefix,
        string table, string column, CancellationToken ct)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        // Table and column names are compile-time constants, never user input.
        command.CommandText =
            $"SELECT COALESCE(MAX(CAST(SUBSTRING(`{column}`, @prefixLength) AS UNSIGNED)), 0) " +
            $"FROM `{table}` WHERE `{column}` LIKE @pattern;";
        AddParameter(command, "@prefixLength", prefix.Length + 1);
        AddParameter(command, "@pattern", prefix + "%");
        return Convert.ToInt64(await command.ExecuteScalarAsync(ct));
    }

    private static void AddParameter(DbCommand command, string name, object value)
    {
        var parameter = command.CreateParameter();
        parameter.ParameterName = name;
        parameter.Value = value;
        command.Parameters.Add(parameter);
    }
}
