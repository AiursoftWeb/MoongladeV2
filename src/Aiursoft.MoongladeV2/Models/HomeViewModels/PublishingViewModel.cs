using Aiursoft.MoongladeV2.Entities;
using Aiursoft.UiStack.Layout;

namespace Aiursoft.MoongladeV2.Models.HomeViewModels;

public class PublishingViewModel : UiStackLayoutViewModel
{
    public PublishingViewModel() => PageTitle = "Categories and tags";
    public required List<BlogCategory> Categories { get; init; }
    public required Dictionary<string, int> Tags { get; init; }
}
