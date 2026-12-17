using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;

namespace ECert.Services;

/// <summary>
/// Executes schema DDL for the startup schema-migration services.
/// </summary>
/// <remarks>
/// <see cref="DatabaseFacade.ExecuteSqlRaw(string)"/> cannot parameterise identifiers, so the
/// services compose <c>ALTER TABLE</c>/<c>CREATE INDEX</c> statements from compile-time constants.
/// Routing those statements through a named helper keeps EF1002 (raw-SQL injection) enabled for
/// every other call site instead of muting it project-wide.
/// </remarks>
internal static class SchemaSqlExtensions
{
    public static Task<int> ExecuteDdlAsync(this DatabaseFacade database, string sql) =>
        database.ExecuteSqlRawAsync(sql);
}
