using Aiursoft.MoongladeV2.Authorization;
using Aiursoft.MoongladeV2.Entities;
using Aiursoft.MoongladeV2.Models.HomeViewModels;
using Aiursoft.MoongladeV2.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Aiursoft.MoongladeV2.Controllers;

[Authorize(Policy = AppPermissionNames.CreateEditOrPublishAnyDocument)]
[AutoValidateAntiforgeryToken]
public class PublishingController(TemplateDbContext db) : Controller
{
    [HttpGet]
    public async Task<IActionResult> Index()
    {
        var tags = await db.MarkdownDocuments.Where(d => d.Tags != null).Select(d => d.Tags).ToListAsync();
        return this.StackView(new PublishingViewModel
        {
            Categories = await db.BlogCategories.AsNoTracking().OrderBy(c => c.SortOrder).ThenBy(c => c.Name).ToListAsync(),
            Tags = tags.SelectMany(BlogTagParser.ParseTags).GroupBy(t => t, StringComparer.OrdinalIgnoreCase)
                .OrderByDescending(g => g.Count()).ThenBy(g => g.Key).ToDictionary(g => g.Key, g => g.Count())
        });
    }

    private IActionResult ErrorMessage(string message)
    {
        TempData["PublishingError"] = message;
        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    public async Task<IActionResult> Category(Guid? id, string? name, int sortOrder)
    {
        name = name?.Trim();
        if (!ModelState.IsValid || string.IsNullOrEmpty(name) || name.Length > 80)
            return ErrorMessage("Enter a category name of up to 80 characters and a valid sort order.");
        var category = id == null ? new BlogCategory { Name = name } : await db.BlogCategories.FindAsync(id);
        if (category == null) return NotFound();
        if (id == null) db.BlogCategories.Add(category);
        category.Name = name;
        category.SortOrder = sortOrder;
        try
        {
            await db.SaveChangesAsync();
        }
        catch (DbUpdateException)
        {
            return ErrorMessage("Could not save the category. Check for a duplicate name.");
        }
        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    public async Task<IActionResult> DeleteCategory(Guid id)
    {
        var category = await db.BlogCategories.FindAsync(id);
        if (category == null) return NotFound();
        db.BlogCategories.Remove(category);
        await db.SaveChangesAsync();
        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    public async Task<IActionResult> Tag(string tag, string? replacement, bool remove = false)
    {
        replacement = replacement?.Trim();
        if (string.IsNullOrWhiteSpace(tag) || (!remove &&
            (BlogTagParser.ParseTags(replacement) is not [var parsed] || parsed != replacement)))
            return ErrorMessage("Enter a single tag name.");
        var posts = await db.MarkdownDocuments.Where(d => d.Tags != null).ToListAsync();
        foreach (var post in posts.Where(d => BlogTagParser.ContainsTag(d.Tags, tag)))
        {
            var tags = BlogTagParser.ParseTags(post.Tags)
                .Select(t => string.Equals(t, tag, StringComparison.OrdinalIgnoreCase) ? (remove ? null : replacement) : t)
                .Where(t => t != null).Distinct(StringComparer.OrdinalIgnoreCase);
            var updated = string.Join(",", tags);
            if (updated.Length > 500) return ErrorMessage("This change would exceed the tag length limit on a post.");
            post.Tags = updated.Length > 0 ? updated : null;
            post.Revision = Guid.NewGuid();
        }
        try
        {
            await db.SaveChangesAsync();
        }
        catch (DbUpdateConcurrencyException)
        {
            return ErrorMessage("A post was edited. Review the tags before retrying.");
        }
        return RedirectToAction(nameof(Index));
    }

    [HttpGet]
    public async Task<IActionResult> Export()
    {
        var posts = await db.MarkdownDocuments.AsNoTracking().Select(d => new
        {
            d.Id, d.Title, d.Content, d.Slug, d.IsPublic, d.PublishedAt, d.CreationTime, d.UpdatedAt,
            d.AuthorOverride, d.UserId, d.Tags, d.SourceCulture, d.HeroImageUrl, d.IsFeatured, d.OriginUrl,
            d.CommentsDisabled, d.ExcludeFromFeed, Categories = d.Categories.Select(c => c.Id).ToList()
        }).ToListAsync();
        var categories = await db.BlogCategories.Select(c => new { c.Id, c.Name, c.SortOrder }).ToListAsync();
        Response.Headers.CacheControl = "no-store";
        return File(System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(new { posts, categories }),
            "application/json", $"posts-{DateTime.UtcNow:yyyyMMdd}.json");
    }
}
