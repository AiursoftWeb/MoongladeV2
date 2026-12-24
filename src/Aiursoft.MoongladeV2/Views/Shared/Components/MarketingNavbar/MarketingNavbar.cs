using Aiursoft.MoongladeV2.Configuration;
using Aiursoft.MoongladeV2.Entities;
using Aiursoft.MoongladeV2.Services.Authentication;
using Microsoft.AspNetCore.Mvc;
using Aiursoft.MoongladeV2.Services;
using Microsoft.EntityFrameworkCore;

namespace Aiursoft.MoongladeV2.Views.Shared.Components.MarketingNavbar;

public class MarketingNavbar(
    GlobalSettingsService globalSettingsService,
    TemplateDbContext dbContext) : ViewComponent
{
    public async Task<IViewComponentResult> InvokeAsync(MarketingNavbarViewModel? model = null)
    {
        model ??= new MarketingNavbarViewModel();
        model.ProjectName = await globalSettingsService.GetSettingValueAsync(SettingsMap.ProjectName);
        model.LogoUrl = await globalSettingsService.GetLogoUrlAsync();
        model.SearchQuery = HttpContext.Request.Query["q"].ToString();
        model.CustomPages = await dbContext.CustomPages
            .AsNoTracking()
            .Where(page => page.IsPublished)
            .OrderBy(page => page.Title)
            .ThenBy(page => page.Slug)
            .Select(page => new CustomPageNavigationItem(page.Title, page.Slug))
            .ToArrayAsync();

        model.Categories = await dbContext.BlogCategories.AsNoTracking()
            .Where(c => c.Posts.Any(d => d.IsPublic))
            .OrderBy(c => c.SortOrder).ThenBy(c => c.Name)
            .Select(c => new CategoryNavigationItem(c.Id, c.Name)).ToArrayAsync();

        if (HttpContext.User.Identity?.IsAuthenticated == true)
        {
            model.IsSignedIn = true;
            model.CurrentUserDisplayName = HttpContext.User.Claims
                .FirstOrDefault(c => c.Type == UserClaimsPrincipalFactory.DisplayNameClaimType)?.Value
                ?? HttpContext.User.Identity?.Name
                ?? "User";
        }

        return View(model);
    }
}
