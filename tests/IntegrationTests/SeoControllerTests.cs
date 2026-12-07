using System.Net;
using System.Xml.Linq;
using Aiursoft.MoongladeV2.Controllers;
using Aiursoft.MoongladeV2.Entities;
using Aiursoft.WebTools.OfficialPlugins;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Aiursoft.MoongladeV2.Tests.IntegrationTests;

[TestClass]
public class SeoControllerTests : TestBase
{
    private static readonly XNamespace SitemapNs = "http://www.sitemaps.org/schemas/sitemap/0.9";

    private string BaseUrl => Http.BaseAddress!.ToString().TrimEnd('/');

    [TestMethod]
    public async Task RobotsTxt_DeclaresSitemapAndDisallowsAdminRoutes()
    {
        var response = await Http.GetAsync("/robots.txt");
        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
        Assert.AreEqual("text/plain", response.Content.Headers.ContentType?.MediaType);

        var body = await response.Content.ReadAsStringAsync();
        Assert.Contains("User-agent: *", body, StringComparison.Ordinal);
        Assert.Contains("Allow: /", body, StringComparison.Ordinal);
        Assert.Contains("Disallow: /Account/", body, StringComparison.Ordinal);
        Assert.Contains("Disallow: /Manage/", body, StringComparison.Ordinal);
        Assert.Contains("Disallow: /Culture/", body, StringComparison.Ordinal);
        Assert.Contains("Disallow: /Admin/", body, StringComparison.Ordinal);
        Assert.Contains("Disallow: /Comments/", body, StringComparison.Ordinal);
        Assert.Contains("Disallow: /Home", body, StringComparison.Ordinal);
        Assert.Contains("Disallow: /Pages/", body, StringComparison.Ordinal);
        Assert.Contains("Disallow: /page/preview/", body, StringComparison.Ordinal);
        Assert.Contains("Disallow: /search", body, StringComparison.Ordinal);
        Assert.Contains("Disallow: /share/", body, StringComparison.Ordinal);
        Assert.Contains("Disallow: /contract/", body, StringComparison.Ordinal);
        Assert.Contains($"Sitemap: {BaseUrl}/sitemap.xml", body, StringComparison.Ordinal);
    }

    [TestMethod]
    public async Task EmptyBlog_ServesValidSitemapXmlWithCoreRoutes()
    {
        var response = await Http.GetAsync("/sitemap.xml");
        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
        Assert.AreEqual("application/xml", response.Content.Headers.ContentType?.MediaType);

        var xml = await response.Content.ReadAsStringAsync();
        var doc = XDocument.Parse(xml);
        var locs = doc.Descendants(SitemapNs + "loc").Select(e => e.Value).ToList();

        Assert.Contains($"{BaseUrl}/", locs);
        Assert.Contains($"{BaseUrl}/archive", locs);
        Assert.Contains($"{BaseUrl}/tags", locs);
    }

