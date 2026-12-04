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

    private async Task<string> NextAsync(
        string name, string prefix, string table, string column, CancellationToken ct)
    {
        var year = DateTime.Now.Year;
        var effectivePrefix = $"{prefix}-{year}-";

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
                localTransaction = await connection.BeginTransactionAsync(ct);
                transaction = localTransaction;
            }

            long? value = null;
            int updated;
            await using (var update = connection.CreateCommand())
            {
                update.Transaction = transaction;
                update.CommandText =
                    "UPDATE `NumberSequences` SET `NextValue` = `NextValue` + 1 " +
                    "WHERE `Name` = @name AND `Year` = @year;";
                AddParameter(update, "@name", name);
                AddParameter(update, "@year", year);
                updated = await update.ExecuteNonQueryAsync(ct);
            }

            if (updated == 0)
            {
                // First allocation for this family/year: seed from the rows that already exist so
                // a database that predates the sequence table does not start at 1 and collide.
                var seed = await ReadMaxAsync(connection, transaction, effectivePrefix, table, column, ct) + 1;
                int inserted;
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
                    inserted = await upsert.ExecuteNonQueryAsync(ct);
                }

                if (inserted == 1)
                    value = seed;
            }

            if (value is null)
            {
                await using var select = connection.CreateCommand();
                select.Transaction = transaction;
                select.CommandText =
                    "SELECT `NextValue` FROM `NumberSequences` WHERE `Name` = @name AND `Year` = @year;";
                AddParameter(select, "@name", name);
                AddParameter(select, "@year", year);
                value = Convert.ToInt64(await select.ExecuteScalarAsync(ct));
            }

            if (localTransaction is not null)
                await localTransaction.CommitAsync(ct);

            var allocated = value!.Value;
            _logger.LogDebug(
                "Allocated {Name} number {Value} for {Year} ({Path}).",
                name, allocated, year, updated == 0 ? "insert" : "update");

            return $"{effectivePrefix}{allocated:D5}";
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
