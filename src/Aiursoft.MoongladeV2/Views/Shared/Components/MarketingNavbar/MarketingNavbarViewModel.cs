namespace Aiursoft.MoongladeV2.Views.Shared.Components.MarketingNavbar;

public class MarketingNavbarViewModel
{
    public string ProjectName { get; set; } = "Aiursoft MoongladeV2";
    public string LogoUrl { get; set; } = "/logo.svg";
    public string SearchQuery { get; set; } = string.Empty;
    public IReadOnlyList<CategoryNavigationItem> Categories { get; set; } = [];
    public IReadOnlyList<CustomPageNavigationItem> CustomPages { get; set; } = [];
    public bool IsSignedIn { get; set; }
    public string CurrentUserDisplayName { get; set; } = string.Empty;
}

public record CustomPageNavigationItem(string Title, string Slug);

public record CategoryNavigationItem(Guid Id, string Name);
