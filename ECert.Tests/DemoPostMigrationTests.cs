using ECert.Data;
using ECert.Services;
using ECert.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Xunit;

namespace ECert.Tests;

[Collection(AppCollection.Name)]
public class DemoPostMigrationTests
{
    [Theory]
    [InlineData("exact")]
    [InlineData("third")]
    [InlineData("unexpected")]
    [InlineData("unmirrored")]
    public async Task Demo_deletion_is_one_shot_and_checks_count_identity_and_legacy_mirrors(string caseName)
    {
        await using var database = new TestAppFactory();
        var options = new DbContextOptionsBuilder<ECertDbContext>()
            .UseMySql(database.ConnectionString, ServerVersion.AutoDetect(database.ConnectionString)).Options;
        await using var db = new ECertDbContext(options);
        var migrator = db.GetService<IMigrator>();
        await migrator.MigrateAsync("20261219124316_RemoveEditorialMetadata");
        await db.Database.ExecuteSqlRawAsync("""
            INSERT INTO `Posts` (`PostId`, `Title`, `Content`, `Author`, `Status`, `PostType`, `CreatedAt`, `PublishedAt`)
            VALUES (1, 'Original demonstration post', 'Original demo body', 'test', 'Published', 'Post', NOW(6), NOW(6)),
                   (2, 'خصم 20% على دورات الصيف', 'Original demo body', 'test', 'Published', 'Post', NOW(6), NOW(6));
            INSERT INTO `ContentItems` (`Title`, `Slug`, `Body`, `Status`, `IsPinned`, `CreatedAt`, `LegacyPostId`)
            VALUES ('عاااجل', 'news234', 'edited demo', 'Published', 0, NOW(6), 1),
                   ('خصم 20% على دورات الصيف', NULL, 'second demo', 'Published', 0, NOW(6), 2);
            """);
        if (caseName == "third")
            await db.Database.ExecuteSqlRawAsync("""
                INSERT INTO `ContentItems` (`Title`, `Slug`, `Body`, `Status`, `IsPinned`, `CreatedAt`)
                VALUES ('Other editorial post', 'other-post', 'Not a demo', 'Draft', 0, NOW(6));
                """);
        if (caseName == "unexpected")
            await db.Database.ExecuteSqlRawAsync("UPDATE `ContentItems` SET `Title` = 'Not a demo' WHERE `Slug` = 'news234'");
        if (caseName == "unmirrored")
            await db.Database.ExecuteSqlRawAsync("""
                INSERT INTO `Posts` (`PostId`, `Title`, `Content`, `Author`, `Status`, `PostType`, `CreatedAt`)
                VALUES (3, 'Other legacy post', 'Not a demo', 'test', 'Draft', 'Post', NOW(6));
                """);

        var previousItems = await db.ContentItems.AsNoTracking().OrderBy(item => item.Id).Select(item => item.Title).ToArrayAsync();
        var previousPosts = await db.Posts.AsNoTracking().OrderBy(item => item.PostId).Select(item => item.Title).ToArrayAsync();
        await migrator.MigrateAsync();
        if (caseName == "exact")
        {
            Assert.Empty(await db.ContentItems.ToListAsync());
            Assert.Empty(await db.Posts.ToListAsync());
            await new ContentNotificationSchemaMigrationService(db).EnsureAsync();
            Assert.Empty(await db.ContentItems.ToListAsync());
        }
        else
        {
            Assert.Equal(previousItems, await db.ContentItems.AsNoTracking().OrderBy(item => item.Id).Select(item => item.Title).ToArrayAsync());
            Assert.Equal(previousPosts, await db.Posts.AsNoTracking().OrderBy(item => item.PostId).Select(item => item.Title).ToArrayAsync());
        }
    }
}
