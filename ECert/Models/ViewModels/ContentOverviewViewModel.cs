namespace ECert.Models.ViewModels;

public sealed record ContentOverviewPost(int Id, string Title, DateTime UpdatedAt);

public sealed record ContentOverviewRead(int Id, string Title, int ReadCount);

public sealed record ContentOverviewSnapshot(
    ContentOverviewPost? LatestDraft,
    IReadOnlyList<ContentOverviewPost> LatestPublished,
    IReadOnlyList<ContentOverviewRead> MostRead);

public sealed record ContentOverviewViewModel(ContentOverviewSnapshot Snapshot, bool CanManage);
