namespace ECert.Data;

/// <summary>Shared migration for EF-managed and legacy databases without migration history.</summary>
internal static class EditorialMetadataRemovalSchema
{
    // Fail closed: only the canonical old public audience survives in a live state. Never turn a
    // restricted (or malformed) existing item into a public item by removing its audience value.
    internal const string RetireRestrictedPosts = """
        SET @editorialRetireRestricted := (
            SELECT IF(COUNT(*) > 0,
                'UPDATE `ContentItems` SET `Status` = ''Draft'', `PublishAt` = NULL, `PublishedBy` = NULL
                 WHERE NOT (BINARY `AudienceType` <=> BINARY ''All'')
                   AND (`Status` IS NULL OR `Status` NOT IN (''Draft'', ''Archived'', ''Expired''))', 'DO 0')
            FROM INFORMATION_SCHEMA.COLUMNS WHERE TABLE_SCHEMA = DATABASE()
                AND TABLE_NAME = 'ContentItems' AND COLUMN_NAME = 'AudienceType');
        PREPARE editorialRetireRestricted FROM @editorialRetireRestricted;
        EXECUTE editorialRetireRestricted;
        DEALLOCATE PREPARE editorialRetireRestricted;
        """;

    internal const string DropMetadata = """
        SET @editorialDropColumns := (
            SELECT COALESCE(CONCAT('ALTER TABLE `ContentItems` ',
                GROUP_CONCAT(CONCAT('DROP COLUMN `', COLUMN_NAME, '`') ORDER BY ORDINAL_POSITION SEPARATOR ', ')), 'DO 0')
            FROM INFORMATION_SCHEMA.COLUMNS WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = 'ContentItems'
                AND COLUMN_NAME IN ('Type', 'Priority', 'AudienceType', 'AudienceId'));
        PREPARE editorialDropColumns FROM @editorialDropColumns;
        EXECUTE editorialDropColumns;
        DEALLOCATE PREPARE editorialDropColumns;
        DROP TABLE IF EXISTS `ContentCategories`;
        DELETE FROM `ContentTags` WHERE `Slug` REGEXP '^content-category-[0-9]+$';
        """;
}
