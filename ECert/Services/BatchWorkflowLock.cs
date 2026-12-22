using ECert.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace ECert.Services;

internal static class BatchWorkflowLock
{
    internal static async Task AcquireAsync(ECertDbContext db, int batchId, CancellationToken ct)
    {
        var connection = db.Database.GetDbConnection();
        if (connection.State != System.Data.ConnectionState.Open)
            await connection.OpenAsync(ct);

        await using (var command = connection.CreateCommand())
        {
            command.Transaction = db.Database.CurrentTransaction?.GetDbTransaction();
            command.CommandText = "SELECT `BatchId` FROM `CourseBatches` WHERE `BatchId` = @id FOR UPDATE";
            var parameter = command.CreateParameter();
            parameter.ParameterName = "@id";
            parameter.Value = batchId;
            command.Parameters.Add(parameter);
            await command.ExecuteScalarAsync(ct);
        }
    }
}
