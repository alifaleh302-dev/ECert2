namespace ECert.Data;

/// <summary>Idempotent DDL also used when bootstrapping an installation without EF history.</summary>
internal static class NotificationRoutingSchema
{
    internal const string CreateRules = """
        CREATE TABLE IF NOT EXISTS `NotificationRoutingRules` (
            `EventKey` VARCHAR(80) NOT NULL, `Channel` VARCHAR(20) NOT NULL, `IsEnabled` TINYINT(1) NOT NULL,
            PRIMARY KEY (`EventKey`, `Channel`)
        ) CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_ci;
        """;

    internal static string AddVisibility(string table) => $"""
        SET @notificationVisibility := (SELECT IF(COUNT(*) = 0,
          'ALTER TABLE `{table}` ADD COLUMN `ShowInPortal` TINYINT(1) NOT NULL DEFAULT 1', 'DO 0')
          FROM INFORMATION_SCHEMA.COLUMNS WHERE TABLE_SCHEMA = DATABASE()
          AND TABLE_NAME = '{table}' AND COLUMN_NAME = 'ShowInPortal');
        PREPARE notificationVisibility FROM @notificationVisibility;
        EXECUTE notificationVisibility;
        DEALLOCATE PREPARE notificationVisibility;
        """;
}
