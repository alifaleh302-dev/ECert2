using ECert.Tests.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace ECert.Tests;

/// <summary>
/// Guards the startup schema-upgrade path. A database created by an older release lacks columns the
/// current EF model maps, so every migration that loads an entity must run after the migration that
/// creates its columns. When the order is wrong the host throws at startup ("Unknown column ... in
/// 'field list'") and the deployment crash-loops. The rest of the suite boots a fresh database,
/// which is now created by the EF Core baseline migration, so this path is otherwise untested.
/// </summary>
public class SchemaUpgradeOrderTests
{
    [Fact]
    public async Task Host_starts_against_a_database_missing_the_newest_columns()
    {
        var bootstrap = new TestAppFactory();
        var databaseName = bootstrap.DatabaseName;
        try
        {
            // Touching Services boots the host, which creates the schema and runs every migration.
            _ = bootstrap.Services;

            // Reproduce the pre-upgrade shape: strip the columns and table this release adds.
            await bootstrap.ExecuteRawAsync(@"
ALTER TABLE `Courses` DROP COLUMN `PartnerName`;
ALTER TABLE `Courses` DROP COLUMN `PartnerLogoUrl`;
ALTER TABLE `Instructors` DROP COLUMN `SignatureImageUrl`;
ALTER TABLE `CertificateDesigns` DROP COLUMN `BackgroundImageUrl`;
ALTER TABLE `Payments` DROP COLUMN `PublicId`;
ALTER TABLE `Refunds` DROP COLUMN `PublicId`;
ALTER TABLE `Refunds` DROP COLUMN `RequestedByUserId`;
ALTER TABLE `Users` DROP COLUMN `TelegramChatId`;
ALTER TABLE `Users` DROP COLUMN `TelegramLinkCode`;
ALTER TABLE `Users` DROP COLUMN `TelegramLinkedAt`;
ALTER TABLE `AuditLogs` DROP COLUMN `PreviousHash`;
ALTER TABLE `AuditLogs` DROP COLUMN `RowHash`;
ALTER TABLE `ExpenseCategories` DROP COLUMN `MaxAmount`;
ALTER TABLE `Expenses` DROP COLUMN `SubmittedByUserId`;
ALTER TABLE `InAppNotifications` DROP COLUMN `PushSentAt`;
ALTER TABLE `CourseBatches` DROP COLUMN `RegistrationOpenDuringStudy`;
ALTER TABLE `Applications` DROP INDEX `IX_Applications_DeletedAt`;
ALTER TABLE `Applications` DROP COLUMN `DeleteReason`;
ALTER TABLE `Applications` DROP COLUMN `DeletedAt`;
ALTER TABLE `Applications` DROP COLUMN `DeletedBy`;
ALTER TABLE `Students` DROP COLUMN `PhoneVerifiedAt`;
ALTER TABLE `Students` DROP COLUMN `LastSuccessfulLoginChannel`;
ALTER TABLE `Students` DROP COLUMN `LastSuccessfulLoginUtc`;
DROP TABLE `StudentAccountInvitations`;
ALTER TABLE `StudentProfileChangeRequests` DROP COLUMN `RequestedGender`;
ALTER TABLE `StudentProfileChangeRequests` DROP COLUMN `RequestedUniversityId`;
ALTER TABLE `StudentProfileChangeRequests` DROP COLUMN `RequestedCollegeId`;
ALTER TABLE `StudentProfileChangeRequests` DROP COLUMN `RequestedAcademicSpecializationId`;
ALTER TABLE `StudentProfileChangeRequests` DROP COLUMN `RequestedAcademicLevel`;
ALTER TABLE `StudentProfileChangeRequests` DROP COLUMN `RequestedUniversityName`;
ALTER TABLE `StudentProfileChangeRequests` DROP COLUMN `RequestedCollegeName`;
ALTER TABLE `StudentProfileChangeRequests` DROP COLUMN `RequestedSpecializationName`;
ALTER TABLE `Notifications` DROP FOREIGN KEY `FK_Notifications_Students_StudentId`;
ALTER TABLE `Notifications` DROP INDEX `IX_Notifications_StudentId_Status`;
ALTER TABLE `Notifications` DROP COLUMN `StudentId`;
ALTER TABLE `Notifications` DROP COLUMN `PushSentAt`;
DROP TABLE `ApplicationMessages`;
DROP TABLE `ApplicationContactVerifications`;
DROP TABLE `StudentPushDevices`;
DROP TABLE `SecuritySettings`;
DROP TABLE `CoursePartners`;
DROP TABLE `UserCategories`;
DROP TABLE `CustodyEntries`;
DROP TABLE `CustodyHandovers`;
DROP TABLE `FinancialAuditEntries`;
DROP TABLE `ExpenseAttachments`;
DROP TABLE `__EFMigrationsHistory`;");

            Assert.False(await bootstrap.ColumnExistsAsync("Courses", "PartnerName"));
            Assert.False(await bootstrap.TableExistsAsync("UserCategories"));
            Assert.False(await bootstrap.TableExistsAsync("CustodyEntries"));
            Assert.False(await bootstrap.ColumnExistsAsync("ExpenseCategories", "MaxAmount"));
            Assert.False(await bootstrap.ColumnExistsAsync("Expenses", "SubmittedByUserId"));
            Assert.False(await bootstrap.TableExistsAsync("ExpenseAttachments"));
            Assert.False(await bootstrap.ColumnExistsAsync("InAppNotifications", "PushSentAt"));
            Assert.False(await bootstrap.ColumnExistsAsync("CourseBatches", "RegistrationOpenDuringStudy"));
            Assert.False(await bootstrap.TableExistsAsync("StudentPushDevices"));
            Assert.False(await bootstrap.TableExistsAsync("ApplicationMessages"));
            Assert.False(await bootstrap.TableExistsAsync("ApplicationContactVerifications"));
            Assert.False(await bootstrap.ColumnExistsAsync("Applications", "DeletedAt"));
            Assert.False(await bootstrap.ColumnExistsAsync("Students", "LastSuccessfulLoginUtc"));
            Assert.False(await bootstrap.TableExistsAsync("StudentAccountInvitations"));
        }
        finally
        {
            bootstrap.Detach(); // leave the database for the upgraded host below
            await bootstrap.DisposeAsync();
        }

        var upgraded = new TestAppFactory(databaseName);
        try
        {
            // Booting this host against the older schema is the assertion: a wrong migration order
            // throws here instead of starting.
            _ = upgraded.Services;

            Assert.True(await upgraded.ColumnExistsAsync("Courses", "PartnerName"));
            Assert.True(await upgraded.ColumnExistsAsync("Courses", "PartnerLogoUrl"));
            Assert.True(await upgraded.ColumnExistsAsync("Instructors", "SignatureImageUrl"));
            Assert.True(await upgraded.ColumnExistsAsync("CertificateDesigns", "BackgroundImageUrl"));
            Assert.True(await upgraded.ColumnExistsAsync("Payments", "PublicId"));
            Assert.True(await upgraded.ColumnExistsAsync("Refunds", "PublicId"));
            Assert.True(await upgraded.ColumnExistsAsync("Refunds", "RequestedByUserId"));
            Assert.True(await upgraded.ColumnExistsAsync("Users", "TelegramChatId"));
            Assert.True(await upgraded.ColumnExistsAsync("AuditLogs", "RowHash"));
            Assert.True(await upgraded.ColumnExistsAsync("ExpenseCategories", "MaxAmount"));
            Assert.True(await upgraded.ColumnExistsAsync("Expenses", "SubmittedByUserId"));
            Assert.True(await upgraded.TableExistsAsync("ExpenseAttachments"));
            Assert.True(await upgraded.ColumnExistsAsync("InAppNotifications", "PushSentAt"));
            Assert.True(await upgraded.ColumnExistsAsync("CourseBatches", "RegistrationOpenDuringStudy"));
            Assert.Equal(1L, Convert.ToInt64(await upgraded.ScalarAsync(
                "SELECT COUNT(*) FROM `__EFMigrationsHistory` WHERE `MigrationId` = '20261223010500_AddBatchRegistrationOverride'")));
            Assert.True(await upgraded.ColumnExistsAsync("Students", "PhoneVerifiedAt"));
            Assert.True(await upgraded.ColumnExistsAsync("Students", "LastSuccessfulLoginUtc"));
            Assert.True(await upgraded.ColumnExistsAsync("Students", "LastSuccessfulLoginChannel"));
            Assert.True(await upgraded.TableExistsAsync("StudentAccountInvitations"));
            Assert.True(await upgraded.ColumnExistsAsync("Notifications", "StudentId"));
            Assert.True(await upgraded.ColumnExistsAsync("Notifications", "PushSentAt"));
            Assert.True(await upgraded.TableExistsAsync("StudentPushDevices"));
            Assert.True(await upgraded.TableExistsAsync("ApplicationMessages"));
            Assert.True(await upgraded.TableExistsAsync("ApplicationContactVerifications"));
            Assert.True(await upgraded.ColumnExistsAsync("Applications", "DeletedAt"));
            Assert.True(await upgraded.ColumnExistsAsync("Applications", "DeleteReason"));
            Assert.False(await upgraded.ColumnExistsAsync("Students", "HeardFrom"));
            Assert.False(await upgraded.ColumnExistsAsync("Registrations", "HeardFrom"));
            Assert.True(await upgraded.TableExistsAsync("SecuritySettings"));
            Assert.True(await upgraded.TableExistsAsync("UserCategories"));
            Assert.True(await upgraded.TableExistsAsync("CustodyEntries"));
            Assert.True(await upgraded.TableExistsAsync("CustodyHandovers"));
            Assert.True(await upgraded.TableExistsAsync("FinancialAuditEntries"));
            Assert.True(await upgraded.TableExistsAsync("__EFMigrationsHistory"));
            Assert.True(Convert.ToInt64(await upgraded.ScalarAsync(
                "SELECT COUNT(*) FROM `__EFMigrationsHistory`")) > 0);
        }
        finally
        {
            try { await upgraded.DisposeAsync(); } catch { /* host may not have started */ }
            TestAppFactory.DropDatabaseByName(databaseName);
        }
    }

    /// <summary>
    /// A database created before <c>Invoice.InvoiceNumber</c> had a length stores it as LONGTEXT, and
    /// MySQL rejects a unique index on a TEXT column. The upgrade must narrow the column first,
    /// otherwise the constraint the app relies on for invoice numbers never exists in production.
    /// </summary>
    [Fact]
    public async Task Legacy_text_invoice_number_is_narrowed_so_the_unique_index_is_created()
    {
        await using var factory = new TestAppFactory();
        _ = factory.Services; // boots the host: schema plus every startup migration

        await factory.ExecuteRawAsync(@"
ALTER TABLE `Invoices` DROP INDEX `UX_Invoices_InvoiceNumber`;
ALTER TABLE `Invoices` MODIFY `InvoiceNumber` LONGTEXT NOT NULL;");

        Assert.Equal("longtext", await factory.ScalarAsync(
            "SELECT DATA_TYPE FROM INFORMATION_SCHEMA.COLUMNS WHERE TABLE_SCHEMA = DATABASE() " +
            "AND TABLE_NAME = 'Invoices' AND COLUMN_NAME = 'InvoiceNumber'"));
        Assert.False(await factory.IndexExistsAsync("Invoices", "UX_Invoices_InvoiceNumber"));

        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ECert.Data.ECertDbContext>();
            await new ECert.Services.InvoiceNumberIndexSchemaMigrationService(db).EnsureAsync();
        }

        Assert.Equal("varchar", await factory.ScalarAsync(
            "SELECT DATA_TYPE FROM INFORMATION_SCHEMA.COLUMNS WHERE TABLE_SCHEMA = DATABASE() " +
            "AND TABLE_NAME = 'Invoices' AND COLUMN_NAME = 'InvoiceNumber'"));
        Assert.Equal(40L, Convert.ToInt64(await factory.ScalarAsync(
            "SELECT CHARACTER_MAXIMUM_LENGTH FROM INFORMATION_SCHEMA.COLUMNS WHERE TABLE_SCHEMA = DATABASE() " +
            "AND TABLE_NAME = 'Invoices' AND COLUMN_NAME = 'InvoiceNumber'")));
        Assert.True(await factory.IndexExistsAsync("Invoices", "UX_Invoices_InvoiceNumber"));
    }
}
