using ECert.Models;

namespace ECert.Models.ViewModels;

public sealed class StaffTaskInboxViewModel
{
    public StaffTaskInboxViewModel(int unreadCount, IReadOnlyList<StaffTask> latest)
    {
        UnreadCount = unreadCount;
        Latest = latest;
    }

    public int UnreadCount { get; }
    public IReadOnlyList<StaffTask> Latest { get; }
}
