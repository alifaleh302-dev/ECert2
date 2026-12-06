using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ECert.Data.Migrations
{
    /// <summary>
    /// Adds the exemption-approval workflow objects. The statements are idempotent because legacy
    /// databases receive the same objects from <c>ExemptionApprovalSchemaMigrationService</c> before
    /// they are baselined onto EF migrations; a fresh database receives them here.
    /// </summary>
    public partial class AddExemptionApprovalWorkflow : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"
SET @sql = (SELECT IF(COUNT(*) = 0,
    'ALTER TABLE `CourseBatches` ADD COLUMN `ExemptionCapAmount` DECIMAL(18,2) NULL',
    'SELECT 1')
  FROM INFORMATION_SCHEMA.COLUMNS
  WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = 'CourseBatches' AND COLUMN_NAME = 'ExemptionCapAmount');
PREPARE stmt FROM @sql; EXECUTE stmt; DEALLOCATE PREPARE stmt;");

            migrationBuilder.Sql(@"
SET @sql = (SELECT IF(COUNT(*) = 0,
    'ALTER TABLE `CourseBatches` ADD COLUMN `ExemptionCapUpdatedBy` VARCHAR(150) NULL',
    'SELECT 1')
  FROM INFORMATION_SCHEMA.COLUMNS
  WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = 'CourseBatches' AND COLUMN_NAME = 'ExemptionCapUpdatedBy');
PREPARE stmt FROM @sql; EXECUTE stmt; DEALLOCATE PREPARE stmt;");

            migrationBuilder.Sql(@"
SET @sql = (SELECT IF(COUNT(*) = 0,
    'ALTER TABLE `CourseBatches` ADD COLUMN `ExemptionCapUpdatedAt` DATETIME(6) NULL',
    'SELECT 1')
  FROM INFORMATION_SCHEMA.COLUMNS
  WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = 'CourseBatches' AND COLUMN_NAME = 'ExemptionCapUpdatedAt');
PREPARE stmt FROM @sql; EXECUTE stmt; DEALLOCATE PREPARE stmt;");

            migrationBuilder.Sql(@"
CREATE TABLE IF NOT EXISTS `ExemptionRequests` (
    `ExemptionRequestId` INT NOT NULL AUTO_INCREMENT,
    `PublicId` VARCHAR(64) NOT NULL,
    `RegistrationId` INT NOT NULL,
    `InvoiceId` INT NULL,
    `BatchId` INT NULL,
    `Amount` DECIMAL(18,2) NOT NULL,
    `Reason` VARCHAR(500) NOT NULL,
    `Status` VARCHAR(40) NOT NULL,
    `RequestedBy` VARCHAR(150) NOT NULL,
    `RequestedByUserId` INT NULL,
    `RequestedAt` DATETIME(6) NOT NULL,
    `ReviewedBy` VARCHAR(150) NULL,
    `ReviewedByUserId` INT NULL,
    `ReviewedAt` DATETIME(6) NULL,
    `DecisionNote` VARCHAR(500) NULL,
    `AppliedAt` DATETIME(6) NULL,
    `LegacySource` VARCHAR(40) NULL,
    PRIMARY KEY (`ExemptionRequestId`),
    UNIQUE KEY `IX_ExemptionRequests_PublicId` (`PublicId`),
    KEY `IX_ExemptionRequests_InvoiceId_Status` (`InvoiceId`, `Status`),
    KEY `IX_ExemptionRequests_BatchId_Status` (`BatchId`, `Status`),
    KEY `IX_ExemptionRequests_RequestedByUserId` (`RequestedByUserId`),
    KEY `IX_ExemptionRequests_RegistrationId` (`RegistrationId`),
    CONSTRAINT `FK_ExemptionRequests_Registrations_RegistrationId`
        FOREIGN KEY (`RegistrationId`) REFERENCES `Registrations` (`RegistrationId`) ON DELETE RESTRICT,
    CONSTRAINT `FK_ExemptionRequests_Invoices_InvoiceId`
        FOREIGN KEY (`InvoiceId`) REFERENCES `Invoices` (`InvoiceId`) ON DELETE RESTRICT,
    CONSTRAINT `FK_ExemptionRequests_CourseBatches_BatchId`
        FOREIGN KEY (`BatchId`) REFERENCES `CourseBatches` (`BatchId`) ON DELETE SET NULL
) CHARACTER SET utf8mb4;");

            migrationBuilder.Sql(@"
CREATE TABLE IF NOT EXISTS `StaffTasks` (
    `StaffTaskId` INT NOT NULL AUTO_INCREMENT,
    `UserId` INT NOT NULL,
    `Type` VARCHAR(60) NOT NULL,
    `Title` VARCHAR(200) NOT NULL,
    `Body` VARCHAR(1000) NULL,
    `EntityType` VARCHAR(80) NULL,
    `EntityId` INT NULL,
    `Url` VARCHAR(500) NULL,
    `Priority` VARCHAR(20) NOT NULL,
    `Status` VARCHAR(20) NOT NULL,
    `DedupeKey` VARCHAR(160) NOT NULL,
    `CreatedAt` DATETIME(6) NOT NULL,
    `ReadAt` DATETIME(6) NULL,
    `ActionedAt` DATETIME(6) NULL,
    PRIMARY KEY (`StaffTaskId`),
    UNIQUE KEY `IX_StaffTasks_UserId_DedupeKey` (`UserId`, `DedupeKey`),
    KEY `IX_StaffTasks_UserId_Status_CreatedAt` (`UserId`, `Status`, `CreatedAt`),
    KEY `IX_StaffTasks_EntityType_EntityId` (`EntityType`, `EntityId`),
    CONSTRAINT `FK_StaffTasks_Users_UserId`
        FOREIGN KEY (`UserId`) REFERENCES `Users` (`UserId`) ON DELETE CASCADE
) CHARACTER SET utf8mb4;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("DROP TABLE IF EXISTS `StaffTasks`;");
            migrationBuilder.Sql("DROP TABLE IF EXISTS `ExemptionRequests`;");

            migrationBuilder.Sql(@"
SET @sql = (SELECT IF(COUNT(*) > 0,
    'ALTER TABLE `CourseBatches` DROP COLUMN `ExemptionCapAmount`',
    'SELECT 1')
  FROM INFORMATION_SCHEMA.COLUMNS
  WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = 'CourseBatches' AND COLUMN_NAME = 'ExemptionCapAmount');
PREPARE stmt FROM @sql; EXECUTE stmt; DEALLOCATE PREPARE stmt;");

            migrationBuilder.Sql(@"
SET @sql = (SELECT IF(COUNT(*) > 0,
    'ALTER TABLE `CourseBatches` DROP COLUMN `ExemptionCapUpdatedBy`',
    'SELECT 1')
  FROM INFORMATION_SCHEMA.COLUMNS
  WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = 'CourseBatches' AND COLUMN_NAME = 'ExemptionCapUpdatedBy');
PREPARE stmt FROM @sql; EXECUTE stmt; DEALLOCATE PREPARE stmt;");

            migrationBuilder.Sql(@"
SET @sql = (SELECT IF(COUNT(*) > 0,
    'ALTER TABLE `CourseBatches` DROP COLUMN `ExemptionCapUpdatedAt`',
    'SELECT 1')
  FROM INFORMATION_SCHEMA.COLUMNS
  WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = 'CourseBatches' AND COLUMN_NAME = 'ExemptionCapUpdatedAt');
PREPARE stmt FROM @sql; EXECUTE stmt; DEALLOCATE PREPARE stmt;");
        }
    }
}