    [TestMethod]
    public async Task PopulatedBlog_SitemapIncludesOnlyPublicPostsTagsAndPublishedPages()
    {
        var releaseId = Guid.NewGuid();
        var sluglessId = Guid.NewGuid();
        var draftId = Guid.NewGuid();
        var aboutPageId = Guid.NewGuid();
        var draftPageId = Guid.NewGuid();

        using (var scope = Server!.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<TemplateDbContext>();
            var adminUser = await db.Users.FirstAsync();

            db.MarkdownDocuments.AddRange(
                new MarkdownDocument
                {
                    Id = releaseId,
                    Title = "AnduinOS 2.0 Released",
                    Content = "Official release announcement.",
                    Slug = "anduinos-2-0-released",
                    Tags = "AnduinOS, C#",
                    IsPublic = true,
                    UserId = adminUser.Id,
                    CreationTime = new DateTime(2026, 12, 1, 8, 0, 0, DateTimeKind.Utc),
                    UpdatedAt = new DateTime(2026, 12, 5, 10, 0, 0, DateTimeKind.Utc)
                },
                new MarkdownDocument
                {
                    Id = sluglessId,
                    Title = "Legacy Post Without Slug",
                    Content = "Legacy post body.",
                    Slug = null,
                    Tags = "anduinos",
                    IsPublic = true,
                    UserId = adminUser.Id,
                    CreationTime = new DateTime(2026, 11, 20, 8, 0, 0, DateTimeKind.Utc),
                    UpdatedAt = new DateTime(2026, 11, 20, 8, 0, 0, DateTimeKind.Utc)
                },
                new MarkdownDocument
                {
                    Id = draftId,
                    Title = "Unpublished Draft",
                    Content = "Internal draft.",
                    Slug = "secret-draft",
                    Tags = "internal-only-tag",
                    IsPublic = false,
                    UserId = adminUser.Id,
                    CreationTime = new DateTime(2026, 12, 6, 8, 0, 0, DateTimeKind.Utc),
                    UpdatedAt = new DateTime(2026, 12, 6, 8, 0, 0, DateTimeKind.Utc)
                });

            db.CustomPages.AddRange(
                new CustomPage
                {
                    Id = aboutPageId,
                    Title = "About News",
                    Slug = "about-news",
                    MetaDescription = "About Aiursoft News",
                    HtmlContent = "<p>About</p>",
                    CssContent = string.Empty,
                    IsPublished = true,
                    CreatedAt = new DateTime(2026, 11, 1, 0, 0, 0, DateTimeKind.Utc),
                    UpdatedAt = new DateTime(2026, 12, 4, 0, 0, 0, DateTimeKind.Utc)
                },
                new CustomPage
                {
                    Id = draftPageId,
                    Title = "Draft Custom Page",
                    Slug = "draft-page",
                    MetaDescription = "Hidden page",
                    HtmlContent = "<p>Hidden</p>",
                    CssContent = string.Empty,
                    IsPublished = false,
                    CreatedAt = new DateTime(2026, 12, 6, 0, 0, 0, DateTimeKind.Utc)
                });

            await db.SaveChangesAsync();
        }

        try
        {
            var response = await Http.GetAsync("/sitemap.xml");
            Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
            var xml = await response.Content.ReadAsStringAsync();
            var doc = XDocument.Parse(xml);

            var urlEntries = doc.Descendants(SitemapNs + "url")
                .ToDictionary(
                    e => e.Element(SitemapNs + "loc")!.Value,
                    e => e.Element(SitemapNs + "lastmod")?.Value);

            // Public slugged post
            var releaseUrl = $"{BaseUrl}/post/2026/12/01/anduinos-2-0-released";
            Assert.IsTrue(urlEntries.ContainsKey(releaseUrl), "Public slugged post missing from sitemap.");
            Assert.AreEqual("2026-12-05", urlEntries[releaseUrl]);

            // Public slugless post
            var sluglessUrl = $"{BaseUrl}/post/{sluglessId}";
            Assert.IsTrue(urlEntries.ContainsKey(sluglessUrl), "Public slugless post missing from sitemap.");
            Assert.AreEqual("2026-11-20", urlEntries[sluglessUrl]);

            // Tags deduplicated case-insensitively and properly escaped
            var anduinosTagUrls = urlEntries.Keys
                .Where(u => u.StartsWith($"{BaseUrl}/tags/", StringComparison.OrdinalIgnoreCase) &&
                            u.EndsWith("/anduinos", StringComparison.OrdinalIgnoreCase))
                .ToList();
            Assert.HasCount(1, anduinosTagUrls, "Case-variant tags must be deduplicated in sitemap.");
            Assert.AreEqual("2026-12-05", urlEntries[anduinosTagUrls[0]]);

            var csharpTagUrl = $"{BaseUrl}/tags/C%23";
            Assert.IsTrue(urlEntries.ContainsKey(csharpTagUrl), "Escaped tag URL missing from sitemap.");

            // Published custom page
            var aboutPageUrl = $"{BaseUrl}/page/about-news";
            Assert.IsTrue(urlEntries.ContainsKey(aboutPageUrl), "Published custom page missing from sitemap.");
            Assert.AreEqual("2026-12-04", urlEntries[aboutPageUrl]);

            // Private drafts, draft tags, and unpublished pages must never leak
            Assert.IsFalse(urlEntries.Keys.Any(u => u.Contains("secret-draft", StringComparison.Ordinal)));
            Assert.IsFalse(urlEntries.Keys.Any(u => u.Contains("internal-only-tag", StringComparison.Ordinal)));
            Assert.IsFalse(urlEntries.Keys.Any(u => u.Contains("draft-page", StringComparison.Ordinal)));
        }
        finally
        {
            using var cleanupScope = Server!.Services.CreateScope();
            var db = cleanupScope.ServiceProvider.GetRequiredService<TemplateDbContext>();
            var docIds = new[] { releaseId, sluglessId, draftId };
            var pageIds = new[] { aboutPageId, draftPageId };
            db.MarkdownDocuments.RemoveRange(db.MarkdownDocuments.Where(d => docIds.Contains(d.Id)));
            db.CustomPages.RemoveRange(db.CustomPages.Where(p => pageIds.Contains(p.Id)));
            await db.SaveChangesAsync();
        }
    }

    [TestMethod]
    public async Task DisallowAllMode_HidesSitemapWithNotFound()
    {
        using var scope = Server!.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<TemplateDbContext>();
        var controller = new SeoController(db, Options.Create(new HandleRobotsOptions { DisallowAll = true }))
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext()
            }
        };

        var result = await controller.Sitemap(CancellationToken.None);
        Assert.IsInstanceOfType<NotFoundResult>(result);
        Assert.AreEqual("no-store", controller.Response.Headers.CacheControl.ToString());
    }
}
