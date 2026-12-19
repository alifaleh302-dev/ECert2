using System.Data;
using ECert.Data;
using Microsoft.EntityFrameworkCore;
using MySqlConnector;

namespace ECert.Services;

/// <summary>
/// Creates the structured content and notification tables, then mirrors legacy <c>Posts</c> into
/// <c>ContentItems</c>. The backfill is keyed by the unique <c>LegacyPostId</c>, so a second
/// startup never duplicates a row and the original <c>Posts</c> table is not modified.
/// Legacy unpublished and scheduled states are normalized to draft without deleting any records.
/// </summary>
public sealed class ContentNotificationSchemaMigrationService
{
    private readonly ECertDbContext _db;

    public ContentNotificationSchemaMigrationService(ECertDbContext db) => _db = db;

    public async Task EnsureAsync()
    {
        await EnsureContentTablesAsync();
        await EnsureNotificationTablesAsync();
        await _db.Database.ExecuteSqlRawAsync(NotificationRoutingSchema.CreateRules);
        await _db.Database.ExecuteSqlRawAsync(NotificationRoutingSchema.AddVisibility("InAppNotifications"));
        if (await TableExistsAsync("Notifications"))
            await _db.Database.ExecuteSqlRawAsync(NotificationRoutingSchema.AddVisibility("Notifications"));
        await BackfillPostsAsync();
        // A legacy form could also assign a future date to a published row. Cancel both kinds
        // of pending publication, without changing the dates or making any row public.
        var now = DateTime.Now;
        await _db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE `ContentItems` SET `Status` = 'Draft'
            WHERE `Status` IN ('InReview', 'Archived', 'Scheduled', 'Expired')
               OR (`Status` = 'Published' AND `PublishAt` > {now});
            """);
    }

    private async Task EnsureContentTablesAsync()
    {
        await _db.Database.ExecuteSqlRawAsync(@"
CREATE TABLE IF NOT EXISTS `ContentCategories` (
    `Id` INT NOT NULL AUTO_INCREMENT,
    `Name` VARCHAR(120) NOT NULL,
    `Slug` VARCHAR(200) NULL,
    `SortOrder` INT NOT NULL DEFAULT 0,
    `IsActive` TINYINT(1) NOT NULL DEFAULT 1,
    PRIMARY KEY (`Id`),
    UNIQUE KEY `UX_ContentCategories_Slug` (`Slug`)
) CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_ci;");

        await _db.Database.ExecuteSqlRawAsync(@"
CREATE TABLE IF NOT EXISTS `ContentTags` (
    `Id` INT NOT NULL AUTO_INCREMENT,
    `Name` VARCHAR(120) NOT NULL,
    `Slug` VARCHAR(200) NULL,
    PRIMARY KEY (`Id`),
    UNIQUE KEY `UX_ContentTags_Slug` (`Slug`)
) CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_ci;");

        await _db.Database.ExecuteSqlRawAsync(@"
CREATE TABLE IF NOT EXISTS `ContentItems` (
    `Id` INT NOT NULL AUTO_INCREMENT,
    `Type` VARCHAR(40) NOT NULL,
    `Title` VARCHAR(300) NOT NULL,
    `Slug` VARCHAR(200) NULL,
    `Summary` VARCHAR(1000) NULL,
    `Body` LONGTEXT NULL,
    `BodyMarkup` LONGTEXT NULL,
    `CoverImageUrl` VARCHAR(500) NULL,
    `Status` VARCHAR(40) NOT NULL,
    `PublishAt` DATETIME(6) NULL,
    `ExpireAt` DATETIME(6) NULL,
    `Priority` VARCHAR(20) NOT NULL,
    `IsPinned` TINYINT(1) NOT NULL DEFAULT 0,
    `AudienceType` VARCHAR(30) NOT NULL,
    `AudienceId` INT NULL,
    `Author` VARCHAR(120) NULL,
    `Reviewer` VARCHAR(120) NULL,
    `PublishedBy` VARCHAR(120) NULL,
    `CreatedAt` DATETIME(6) NOT NULL,
    `UpdatedAt` DATETIME(6) NULL,
    `LegacyPostId` INT NULL,
    PRIMARY KEY (`Id`),
    UNIQUE KEY `UX_ContentItems_Slug` (`Slug`),
    UNIQUE KEY `UX_ContentItems_LegacyPostId` (`LegacyPostId`),
    KEY `IX_ContentItems_Status_PublishAt` (`Status`, `PublishAt`),
    KEY `IX_ContentItems_AudienceType_AudienceId` (`AudienceType`, `AudienceId`)
) CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_ci;");

        if (!await BodyMarkupColumnExistsAsync())
        {
            try
            {
                await _db.Database.ExecuteSqlRawAsync("ALTER TABLE `ContentItems` ADD COLUMN `BodyMarkup` LONGTEXT NULL;");
            }
            catch (MySqlException ex) when (ex.Number == 1060)
            {
                // Another app instance can add the same column during startup.
            }
        }

        await _db.Database.ExecuteSqlRawAsync(@"
CREATE TABLE IF NOT EXISTS `ContentItemTags` (
    `ContentItemId` INT NOT NULL,
    `ContentTagId` INT NOT NULL,
    PRIMARY KEY (`ContentItemId`, `ContentTagId`),
    KEY `IX_ContentItemTags_ContentTagId` (`ContentTagId`),
    CONSTRAINT `FK_ContentItemTags_ContentItems_ContentItemId`
        FOREIGN KEY (`ContentItemId`) REFERENCES `ContentItems` (`Id`) ON DELETE CASCADE,
    CONSTRAINT `FK_ContentItemTags_ContentTags_ContentTagId`
        FOREIGN KEY (`ContentTagId`) REFERENCES `ContentTags` (`Id`) ON DELETE CASCADE
) CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_ci;");

        await _db.Database.ExecuteSqlRawAsync(@"
CREATE TABLE IF NOT EXISTS `ContentReads` (
    `StudentId` INT NOT NULL,
    `ContentItemId` INT NOT NULL,
    `ReadAt` DATETIME(6) NOT NULL,
    PRIMARY KEY (`StudentId`, `ContentItemId`),
    KEY `IX_ContentReads_ContentItemId_ReadAt` (`ContentItemId`, `ReadAt`),
    CONSTRAINT `FK_ContentReads_Students_StudentId`
        FOREIGN KEY (`StudentId`) REFERENCES `Students` (`StudentId`) ON DELETE CASCADE,
    CONSTRAINT `FK_ContentReads_ContentItems_ContentItemId`
        FOREIGN KEY (`ContentItemId`) REFERENCES `ContentItems` (`Id`) ON DELETE CASCADE
) CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_ci;");
    }

    private async Task EnsureNotificationTablesAsync()
    {
        await _db.Database.ExecuteSqlRawAsync(@"
CREATE TABLE IF NOT EXISTS `NotificationTemplates` (
    `Id` INT NOT NULL AUTO_INCREMENT,
    `Key` VARCHAR(120) NOT NULL,
    `Channel` VARCHAR(20) NOT NULL,
    `Subject` VARCHAR(200) NULL,
    `Body` LONGTEXT NOT NULL,
    `Language` VARCHAR(10) NOT NULL,
    `IsActive` TINYINT(1) NOT NULL DEFAULT 1,
    `CreatedAt` DATETIME(6) NOT NULL,
    `UpdatedAt` DATETIME(6) NULL,
    PRIMARY KEY (`Id`),
    UNIQUE KEY `UX_NotificationTemplates_Key_Channel_Language` (`Key`, `Channel`, `Language`)
) CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_ci;");

        await _db.Database.ExecuteSqlRawAsync(@"
CREATE TABLE IF NOT EXISTS `NotificationPreferences` (
    `StudentId` INT NOT NULL,
    `NotificationType` VARCHAR(80) NOT NULL,
    `Channel` VARCHAR(20) NOT NULL,
    `IsEnabled` TINYINT(1) NOT NULL DEFAULT 1,
    PRIMARY KEY (`StudentId`, `NotificationType`, `Channel`),
    CONSTRAINT `FK_NotificationPreferences_Students_StudentId`
        FOREIGN KEY (`StudentId`) REFERENCES `Students` (`StudentId`) ON DELETE CASCADE
) CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_ci;");

        await _db.Database.ExecuteSqlRawAsync(@"
CREATE TABLE IF NOT EXISTS `InAppNotifications` (
    `Id` INT NOT NULL AUTO_INCREMENT,
    `StudentId` INT NOT NULL,
    `NotificationType` VARCHAR(80) NOT NULL,
    `Title` VARCHAR(200) NOT NULL,
    `Body` LONGTEXT NOT NULL,
    `Url` VARCHAR(500) NULL,
    `Priority` VARCHAR(20) NOT NULL,
    `DedupeKey` VARCHAR(128) NULL,
    `RelatedEntityType` VARCHAR(80) NULL,
    `RelatedEntityId` INT NULL,
    `CreatedAt` DATETIME(6) NOT NULL,
    `ReadAt` DATETIME(6) NULL,
    PRIMARY KEY (`Id`),
    UNIQUE KEY `UX_InAppNotifications_StudentId_DedupeKey` (`StudentId`, `DedupeKey`),
    KEY `IX_InAppNotifications_StudentId_ReadAt` (`StudentId`, `ReadAt`),
    CONSTRAINT `FK_InAppNotifications_Students_StudentId`
        FOREIGN KEY (`StudentId`) REFERENCES `Students` (`StudentId`) ON DELETE CASCADE
) CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_ci;");
    }

    /// <summary>
    /// Mirrors legacy posts once. News stays news; every other post type becomes an announcement.
    /// The <c>WHERE NOT EXISTS</c> plus the unique LegacyPostId index make reruns a no-op.
    /// </summary>
    private async Task BackfillPostsAsync()
    {
        if (!await TableExistsAsync("Posts") || !await TableExistsAsync("ContentItems"))
            return;

        await _db.Database.ExecuteSqlRawAsync(@"
INSERT INTO `ContentItems`
    (`Type`, `Title`, `Slug`, `Summary`, `Body`, `CoverImageUrl`, `Status`,
     `PublishAt`, `ExpireAt`, `Priority`, `IsPinned`, `AudienceType`, `AudienceId`,
     `Author`, `Reviewer`, `PublishedBy`, `CreatedAt`, `UpdatedAt`, `LegacyPostId`)
SELECT
    CASE WHEN p.`PostType` = 'News' THEN 'News' ELSE 'Announcement' END,
    p.`Title`,
    NULL,
    NULL,
    p.`Content`,
    p.`ImageUrl`,
    CASE
        WHEN p.`Status` = 'Published' THEN 'Published'
        ELSE 'Draft'
    END,
    p.`PublishedAt`,
    NULL,
    'Normal',
    0,
    'All',
    NULL,
    p.`Author`,
    NULL,
    NULL,
    COALESCE(p.`CreatedAt`, NOW(6)),
    p.`UpdatedAt`,
    p.`PostId`
FROM `Posts` p
WHERE NOT EXISTS (
    SELECT 1 FROM `ContentItems` c WHERE c.`LegacyPostId` = p.`PostId`
);");
    }

    private async Task<bool> BodyMarkupColumnExistsAsync()
    {
        var connection = _db.Database.GetDbConnection();
        var shouldClose = connection.State != ConnectionState.Open;
        if (shouldClose) await connection.OpenAsync();
        try
        {
            await using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT COUNT(*) FROM INFORMATION_SCHEMA.COLUMNS
                WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = 'ContentItems' AND COLUMN_NAME = 'BodyMarkup';
                """;
            return Convert.ToInt32(await command.ExecuteScalarAsync()) > 0;
        }
        finally
        {
            if (shouldClose) await connection.CloseAsync();
        }
    }

    private async Task<bool> TableExistsAsync(string table)
    {
        var connection = _db.Database.GetDbConnection();
        var shouldClose = connection.State != ConnectionState.Open;
        if (shouldClose) await connection.OpenAsync();
        try
        {
            await using var command = connection.CreateCommand();
            command.CommandText = @"
SELECT COUNT(*) FROM INFORMATION_SCHEMA.TABLES
WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = @table;";
            var t = command.CreateParameter();
            t.ParameterName = "@table";
            t.Value = table;
            command.Parameters.Add(t);
            return Convert.ToInt32(await command.ExecuteScalarAsync()) > 0;
        }
        finally
        {
            if (shouldClose) await connection.CloseAsync();
        }
    }
}
