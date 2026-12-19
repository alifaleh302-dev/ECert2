# Editorial metadata removal

The content editor and its public/student read paths no longer depend on content type, category, audience or priority. Content lists use pinned posts first, then publication date (and a stable ID for ties). Academic course categories and the operational priority of notifications/staff tasks are unchanged. The separate legacy `Posts.PostType` field still distinguishes the old posts and news API contracts. Legacy public readers respect the visibility of a corresponding editorial item.

## Before deployment

Take and verify a database backup. The migrations remove editorial metadata and the two confirmed demo posts; there is no lossless downgrade without that backup. Apply when older app instances are no longer serving requests against the database. The two migrations do not publish any items.

- `RemoveEditorialMetadata` moves previously non-public live/scheduled/in-review items to private drafts before dropping `ContentItems.Type`, `Priority`, `AudienceType`, and `AudienceId`. Existing drafts/archives/expired posts remain nonpublic. The dedicated `ContentCategories` table and generated category tags are removed, but ordinary tags, editorial bodies, covers, slugs, and read data for retained posts are not deleted. The migration is also safe to run after the legacy schema bootstrap. The pre-existing financial and certificate columns shown in the snapshot remain managed by the original startup schema services.
- `RemoveConfirmedDemoPosts` deletes both demo rows only if there are exactly two `ContentItems`, one exact title/slug match and one exact title/legacy-ID match, and no unmirrored legacy post. It also removes their linked legacy rows so startup cannot restore the posts. An unexpected count or identity leaves all posts intact. This check is a one-time migration; it is not a recurring delete after a skip. Fresh installations no longer seed demo posts.

After a separately approved deployment, verify the resulting editorial post list; if the deletion guard skipped, inspect the unexpected rows rather than retrying a broad deletion. No shared-media files are deleted by the migrations.
