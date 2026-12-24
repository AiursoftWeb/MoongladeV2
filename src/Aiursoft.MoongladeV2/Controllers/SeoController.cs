using System.Globalization;
using System.Text;
using System.Xml.Linq;
using Aiursoft.MoongladeV2.Configuration;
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
    GlobalSettingsService globalSettingsService,
    IOptions<HandleRobotsOptions> robotsOptions) : Controller
{
    private static readonly XNamespace SitemapNamespace = "http://www.sitemaps.org/schemas/sitemap/0.9";

    [HttpGet("/index.html")]
    public IActionResult LegacyIndex() => RedirectPermanent("/");

    [HttpGet("/sitemap.xml")]
    public async Task<IActionResult> Sitemap(CancellationToken cancellationToken)
    {
        if (robotsOptions.Value.DisallowAll)
        {
            Response.Headers.CacheControl = "no-store";
            return NotFound();
        }

        Response.Headers.CacheControl = "public, max-age=1800";
        var baseUrl = SeoMetadataExtractor.GetPublicBaseUrl(Request);

        var posts = await dbContext.MarkdownDocuments
            .AsNoTracking()
            .Where(d => d.IsPublic)
            .OrderByDescending(d => d.PublishedAt ?? d.CreationTime)
            .Select(d => new
            {
                d.Id,
                d.Slug,
                CreationTime = d.PublishedAt ?? d.CreationTime,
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

    [HttpGet("/llms.txt")]
    public async Task<IActionResult> LlmsTxt(CancellationToken cancellationToken)
    {
        if (robotsOptions.Value.DisallowAll)
        {
            Response.Headers.CacheControl = "no-store";
            return NotFound();
        }

        Response.Headers.CacheControl = "public, max-age=1800";
        var baseUrl = SeoMetadataExtractor.GetPublicBaseUrl(Request);
        var projectName = await globalSettingsService.GetSettingValueAsync(SettingsMap.ProjectName);
        var brandName = await globalSettingsService.GetSettingValueAsync(SettingsMap.BrandName);

        var posts = await dbContext.MarkdownDocuments
            .AsNoTracking()
            .Where(d => d.IsPublic)
            .OrderByDescending(d => d.PublishedAt ?? d.CreationTime)
            .Select(d => new
            {
                d.Id,
                d.Title,
                d.Slug,
                d.Content,
                d.MetaDescription,
                d.SourceCulture,
                CreationTime = d.PublishedAt ?? d.CreationTime,
                d.Tags
            })
            .ToListAsync(cancellationToken);

        var postIds = posts.Select(p => p.Id).ToList();
        var abstracts = postIds.Count == 0
            ? new Dictionary<Guid, string>()
            : (await dbContext.LocalizedAbstracts
                .AsNoTracking()
                .Where(la => postIds.Contains(la.DocumentId))
                .Select(la => new { la.DocumentId, la.Culture, la.Abstract })
                .ToListAsync(cancellationToken))
                .GroupBy(x => x.DocumentId)
                .ToDictionary(
                    g => g.Key,
                    g => g.OrderBy(x => x.Culture.Equals("en-US", StringComparison.OrdinalIgnoreCase) ? 0 : 1)
                          .Select(x => x.Abstract)
                          .FirstOrDefault() ?? string.Empty);

        var customPages = await dbContext.CustomPages
            .AsNoTracking()
            .Where(p => p.IsPublished)
            .OrderBy(p => p.Slug)
            .Select(p => new { p.Title, p.Slug, p.MetaDescription })
            .ToListAsync(cancellationToken);

        var sb = new StringBuilder();
        var resolvedProject = string.IsNullOrWhiteSpace(projectName) ? "MoongladeV2" : projectName.Trim();
        var resolvedBrand = string.IsNullOrWhiteSpace(brandName) ? resolvedProject : brandName.Trim();

        sb.AppendLine($"# {resolvedProject}");
        sb.AppendLine();
        sb.AppendLine($"> Latest blog posts, release announcements, and technical updates from {resolvedBrand}.");
        sb.AppendLine();
        sb.AppendLine("## Site Index");
        sb.AppendLine($"- [Home]({baseUrl}/)");
        sb.AppendLine($"- [Archive]({baseUrl}/archive)");
        sb.AppendLine($"- [Tags]({baseUrl}/tags)");
        sb.AppendLine($"- [Sitemap]({baseUrl}/sitemap.xml)");
        sb.AppendLine($"- [RSS Feed]({baseUrl}/rss)");
        sb.AppendLine($"- [Atom Feed]({baseUrl}/atom)");

        var allTags = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        if (posts.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("## Posts");
            foreach (var post in posts)
            {
                var postPath = BuildPostPath(post.Id, post.CreationTime, post.Slug);
                var title = string.IsNullOrWhiteSpace(post.Title) ? "Untitled" : post.Title.Trim();
                var summary = ResolveLlmsSummary(post.MetaDescription, abstracts.GetValueOrDefault(post.Id), post.Content);
                var date = post.CreationTime.ToUniversalTime().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

                if (!string.IsNullOrWhiteSpace(summary))
                {
                    sb.AppendLine($"- [{title}]({baseUrl}{postPath}) ({date}): {summary}");
                }
                else
                {
                    sb.AppendLine($"- [{title}]({baseUrl}{postPath}) ({date})");
                }

                foreach (var tag in BlogTagParser.ParseTags(post.Tags))
                {
                    allTags.TryAdd(tag, tag);
                }
            }
        }

        if (allTags.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("## Tags");
            foreach (var tag in allTags.Values.OrderBy(t => t, StringComparer.OrdinalIgnoreCase))
            {
                sb.AppendLine($"- [{tag}]({baseUrl}/tags/{Uri.EscapeDataString(tag)})");
            }
        }

        if (customPages.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("## Pages");
            foreach (var page in customPages)
            {
                if (string.IsNullOrWhiteSpace(page.Slug))
                {
                    continue;
                }

                var pageUrl = $"{baseUrl}/page/{Uri.EscapeDataString(page.Slug)}";
                var desc = SeoMetadataExtractor.FitToSeoLimit(page.MetaDescription);
                if (!string.IsNullOrWhiteSpace(desc))
                {
                    sb.AppendLine($"- [{page.Title}]({pageUrl}): {desc}");
                }
                else
                {
                    sb.AppendLine($"- [{page.Title}]({pageUrl})");
                }
            }
        }

        return Content(sb.ToString(), "text/plain", Encoding.UTF8);
    }

    private static string ResolveLlmsSummary(string? metaDescription, string? aiAbstract, string? markdownContent)
    {
        if (!string.IsNullOrWhiteSpace(metaDescription))
        {
            return SeoMetadataExtractor.FitToSeoLimit(metaDescription);
        }

        if (!string.IsNullOrWhiteSpace(aiAbstract))
        {
            return SeoMetadataExtractor.FitToSeoLimit(aiAbstract);
        }

        return SeoMetadataExtractor.ExtractDescriptionFromMarkdown(markdownContent);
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
}
