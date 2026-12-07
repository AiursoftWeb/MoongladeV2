using System.Globalization;
using System.Text;
using System.Xml.Linq;
using Aiursoft.MoongladeV2.Entities;
using Aiursoft.MoongladeV2.Services;
using Aiursoft.WebTools.Attributes;
using Aiursoft.WebTools.OfficialPlugins;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Aiursoft.MoongladeV2.Controllers;

[LimitPerMin]
[AllowAnonymous]
public class SeoController(
    TemplateDbContext dbContext,
    IOptions<HandleRobotsOptions> robotsOptions) : Controller
{
    private static readonly XNamespace SitemapNamespace = "http://www.sitemaps.org/schemas/sitemap/0.9";

    [HttpGet("/sitemap.xml")]
    public async Task<IActionResult> Sitemap(CancellationToken cancellationToken)
    {
        if (robotsOptions.Value.DisallowAll)
        {
            Response.Headers.CacheControl = "no-store";
            return NotFound();
        }

        Response.Headers.CacheControl = "public, max-age=1800";
        var baseUrl = GetPublicBaseUrl();

        var posts = await dbContext.MarkdownDocuments
            .AsNoTracking()
            .Where(d => d.IsPublic)
            .OrderByDescending(d => d.CreationTime)
            .Select(d => new
            {
                d.Id,
                d.Slug,
                d.CreationTime,
                d.UpdatedAt,
                d.Tags
            })
            .ToListAsync(cancellationToken);

        var customPages = await dbContext.CustomPages
            .AsNoTracking()
            .Where(p => p.IsPublished)
            .OrderBy(p => p.Slug)
            .Select(p => new
            {
                p.Slug,
                p.CreatedAt,
                p.UpdatedAt
            })
            .ToListAsync(cancellationToken);

        DateTime? latestPostModified = posts.Count > 0
            ? posts.Max(p => p.UpdatedAt > p.CreationTime ? p.UpdatedAt : p.CreationTime)
            : null;

        var urlset = new XElement(SitemapNamespace + "urlset");
        urlset.Add(CreateUrlElement($"{baseUrl}/", latestPostModified, "daily", "1.0"));
        urlset.Add(CreateUrlElement($"{baseUrl}/archive", latestPostModified, "daily", "0.7"));

        var tagLastModified = new Dictionary<string, (string DisplayTag, DateTime LastModified)>(StringComparer.OrdinalIgnoreCase);

        foreach (var post in posts)
        {
            var postLastMod = post.UpdatedAt > post.CreationTime ? post.UpdatedAt : post.CreationTime;
            var postPath = BuildPostPath(post.Id, post.CreationTime, post.Slug);
            urlset.Add(CreateUrlElement($"{baseUrl}{postPath}", postLastMod, "weekly", "0.8"));

            foreach (var tag in BlogTagParser.ParseTags(post.Tags))
            {
                if (!tagLastModified.TryGetValue(tag, out var existing) || postLastMod > existing.LastModified)
                {
                    tagLastModified[tag] = (existing.DisplayTag ?? tag, postLastMod);
                }
            }
        }

        DateTime? latestTaggedModified = tagLastModified.Count > 0
            ? tagLastModified.Values.Max(v => v.LastModified)
            : latestPostModified;
        urlset.Add(CreateUrlElement($"{baseUrl}/tags", latestTaggedModified, "weekly", "0.6"));

        foreach (var entry in tagLastModified.Values.OrderBy(v => v.DisplayTag, StringComparer.OrdinalIgnoreCase))
        {
            urlset.Add(CreateUrlElement(
                $"{baseUrl}/tags/{Uri.EscapeDataString(entry.DisplayTag)}",
                entry.LastModified,
                "weekly",
                "0.6"));
        }

        foreach (var page in customPages)
        {
            if (string.IsNullOrWhiteSpace(page.Slug))
            {
                continue;
            }

            var pageLastMod = page.UpdatedAt is { } updated && updated > page.CreatedAt
                ? updated
                : page.CreatedAt;
            urlset.Add(CreateUrlElement(
                $"{baseUrl}/page/{Uri.EscapeDataString(page.Slug)}",
                pageLastMod,
                "monthly",
                "0.7"));
        }

        var document = new XDocument(new XDeclaration("1.0", "utf-8", null), urlset);
        return Content(document.Declaration + Environment.NewLine + document.Root, "application/xml", Encoding.UTF8);
    }

    private static string BuildPostPath(Guid id, DateTime creationTime, string? slug)
    {
        return string.IsNullOrWhiteSpace(slug)
            ? $"/post/{id}"
            : $"/post/{creationTime:yyyy/MM/dd}/{Uri.EscapeDataString(slug)}";
    }

    private static XElement CreateUrlElement(string loc, DateTime? lastModified, string changeFreq, string priority)
    {
        var element = new XElement(
            SitemapNamespace + "url",
            new XElement(SitemapNamespace + "loc", loc));

        if (lastModified is { } dt && dt > DateTime.MinValue)
        {
            element.Add(new XElement(
                SitemapNamespace + "lastmod",
                dt.ToUniversalTime().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)));
        }

        element.Add(
            new XElement(SitemapNamespace + "changefreq", changeFreq),
            new XElement(SitemapNamespace + "priority", priority));
        return element;
    }

    private string GetPublicBaseUrl()
    {
        var scheme = string.IsNullOrWhiteSpace(Request.Scheme) ? "https" : Request.Scheme;
        var host = Request.Host.Value;
        return string.IsNullOrWhiteSpace(host) ? "https://localhost" : $"{scheme}://{host}";
    }
}
