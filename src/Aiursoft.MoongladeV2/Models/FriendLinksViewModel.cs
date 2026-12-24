using Aiursoft.MoongladeV2.Entities;
using Aiursoft.UiStack.Layout;

namespace Aiursoft.MoongladeV2.Models;

public class FriendLinksViewModel : UiStackLayoutViewModel
{
    public FriendLinksViewModel() => PageTitle = "Friend Links";

    public required IReadOnlyList<FriendLink> Links { get; init; }
    public required FriendLink Input { get; init; }
}
