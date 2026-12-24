using Aiursoft.UiStack.Layout;

namespace Aiursoft.MoongladeV2.Models.BlogViewModels;

public class IndexViewModel : UiStackLayoutViewModel
{
    public IndexViewModel()
    {
        PageTitle = "Latest Posts";
    }

    public IReadOnlyList<BlogPostSummaryViewModel> Posts { get; set; } = [];
    public IReadOnlyList<TagCountViewModel> TopTags { get; set; } = [];
    public int CurrentPage { get; set; } = 1;
    public int TotalPages { get; set; } = 1;
    public int TotalPosts { get; set; }
    public string SortBy { get; set; } = "Recent";
    public string? SearchQuery { get; set; }
    public Guid? Category { get; init; }
    public string? CategoryName { get; init; }
    public bool? Featured { get; init; }
    public int? Year { get; init; }
    public int? Month { get; init; }
    public string? CurrentTag { get; set; }
    public bool UsedAiSearch { get; set; }
    public bool RateLimited { get; set; }
    public SocialMetaViewModel? SocialMeta { get; set; }
}
