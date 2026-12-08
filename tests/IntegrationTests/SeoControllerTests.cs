using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Aiursoft.MoongladeV2.Controllers;
using Aiursoft.MoongladeV2.Entities;
using Aiursoft.MoongladeV2.Services;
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
    public async Task LegacyIndexHtml_RedirectsPermanentlyToRoot()
    {
        var response = await Http.GetAsync("/index.html");
        Assert.AreEqual(HttpStatusCode.MovedPermanently, response.StatusCode);
        Assert.AreEqual("/", response.Headers.Location?.ToString());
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
                    MetaDescription = "AnduinOS 2.0 ships with Ubuntu 26.10, GNOME 51, and full Secure Boot support.",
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

            var releaseUrl = $"{BaseUrl}/post/2026/12/01/anduinos-2-0-released";
            Assert.IsTrue(urlEntries.ContainsKey(releaseUrl), "Public slugged post missing from sitemap.");
            Assert.AreEqual("2026-12-05", urlEntries[releaseUrl]);

            var sluglessUrl = $"{BaseUrl}/post/{sluglessId}";
            Assert.IsTrue(urlEntries.ContainsKey(sluglessUrl), "Public slugless post missing from sitemap.");
            Assert.AreEqual("2026-11-20", urlEntries[sluglessUrl]);

            var anduinosTagUrls = urlEntries.Keys
                .Where(u => u.StartsWith($"{BaseUrl}/tags/", StringComparison.OrdinalIgnoreCase) &&
                            u.EndsWith("/anduinos", StringComparison.OrdinalIgnoreCase))
                .ToList();
            Assert.HasCount(1, anduinosTagUrls, "Case-variant tags must be deduplicated in sitemap.");
            Assert.AreEqual("2026-12-05", urlEntries[anduinosTagUrls[0]]);

            var csharpTagUrl = $"{BaseUrl}/tags/C%23";
            Assert.IsTrue(urlEntries.ContainsKey(csharpTagUrl), "Escaped tag URL missing from sitemap.");

            var aboutPageUrl = $"{BaseUrl}/page/about-news";
            Assert.IsTrue(urlEntries.ContainsKey(aboutPageUrl), "Published custom page missing from sitemap.");
            Assert.AreEqual("2026-12-04", urlEntries[aboutPageUrl]);

            Assert.IsFalse(urlEntries.Keys.Any(u => u.Contains("secret-draft", StringComparison.Ordinal)));
            Assert.IsFalse(urlEntries.Keys.Any(u => u.Contains("internal-only-tag", StringComparison.Ordinal)));
            Assert.IsFalse(urlEntries.Keys.Any(u => u.Contains("draft-page", StringComparison.Ordinal)));

            // /llms.txt includes public posts (with AI meta description), tags, pages, and excludes drafts
            var llmsResponse = await Http.GetAsync("/llms.txt");
            Assert.AreEqual(HttpStatusCode.OK, llmsResponse.StatusCode);
            Assert.AreEqual("text/plain", llmsResponse.Content.Headers.ContentType?.MediaType);
            var llmsBody = await llmsResponse.Content.ReadAsStringAsync();
            Assert.Contains($"- [AnduinOS 2.0 Released]({releaseUrl}) (2026-12-01): AnduinOS 2.0 ships with Ubuntu 26.10, GNOME 51, and full Secure Boot support.", llmsBody, StringComparison.Ordinal);
            Assert.Contains($"- [About News]({aboutPageUrl}): About Aiursoft News", llmsBody, StringComparison.Ordinal);
            Assert.Contains($"{BaseUrl}/sitemap.xml", llmsBody, StringComparison.Ordinal);
            Assert.DoesNotContain("secret-draft", llmsBody, StringComparison.Ordinal);
            Assert.DoesNotContain("draft-page", llmsBody, StringComparison.Ordinal);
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
    public async Task PublicPages_EmitCompleteSeoMetadataJsonLdSocialCardsAndConditional304()
    {
        var postId = Guid.NewGuid();
        var pageId = Guid.NewGuid();
        var publishedAt = new DateTime(2026, 12, 1, 9, 0, 0, DateTimeKind.Utc);
        var updatedAt = new DateTime(2026, 12, 3, 12, 30, 0, DateTimeKind.Utc);

        using (var scope = Server!.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<TemplateDbContext>();
            var adminUser = await db.Users.FirstAsync();

            db.MarkdownDocuments.Add(new MarkdownDocument
            {
                Id = postId,
                Title = "Deep Dive Into MoongladeV2 SEO",
                Content = "This article covers canonical URLs, JSON-LD, and image lazy loading.\n\n![Diagram](/images/diagram.png)",
                MetaDescription = "MoongladeV2 adds UiStack SEO tags, BlogPosting JSON-LD, and AI meta descriptions.",
                Slug = "deep-dive-into-moongladev2-seo",
                Tags = "SEO, ASP.NET",
                HeroImageUrl = "/images/hero-seo.png",
                IsPublic = true,
                UserId = adminUser.Id,
                CreationTime = publishedAt,
                UpdatedAt = updatedAt
            });

            db.CustomPages.Add(new CustomPage
            {
                Id = pageId,
                Title = "Privacy Policy",
                Slug = "privacy-policy",
                MetaDescription = "How Aiursoft News protects reader privacy.",
                HtmlContent = "<h1>Privacy</h1><p>We respect your privacy.</p>",
                CssContent = string.Empty,
                IsPublished = true,
                CreatedAt = publishedAt,
                UpdatedAt = updatedAt
            });

            await db.SaveChangesAsync();
        }

        try
        {
            // 1. Homepage: H1, canonical, meta description, WebSite + Blog JSON-LD, OG/Twitter, Last-Modified, no page=0
            var homeRes = await Http.GetAsync("/");
            Assert.AreEqual(HttpStatusCode.OK, homeRes.StatusCode);
            Assert.IsNotNull(homeRes.Content.Headers.LastModified, "Homepage should emit Last-Modified.");
            var homeHtml = await homeRes.Content.ReadAsStringAsync();
            Assert.Contains("<h1 ", homeHtml, StringComparison.Ordinal);
            Assert.Contains($"rel=\"canonical\" href=\"{BaseUrl}/\"", homeHtml, StringComparison.Ordinal);
            Assert.Contains("<meta name=\"description\"", homeHtml, StringComparison.Ordinal);
            Assert.Contains("property=\"og:title\"", homeHtml, StringComparison.Ordinal);
            Assert.Contains("name=\"twitter:card\"", homeHtml, StringComparison.Ordinal);
            Assert.Contains("\"@type\":\"WebSite\"", homeHtml, StringComparison.Ordinal);
            Assert.Contains("\"@type\":\"Blog\"", homeHtml, StringComparison.Ordinal);
            Assert.DoesNotContain("page=0", homeHtml, StringComparison.Ordinal);

            // Sort variant canonicalizes to clean root URL
            var featuredRes = await Http.GetAsync("/?sort=featured&page=1");
            Assert.AreEqual(HttpStatusCode.OK, featuredRes.StatusCode);
            var featuredHtml = await featuredRes.Content.ReadAsStringAsync();
            Assert.Contains($"rel=\"canonical\" href=\"{BaseUrl}/\"", featuredHtml, StringComparison.Ordinal);

            // 2. Search page: noindex, nofollow
            var searchRes = await Http.GetAsync("/search?q=moonglade");
            Assert.AreEqual(HttpStatusCode.OK, searchRes.StatusCode);
            var searchHtml = await searchRes.Content.ReadAsStringAsync();
            Assert.Contains("name=\"robots\" content=\"noindex, nofollow\"", searchHtml, StringComparison.Ordinal);

            // 3. Article page: AI meta description, BlogPosting + BreadcrumbList JSON-LD, article OG tags, hero fetchpriority, lazy body img, 304
            var postUrl = "/post/2026/12/01/deep-dive-into-moongladev2-seo";
            var postRes = await Http.GetAsync(postUrl);
            Assert.AreEqual(HttpStatusCode.OK, postRes.StatusCode);
            Assert.IsNotNull(postRes.Content.Headers.LastModified);
            var postHtml = await postRes.Content.ReadAsStringAsync();
            Assert.Contains("MoongladeV2 adds UiStack SEO tags, BlogPosting JSON-LD, and AI meta descriptions.", postHtml, StringComparison.Ordinal);
            Assert.Contains($"rel=\"canonical\" href=\"{BaseUrl}{postUrl}\"", postHtml, StringComparison.Ordinal);
            Assert.Contains("property=\"og:type\" content=\"article\"", postHtml, StringComparison.Ordinal);
            Assert.Contains($"property=\"og:image\" content=\"{BaseUrl}/images/hero-seo.png\"", postHtml, StringComparison.Ordinal);
            Assert.Contains("name=\"twitter:card\" content=\"summary_large_image\"", postHtml, StringComparison.Ordinal);
            Assert.Contains("property=\"article:published_time\"", postHtml, StringComparison.Ordinal);
            Assert.Contains("property=\"article:modified_time\"", postHtml, StringComparison.Ordinal);
            Assert.Contains("fetchpriority=\"high\" decoding=\"async\"", postHtml, StringComparison.Ordinal);
            Assert.Contains("loading=\"lazy\"", postHtml, StringComparison.Ordinal);

            var ldMatches = Regex.Matches(postHtml, @"<script\s+type=""application/ld\+json""[^>]*>(.*?)</script>", RegexOptions.Singleline | RegexOptions.IgnoreCase);
            Assert.IsTrue(ldMatches.Count >= 2, "Post page should emit BlogPosting and BreadcrumbList JSON-LD.");
            var ldTypes = ldMatches.Select(m => JsonDocument.Parse(m.Groups[1].Value).RootElement.GetProperty("@type").GetString()).ToList();
            Assert.Contains("BlogPosting", ldTypes);
            Assert.Contains("BreadcrumbList", ldTypes);

            // Anonymous conditional GET with If-Modified-Since returns 304 Not Modified
            using var conditionalReq = new HttpRequestMessage(HttpMethod.Get, postUrl);
            conditionalReq.Headers.IfModifiedSince = postRes.Content.Headers.LastModified;
            var conditionalRes = await Http.SendAsync(conditionalReq);
            Assert.AreEqual(HttpStatusCode.NotModified, conditionalRes.StatusCode);

            // 4. Archive & Tags pages
            var archiveRes = await Http.GetAsync("/archive");
            Assert.AreEqual(HttpStatusCode.OK, archiveRes.StatusCode);
            var archiveHtml = await archiveRes.Content.ReadAsStringAsync();
            Assert.Contains($"rel=\"canonical\" href=\"{BaseUrl}/archive\"", archiveHtml, StringComparison.Ordinal);
            Assert.Contains("\"@type\":\"CollectionPage\"", archiveHtml, StringComparison.Ordinal);

            var tagsRes = await Http.GetAsync("/tags");
            Assert.AreEqual(HttpStatusCode.OK, tagsRes.StatusCode);
            var tagsHtml = await tagsRes.Content.ReadAsStringAsync();
            Assert.Contains($"rel=\"canonical\" href=\"{BaseUrl}/tags\"", tagsHtml, StringComparison.Ordinal);
            Assert.Contains("\"@type\":\"CollectionPage\"", tagsHtml, StringComparison.Ordinal);

            // 5. Custom page: single meta description, canonical, WebPage JSON-LD, 304
            var pageRes = await Http.GetAsync("/page/privacy-policy");
            Assert.AreEqual(HttpStatusCode.OK, pageRes.StatusCode);
            Assert.IsNotNull(pageRes.Content.Headers.LastModified);
            var pageHtml = await pageRes.Content.ReadAsStringAsync();
            Assert.Contains($"rel=\"canonical\" href=\"{BaseUrl}/page/privacy-policy\"", pageHtml, StringComparison.Ordinal);
            Assert.Contains("\"@type\":\"WebPage\"", pageHtml, StringComparison.Ordinal);
            var descCount = Regex.Matches(pageHtml, @"<meta\s+name=""description""", RegexOptions.IgnoreCase).Count;
            Assert.AreEqual(1, descCount, "Custom page must emit exactly one meta description tag.");

            using var pageCondReq = new HttpRequestMessage(HttpMethod.Get, "/page/privacy-policy");
            pageCondReq.Headers.IfModifiedSince = pageRes.Content.Headers.LastModified;
            var pageCondRes = await Http.SendAsync(pageCondReq);
            Assert.AreEqual(HttpStatusCode.NotModified, pageCondRes.StatusCode);
        }
        finally
        {
            using var cleanupScope = Server!.Services.CreateScope();
            var db = cleanupScope.ServiceProvider.GetRequiredService<TemplateDbContext>();
            db.MarkdownDocuments.RemoveRange(db.MarkdownDocuments.Where(d => d.Id == postId));
            db.CustomPages.RemoveRange(db.CustomPages.Where(p => p.Id == pageId));
            await db.SaveChangesAsync();
        }
    }

    [TestMethod]
    public async Task DisallowAllMode_HidesSitemapAndLlmsTxtWithNotFound()
    {
        using var scope = Server!.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<TemplateDbContext>();
        var settings = scope.ServiceProvider.GetRequiredService<GlobalSettingsService>();
        var controller = new SeoController(db, settings, Options.Create(new HandleRobotsOptions { DisallowAll = true }))
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext()
            }
        };

        var sitemapResult = await controller.Sitemap(CancellationToken.None);
        Assert.IsInstanceOfType<NotFoundResult>(sitemapResult);
        Assert.AreEqual("no-store", controller.Response.Headers.CacheControl.ToString());

        var llmsResult = await controller.LlmsTxt(CancellationToken.None);
        Assert.IsInstanceOfType<NotFoundResult>(llmsResult);
        Assert.AreEqual("no-store", controller.Response.Headers.CacheControl.ToString());
    }
}
