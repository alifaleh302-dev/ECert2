using ECert.Data;
using ECert.Models;
using ECert.Services;
using ECert.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Xunit;

namespace ECert.Tests;

[Collection(AppCollection.Name)]
public class EditorialMetadataMigrationTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Upgrade_removes_metadata_without_publishing_restricted_posts(bool legacyBootstrap)
    {
        await using var database = new TestAppFactory();
        var options = new DbContextOptionsBuilder<ECertDbContext>()
            .UseMySql(database.ConnectionString, ServerVersion.AutoDetect(database.ConnectionString)).Options;
        await using var db = new ECertDbContext(options);
        var migrator = db.GetService<IMigrator>();
        await migrator.MigrateAsync("20261219001500_AddNotificationRouting");
        var legacy = new Post
        {
            Title = "legacy-public-source",
            Content = "legacy source retained",
            Author = "test",
            PostType = "News",
            Status = "Published",
            CreatedAt = DateTime.Now.AddDays(-1),
            PublishedAt = DateTime.Now.AddDays(-1)
        };
        db.Posts.Add(legacy);
        await db.SaveChangesAsync();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO `ContentItems` (`Type`, `Title`, `Slug`, `Body`, `Status`, `PublishAt`, `Priority`,
                `IsPinned`, `AudienceType`, `AudienceId`, `PublishedBy`, `CreatedAt`, `LegacyPostId`)
            VALUES
                ('News', 'migration-public', 'migration-public', 'public body', 'Published', NOW(6), 'Normal', 1, 'All', NULL, 'test', NOW(6), NULL),
                ('News', 'migration-students', 'migration-students', 'student body', 'Published', NOW(6), 'Urgent', 0, 'Students', NULL, 'test', NOW(6), NULL),
                ('News', 'migration-course', 'migration-course', 'course body', 'Scheduled', DATE_ADD(NOW(6), INTERVAL 1 DAY), 'High', 0, 'Course', 12, 'test', NOW(6), {legacy.PostId}),
                ('News', 'migration-unknown', 'migration-unknown', 'unknown body', 'Published', NOW(6), 'Normal', 0, 'all', NULL, 'test', NOW(6), NULL),
                ('News', 'migration-archived', 'migration-archived', 'archived body', 'Archived', NOW(6), 'Normal', 0, 'Batch', 8, 'test', NOW(6), NULL);
            """);
        await db.Database.ExecuteSqlRawAsync("""
            INSERT INTO `ContentCategories` (`Id`, `Name`, `Slug`, `SortOrder`, `IsActive`) VALUES (1, 'Legacy category', 'legacy', 0, 1);
            INSERT INTO `ContentTags` (`Name`, `Slug`) VALUES ('Reserved tag', 'content-category-1'), ('Ordinary tag', 'ordinary');
            INSERT INTO `ContentItemTags` (`ContentItemId`, `ContentTagId`)
            SELECT c.`Id`, t.`Id` FROM `ContentItems` c CROSS JOIN `ContentTags` t WHERE c.`Slug` = 'migration-public';
            """);

        if (legacyBootstrap)
            await new ContentNotificationSchemaMigrationService(db).EnsureAsync();
        await migrator.MigrateAsync();
        await new ContentNotificationSchemaMigrationService(db).EnsureAsync();

        var actual = await db.ContentItems.AsNoTracking().ToDictionaryAsync(row => row.Title);
        Assert.Equal(5, actual.Count);
        Assert.Equal(ContentStatuses.Published, actual["migration-public"].Status);
        Assert.True(actual["migration-public"].IsPinned);
        // The two-state workflow folds every legacy non-public state into a draft.
        Assert.Equal(ContentStatuses.Draft, actual["migration-archived"].Status);
        foreach (var title in new[] { "migration-students", "migration-course", "migration-unknown" })
        {
            var item = actual[title];
            Assert.Equal(ContentStatuses.Draft, item.Status);
            Assert.Null(item.PublishAt);
            Assert.Null(item.PublishedBy);
            Assert.False(string.IsNullOrWhiteSpace(item.Body));
        }
        var published = await new ContentQueryService(db).GetPublicAsync(search: "migration-");
        Assert.Equal(actual["migration-public"].Id, Assert.Single(published).Id);
        Assert.Equal(ContentStatuses.Draft, (await new ContentQueryService(db).GetByLegacyPostIdAsync(legacy.PostId))?.Status);
        Assert.Equal("ordinary", (await db.ContentTags.SingleAsync()).Slug);
        Assert.Single(await db.ContentItemTags.ToListAsync());
    }
}
