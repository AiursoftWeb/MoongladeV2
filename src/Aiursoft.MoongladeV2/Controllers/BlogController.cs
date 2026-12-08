using System.Globalization;
using Aiursoft.MoongladeV2.Configuration;
using Aiursoft.MoongladeV2.Entities;
using Aiursoft.MoongladeV2.Models;
using Aiursoft.MoongladeV2.Models.BlogViewModels;
using Aiursoft.MoongladeV2.Services;
using Aiursoft.UiStack.Layout;
using Aiursoft.WebTools.Attributes;
using Aiursoft.WebTools.OfficialPlugins;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Aiursoft.MoongladeV2.Controllers;

[LimitPerMin]
public class BlogController(
    TemplateDbContext dbContext,
    MoongladeV2Service moongladeV2Service,
    DocumentLocalizationService localizationService,
    DocumentVectorSearchService vectorSearch,
    SearchRateLimiter rateLimiter,
    GlobalSettingsService globalSettingsService,
    CommentCaptchaService commentCaptchaService,
    ViewCountService viewCountService,
    IOptions<HandleRobotsOptions> robotsOptions) : Controller
{
    private const int PageSize = 10;

    [HttpGet("/")]
    public async Task<IActionResult> Index([FromQuery] int page = 1, [FromQuery] string sort = "recent")
    {
        return await RenderIndexPageAsync(page: page, sort: sort, query: null, tag: null);
    }

    [HttpGet("/search")]
    public async Task<IActionResult> Search([FromQuery(Name = "q")] string? query, [FromQuery] int page = 1, [FromQuery] string sort = "recent")
    {
        return await RenderIndexPageAsync(page: page, sort: sort, query: query, tag: null);
    }

    [HttpGet("/tags")]
    public async Task<IActionResult> Tags()
    {
        var rawDocs = await dbContext.MarkdownDocuments
            .AsNoTracking()
            .Where(d => d.IsPublic && d.Tags != null)
            .Select(d => new { d.Tags, d.CreationTime, d.UpdatedAt })
            .ToListAsync();

        var latestMod = rawDocs.Count > 0
            ? rawDocs.Max(d => d.UpdatedAt > d.CreationTime ? d.UpdatedAt : d.CreationTime)
            : (DateTime?)null;
        if (TryHandleConditionalGet(latestMod))
        {
            return StatusCode(StatusCodes.Status304NotModified);
        }

        var tags = rawDocs
            .SelectMany(d => BlogTagParser.ParseTags(d.Tags))
            .GroupBy(tag => tag, StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(g => g.Count())
            .ThenBy(g => g.Key, StringComparer.CurrentCulture)
            .Select(g => new TagCountViewModel
            {
                Tag = g.Key,
                Count = g.Count()
            })
            .ToArray();

        var ctx = await GetSiteSeoContextAsync();
        var canonicalUrl = $"{ctx.BaseUrl}/tags";
        var description = SeoMetadataExtractor.FitToSeoLimit(
            $"Explore {tags.Length} topics and tags published on {ctx.ProjectName}.");

        var model = new TagsViewModel
        {
            Tags = tags,
            Seo = new UiStackSeoViewModel
            {
                Description = description,
                CanonicalUrl = canonicalUrl,
                Robots = ctx.DisallowAll ? "noindex, nofollow" : null,
                JsonLdScripts =
                [
                    BlogStructuredDataBuilder.BuildCollectionPageJsonLd(
                        ctx.BaseUrl, canonicalUrl, $"Tags - {ctx.ProjectName}", description, ctx.ProjectName),
                    BlogStructuredDataBuilder.BuildBreadcrumbListJsonLd(
                    [
                        (ctx.ProjectName, $"{ctx.BaseUrl}/"),
                        ("Tags", canonicalUrl)
                    ])
                ]
            },
            SocialMeta = SeoMetadataExtractor.BuildSocialMeta(
                type: "website",
                title: $"Tags | {ctx.ProjectName}",
                description: description,
                url: canonicalUrl,
                siteName: ctx.ProjectName,
                heroImageUrl: null,
                renderedHtml: null,
                configuredLogoUrl: ctx.LogoUrl,
                baseUrl: ctx.BaseUrl)
        };
        return this.SimpleView(model);
    }

    [HttpGet("/tags/{tag}")]
    public async Task<IActionResult> Tag([FromRoute] string tag, [FromQuery] int page = 1, [FromQuery] string sort = "recent")
    {
        return await RenderIndexPageAsync(page: page, sort: sort, query: null, tag: tag);
    }

    [HttpGet("/archive")]
    public async Task<IActionResult> Archive()
    {
        var documents = await dbContext.MarkdownDocuments
            .AsNoTracking()
            .Where(d => d.IsPublic)
            .OrderByDescending(d => d.CreationTime)
            .ToListAsync();

        var latestMod = documents.Count > 0
            ? documents.Max(d => d.UpdatedAt > d.CreationTime ? d.UpdatedAt : d.CreationTime)
            : (DateTime?)null;
        if (TryHandleConditionalGet(latestMod))
        {
            return StatusCode(StatusCodes.Status304NotModified);
        }

        var (localizedTitles, _) = await localizationService.LoadLocalizedStringsAsync(documents);
        var localizedAbstracts = await localizationService.LoadLocalizedAbstractsAsync(documents);

        var months = documents
            .GroupBy(d => new DateTime(d.CreationTime.Year, d.CreationTime.Month, 1))
            .OrderByDescending(g => g.Key)
            .Select(group => new ArchiveMonthViewModel
            {
                Label = group.Key.ToString("yyyy MMM", CultureInfo.CurrentCulture),
                Posts = group.Select(d => new BlogPostSummaryViewModel
                {
                    Id = d.Id,
                    Slug = d.Slug,
                    Url = PostUrlService.BuildUrl(d),
                    Title = localizedTitles.TryGetValue(d.Id, out var localizedTitle)
                        ? localizedTitle
                        : d.Title ?? "Untitled",
                    Excerpt = localizedAbstracts.TryGetValue(d.Id, out var abstractStr) && !string.IsNullOrWhiteSpace(abstractStr)
                        ? abstractStr
                        : BuildExcerpt(d.Content ?? string.Empty),
                    PublishedAt = d.CreationTime,
                    ViewCount = viewCountService.GetCount(d.Id),
                    IsFeatured = d.IsFeatured,
                    HeroImageUrl = d.HeroImageUrl,
                    Tags = BlogTagParser.ParseTags(d.Tags)
                }).ToArray()
            })
            .ToArray();

        var ctx = await GetSiteSeoContextAsync();
        var canonicalUrl = $"{ctx.BaseUrl}/archive";
        var description = SeoMetadataExtractor.FitToSeoLimit(
            $"Complete chronological archive of {documents.Count} posts published on {ctx.ProjectName}.");

        var model = new ArchiveViewModel
        {
            TotalPosts = documents.Count,
            Months = months,
            Seo = new UiStackSeoViewModel
            {
                Description = description,
                CanonicalUrl = canonicalUrl,
                Robots = ctx.DisallowAll ? "noindex, nofollow" : null,
                JsonLdScripts =
                [
                    BlogStructuredDataBuilder.BuildCollectionPageJsonLd(
                        ctx.BaseUrl, canonicalUrl, $"Archive - {ctx.ProjectName}", description, ctx.ProjectName),
                    BlogStructuredDataBuilder.BuildBreadcrumbListJsonLd(
                    [
                        (ctx.ProjectName, $"{ctx.BaseUrl}/"),
                        ("Archive", canonicalUrl)
                    ])
                ]
            },
            SocialMeta = SeoMetadataExtractor.BuildSocialMeta(
                type: "website",
                title: $"Archive | {ctx.ProjectName}",
                description: description,
                url: canonicalUrl,
                siteName: ctx.ProjectName,
                heroImageUrl: null,
                renderedHtml: null,
                configuredLogoUrl: ctx.LogoUrl,
                baseUrl: ctx.BaseUrl)
        };
        return this.SimpleView(model);
    }

    [HttpGet("/post/{year:int}/{month:int}/{day:int}/{slug}")]
    public async Task<IActionResult> Post([FromRoute] int year, [FromRoute] int month, [FromRoute] int day, [FromRoute] string slug)
    {
        // Stored historical slugs can predate today's creation rules. Read them
        // as persisted; new and edited slugs still go through PostUrlService.
        if (string.IsNullOrWhiteSpace(slug) || slug.Length > PostUrlService.MaxSlugLength ||
            !DateTime.TryParseExact($"{year:D4}-{month:D2}-{day:D2}", "yyyy-MM-dd",
                CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)) return NotFound();

        var document = await dbContext.MarkdownDocuments
            .AsNoTracking()
            .Include(d => d.User)
            .FirstOrDefaultAsync(d => d.IsPublic && d.CreationTime.Date == date.Date && d.Slug == slug);

        if (document != null) return await BuildPostResultAsync(document);

        var alias = await dbContext.PostSlugAliases.AsNoTracking().Include(a => a.Document)
            .FirstOrDefaultAsync(a => a.PublishedDate == date.Date && a.Slug == slug && a.ExpiresAt > DateTime.UtcNow && a.Document.IsPublic);
        if (alias == null) return NotFound("The post was not found.");
        return RedirectPermanent(PostUrlService.BuildUrl(alias.Document));
    }

    // Compatibility for slug links emitted by earlier MoongladeV2 releases.
    [HttpGet("/post/{slug}")]
    public async Task<IActionResult> LegacyPost([FromRoute] string slug)
    {
        var document = await dbContext.MarkdownDocuments.AsNoTracking()
            .FirstOrDefaultAsync(d => d.IsPublic && d.Slug == slug);
        return document == null ? NotFound() : RedirectPermanent(PostUrlService.BuildUrl(document));
    }

    [HttpGet("/post/{id:guid}")]
    public async Task<IActionResult> PostById([FromRoute] Guid id)
    {
        var document = await dbContext.MarkdownDocuments
            .AsNoTracking()
            .Include(d => d.User)
            .FirstOrDefaultAsync(d => d.IsPublic && d.Id == id);

        if (document == null) return NotFound("The post was not found.");
        if (!string.IsNullOrWhiteSpace(document.Slug)) return RedirectPermanent(PostUrlService.BuildUrl(document));
        return await BuildPostResultAsync(document);
    }

    private async Task<IActionResult> BuildPostResultAsync(MarkdownDocument? document)
    {
        if (document == null)
        {
            return NotFound("The post was not found.");
        }

        var (localizedTitles, localizedContents) = await localizationService.LoadLocalizedStringsAsync([document]);
        var (localizedMetaDescriptions, localizedTimestamps) = await localizationService.LoadLocalizedSeoAsync([document]);
        var localizedAbstracts = await localizationService.LoadLocalizedAbstractsAsync([document]);

        var title = localizedTitles.TryGetValue(document.Id, out var localizedTitle)
            ? localizedTitle
            : document.Title ?? "Untitled";
        var markdownContent = localizedContents.TryGetValue(document.Id, out var localizedContent)
            ? localizedContent
            : document.Content ?? string.Empty;

        var comments = await dbContext.Comments
            .AsNoTracking()
            .Include(c => c.User)
            .Include(c => c.Replies)
                .ThenInclude(r => r.User)
            .Where(c => c.DocumentId == document.Id && c.ParentCommentId == null)
            .OrderByDescending(c => c.CreatedAt)
            .ToListAsync();

        var effectiveDocModified = document.UpdatedAt > document.CreationTime ? document.UpdatedAt : document.CreationTime;
        var lastModified = effectiveDocModified;
        if (localizedTimestamps.TryGetValue(document.Id, out var locAt) && locAt > lastModified)
        {
            lastModified = locAt;
        }

        foreach (var comment in comments)
        {
            if (comment.CreatedAt > lastModified)
            {
                lastModified = comment.CreatedAt;
            }
            foreach (var reply in comment.Replies)
            {
                if (reply.CreatedAt > lastModified)
                {
                    lastModified = reply.CreatedAt;
                }
            }
        }

        if (TryHandleConditionalGet(lastModified))
        {
            return StatusCode(StatusCodes.Status304NotModified);
        }

        var showAuthorInfo = await globalSettingsService.GetBoolSettingAsync(SettingsMap.ShowAuthorInfo);
        var enableComments = await globalSettingsService.GetBoolSettingAsync(SettingsMap.EnableComments);
        var allowAnonymousComments = await globalSettingsService.GetBoolSettingAsync(SettingsMap.AllowAnonymousComments);
        var (captchaImageBase64, captchaToken) = commentCaptchaService.Create(document.Id);
        var viewCount = viewCountService.Increment(document.Id);

        var contentHtml = moongladeV2Service.ConvertMarkdownToHtml(markdownContent);
        var tags = BlogTagParser.ParseTags(document.Tags);
        var authorName = !string.IsNullOrWhiteSpace(document.User.DisplayName)
            ? document.User.DisplayName
            : document.User.UserName ?? "Unknown Author";

        var ctx = await GetSiteSeoContextAsync();
        var canonicalUrl = $"{ctx.BaseUrl}{PostUrlService.BuildUrl(document)}";

        var metaDescription = ResolvePostMetaDescription(
            document,
            localizedMetaDescriptions.GetValueOrDefault(document.Id),
            localizedAbstracts.GetValueOrDefault(document.Id),
            contentHtml,
            title);

        var socialMeta = SeoMetadataExtractor.BuildSocialMeta(
            type: "article",
            title: title,
            description: metaDescription,
            url: canonicalUrl,
            siteName: ctx.ProjectName,
            heroImageUrl: document.HeroImageUrl,
            renderedHtml: contentHtml,
            configuredLogoUrl: ctx.LogoUrl,
            baseUrl: ctx.BaseUrl,
            publishedAt: document.CreationTime,
            modifiedAt: effectiveDocModified,
            author: showAuthorInfo ? authorName : null,
            tags: tags);

        var currentCulture = localizationService.GetCurrentCulture();
        var inLanguage = !string.IsNullOrWhiteSpace(currentCulture)
            ? currentCulture
            : (!string.IsNullOrWhiteSpace(document.SourceCulture)
                ? document.SourceCulture
                : CultureInfo.CurrentCulture.Name);

        var breadcrumbTrail = new List<(string Name, string Url)>
        {
            (ctx.ProjectName, $"{ctx.BaseUrl}/")
        };
        if (tags.Count > 0)
        {
            breadcrumbTrail.Add((tags[0], $"{ctx.BaseUrl}/tags/{Uri.EscapeDataString(tags[0])}"));
        }
        else
        {
            breadcrumbTrail.Add(("Archive", $"{ctx.BaseUrl}/archive"));
        }
        breadcrumbTrail.Add((title, canonicalUrl));

        var seo = new UiStackSeoViewModel
        {
            Description = metaDescription,
            CanonicalUrl = canonicalUrl,
            Robots = ctx.DisallowAll ? "noindex, nofollow" : null,
            JsonLdScripts =
            [
                BlogStructuredDataBuilder.BuildBlogPostingJsonLd(new BlogPostingStructuredData
                {
                    Headline = title,
                    Description = metaDescription,
                    CanonicalUrl = canonicalUrl,
                    BaseUrl = ctx.BaseUrl,
                    SiteName = ctx.ProjectName,
                    PublisherName = ctx.BrandName,
                    PublisherUrl = ctx.BrandHomeUrl,
                    PublisherLogoUrl = ctx.RasterLogoUrl,
                    ImageUrl = socialMeta.ImageUrl,
                    AuthorName = showAuthorInfo ? authorName : null,
                    InLanguage = inLanguage,
                    DatePublished = document.CreationTime,
                    DateModified = effectiveDocModified,
                    WordCount = SeoMetadataExtractor.CountWordsFromHtml(contentHtml),
                    Tags = tags
                }),
                BlogStructuredDataBuilder.BuildBreadcrumbListJsonLd(breadcrumbTrail)
            ]
        };

        var model = new PostViewModel
        {
            PageTitle = title,
            DocumentId = document.Id,
            Title = title,
            AuthorName = authorName,
            AuthorAvatarPath = document.User.AvatarRelativePath,
            PublishedAt = document.CreationTime,
            ViewCount = viewCount,
            HeroImageUrl = document.HeroImageUrl,
            ContentHtml = contentHtml,
            Tags = tags,
            Comments = comments,
            EnableComments = enableComments,
            AllowAnonymousComments = allowAnonymousComments,
            CaptchaImageBase64 = captchaImageBase64,
            CaptchaToken = captchaToken,
            Seo = seo,
            SocialMeta = socialMeta
        };
        ViewBag.ShowAuthorInfo = showAuthorInfo;
        ViewBag.CanonicalUrl = canonicalUrl;
        return this.SimpleView(model, viewName: nameof(Post));
    }

    private async Task<IActionResult> RenderIndexPageAsync(int page, string sort, string? query, string? tag)
    {
        var normalizedSort = string.Equals(sort, "featured", StringComparison.OrdinalIgnoreCase)
            ? "Featured"
            : "Recent";
        var normalizedTag = string.IsNullOrWhiteSpace(tag) ? null : tag.Trim();
        var normalizedQuery = string.IsNullOrWhiteSpace(query) ? null : query.Trim();
        var isSearch = HttpContext.Request.Path.StartsWithSegments("/search", StringComparison.OrdinalIgnoreCase) ||
                       !string.IsNullOrWhiteSpace(normalizedQuery);

        // ── Vector search path (only when no tag filter is active) ──────────
        List<MarkdownDocument>? aiResults = null;
        var usedAi = false;
        var rateLimited = false;
        var aiTotalCount = 0;

        if (!string.IsNullOrWhiteSpace(normalizedQuery) && string.IsNullOrWhiteSpace(normalizedTag))
        {
            var ip = HttpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown";

            if (!rateLimiter.TryConsume(ip))
            {
                rateLimited = true;
            }
            else
            {
                var baseQuery = dbContext.MarkdownDocuments
                    .AsNoTracking()
                    .Where(d => d.IsPublic);

                var aiResult = await vectorSearch.SearchAsync(
                    baseQuery, normalizedQuery, page, PageSize);

                if (aiResult.UsedAi)
                {
                    usedAi = true;
                    aiResults = aiResult.Results;
                    aiTotalCount = aiResult.TotalCount;
                }
            }
        }

        List<MarkdownDocument> pagedPosts;
        int totalPosts;
        List<MarkdownDocument> allFiltered; // used for computing top tags

        if (aiResults != null)
        {
            pagedPosts = aiResults;
            totalPosts = aiTotalCount;
            allFiltered = aiResults;
        }
        else
        {
            var documents = await dbContext.MarkdownDocuments
                .AsNoTracking()
                .Where(d => d.IsPublic)
                .ToListAsync();

            var filtered = documents.AsEnumerable();
            if (!string.IsNullOrWhiteSpace(normalizedTag))
            {
                filtered = filtered.Where(d => BlogTagParser.ContainsTag(d.Tags, normalizedTag));
            }

            if (!string.IsNullOrWhiteSpace(normalizedQuery))
            {
                filtered = filtered.Where(d =>
                    (d.Title?.Contains(normalizedQuery, StringComparison.OrdinalIgnoreCase) ?? false) ||
                    (d.Content?.Contains(normalizedQuery, StringComparison.OrdinalIgnoreCase) ?? false) ||
                    (d.Tags?.Contains(normalizedQuery, StringComparison.OrdinalIgnoreCase) ?? false));
            }

            filtered = normalizedSort switch
            {
                "Featured" => filtered
                    .OrderByDescending(d => d.IsFeatured)
                    .ThenByDescending(d => d.CreationTime),
                _ => filtered
                    .OrderByDescending(d => d.CreationTime)
            };

            allFiltered = filtered.ToList();
            totalPosts = allFiltered.Count;
            var totalPages = Math.Max(1, (int)Math.Ceiling(totalPosts / (double)PageSize));
            var currentPage = Math.Max(1, Math.Min(page, totalPages));
            pagedPosts = allFiltered
                .Skip((currentPage - 1) * PageSize)
                .Take(PageSize)
                .ToList();
        }

        if (!isSearch && allFiltered.Count > 0)
        {
            var latestMod = allFiltered.Max(d => d.UpdatedAt > d.CreationTime ? d.UpdatedAt : d.CreationTime);
            if (TryHandleConditionalGet(latestMod))
            {
                return StatusCode(StatusCodes.Status304NotModified);
            }
        }

        var totalPagesFinal = Math.Max(1, (int)Math.Ceiling(totalPosts / (double)PageSize));
        var currentPageFinal = Math.Max(1, Math.Min(page, totalPagesFinal));

        var (localizedTitles, localizedContents) = await localizationService.LoadLocalizedStringsAsync(pagedPosts);
        var localizedAbstracts = await localizationService.LoadLocalizedAbstractsAsync(pagedPosts);

        var postCards = pagedPosts
            .Select(d =>
            {
                var content = localizedContents.TryGetValue(d.Id, out var localizedContent)
                    ? localizedContent
                    : d.Content ?? string.Empty;
                var title = localizedTitles.TryGetValue(d.Id, out var localizedTitle)
                    ? localizedTitle
                    : d.Title ?? "Untitled";
                var excerpt = localizedAbstracts.TryGetValue(d.Id, out var abstractStr) && !string.IsNullOrWhiteSpace(abstractStr)
                    ? abstractStr
                    : BuildExcerpt(content);

                return new BlogPostSummaryViewModel
                {
                    Id = d.Id,
                    Slug = d.Slug,
                    Url = PostUrlService.BuildUrl(d),
                    Title = title,
                    Excerpt = excerpt,
                    PublishedAt = d.CreationTime,
                    ViewCount = viewCountService.GetCount(d.Id),
                    IsFeatured = d.IsFeatured,
                    HeroImageUrl = d.HeroImageUrl,
                    Tags = BlogTagParser.ParseTags(d.Tags)
                };
            })
            .ToArray();

        var topTags = allFiltered
            .SelectMany(d => BlogTagParser.ParseTags(d.Tags))
            .GroupBy(tagName => tagName, StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(g => g.Count())
            .ThenBy(g => g.Key, StringComparer.CurrentCulture)
            .Take(30)
            .Select(g => new TagCountViewModel
            {
                Tag = g.Key,
                Count = g.Count()
            })
            .ToArray();

        var ctx = await GetSiteSeoContextAsync();
        var pageTitle = BuildIndexPageTitle(normalizedTag, normalizedQuery, currentPageFinal);
        UiStackSeoViewModel seo;
        SocialMetaViewModel? socialMeta = null;

        if (isSearch)
        {
            var searchDesc = string.IsNullOrWhiteSpace(normalizedQuery)
                ? $"Search blog posts on {ctx.ProjectName}."
                : $"Search results for \"{normalizedQuery}\" on {ctx.ProjectName}.";
            seo = new UiStackSeoViewModel
            {
                Description = SeoMetadataExtractor.FitToSeoLimit(searchDesc),
                Robots = "noindex, nofollow"
            };
        }
        else if (!string.IsNullOrWhiteSpace(normalizedTag))
        {
            var baseTagUrl = $"{ctx.BaseUrl}/tags/{Uri.EscapeDataString(normalizedTag)}";
            var canonicalUrl = currentPageFinal > 1 ? $"{baseTagUrl}?page={currentPageFinal}" : baseTagUrl;
            var description = SeoMetadataExtractor.FitToSeoLimit(
                $"Browse {totalPosts} posts tagged \"{normalizedTag}\" on {ctx.ProjectName}.");
            var firstHero = postCards.Select(p => p.HeroImageUrl).FirstOrDefault(SeoMetadataExtractor.IsRasterImageUrl);

            seo = new UiStackSeoViewModel
            {
                Description = description,
                CanonicalUrl = canonicalUrl,
                Robots = ctx.DisallowAll ? "noindex, nofollow" : null,
                JsonLdScripts =
                [
                    BlogStructuredDataBuilder.BuildCollectionPageJsonLd(
                        ctx.BaseUrl, canonicalUrl, $"Tag: {normalizedTag} - {ctx.ProjectName}", description, ctx.ProjectName),
                    BlogStructuredDataBuilder.BuildBreadcrumbListJsonLd(
                    [
                        (ctx.ProjectName, $"{ctx.BaseUrl}/"),
                        ("Tags", $"{ctx.BaseUrl}/tags"),
                        (normalizedTag, baseTagUrl)
                    ])
                ]
            };
            socialMeta = SeoMetadataExtractor.BuildSocialMeta(
                type: "website",
                title: $"{pageTitle} | {ctx.ProjectName}",
                description: description,
                url: canonicalUrl,
                siteName: ctx.ProjectName,
                heroImageUrl: firstHero,
                renderedHtml: null,
                configuredLogoUrl: ctx.LogoUrl,
                baseUrl: ctx.BaseUrl);
        }
        else
        {
            var canonicalUrl = currentPageFinal > 1 ? $"{ctx.BaseUrl}/?page={currentPageFinal}" : $"{ctx.BaseUrl}/";
            var description = SeoMetadataExtractor.FitToSeoLimit(
                $"{ctx.ProjectName} — Latest articles, announcements, and technical updates from {ctx.BrandName}.");

            seo = new UiStackSeoViewModel
            {
                Description = description,
                CanonicalUrl = canonicalUrl,
                Robots = ctx.DisallowAll ? "noindex, nofollow" : null,
                JsonLdScripts =
                [
                    BlogStructuredDataBuilder.BuildWebSiteJsonLd(
                        ctx.BaseUrl, ctx.ProjectName, description, ctx.BrandName, ctx.BrandHomeUrl, ctx.RasterLogoUrl),
                    BlogStructuredDataBuilder.BuildBlogJsonLd(
                        ctx.BaseUrl, ctx.ProjectName, description, ctx.BrandName, ctx.BrandHomeUrl, ctx.RasterLogoUrl)
                ]
            };
            socialMeta = SeoMetadataExtractor.BuildSocialMeta(
                type: "website",
                title: currentPageFinal > 1 ? $"{pageTitle} | {ctx.ProjectName}" : ctx.ProjectName,
                description: description,
                url: canonicalUrl,
                siteName: ctx.ProjectName,
                heroImageUrl: null,
                renderedHtml: null,
                configuredLogoUrl: ctx.LogoUrl,
                baseUrl: ctx.BaseUrl);
        }

        var model = new IndexViewModel
        {
            PageTitle = pageTitle,
            SortBy = normalizedSort,
            SearchQuery = normalizedQuery,
            CurrentTag = normalizedTag,
            TotalPosts = totalPosts,
            CurrentPage = currentPageFinal,
            TotalPages = totalPagesFinal,
            Posts = postCards,
            TopTags = topTags,
            UsedAiSearch = usedAi,
            RateLimited = rateLimited,
            Seo = seo,
            SocialMeta = socialMeta
        };
        return this.SimpleView(model, viewName: nameof(Index));
    }

    private static string ResolvePostMetaDescription(
        MarkdownDocument document,
        string? localizedMetaDescription,
        string? localizedAbstract,
        string contentHtml,
        string title)
    {
        if (!string.IsNullOrWhiteSpace(localizedMetaDescription))
        {
            return SeoMetadataExtractor.FitToSeoLimit(localizedMetaDescription);
        }

        if (!string.IsNullOrWhiteSpace(document.MetaDescription))
        {
            return SeoMetadataExtractor.FitToSeoLimit(document.MetaDescription);
        }

        if (!string.IsNullOrWhiteSpace(localizedAbstract))
        {
            return SeoMetadataExtractor.FitToSeoLimit(localizedAbstract);
        }

        var extracted = SeoMetadataExtractor.ExtractDescriptionFromHtml(contentHtml);
        return string.IsNullOrWhiteSpace(extracted)
            ? SeoMetadataExtractor.TruncateAtWordBoundary(title)
            : extracted;
    }

    private bool TryHandleConditionalGet(DateTime? lastModifiedUtc)
    {
        if (lastModifiedUtc is not { } dt || dt <= DateTime.MinValue)
        {
            return false;
        }

        var utc = dt.Kind == DateTimeKind.Utc ? dt : dt.ToUniversalTime();
        var truncated = new DateTime(utc.Year, utc.Month, utc.Day, utc.Hour, utc.Minute, utc.Second, DateTimeKind.Utc);
        Response.Headers.LastModified = truncated.ToString("R", CultureInfo.InvariantCulture);

        if (User.Identity?.IsAuthenticated == true)
        {
            return false;
        }

        if (!HttpMethods.IsGet(Request.Method) && !HttpMethods.IsHead(Request.Method))
        {
            return false;
        }

        if (Request.Headers.TryGetValue("If-Modified-Since", out var imsValues) &&
            DateTimeOffset.TryParse(
                imsValues.ToString(),
                CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
                out var since) &&
            truncated <= since.UtcDateTime)
        {
            return true;
        }

        return false;
    }

    private async Task<SiteSeoContext> GetSiteSeoContextAsync()
    {
        var baseUrl = SeoMetadataExtractor.GetPublicBaseUrl(Request);
        var projectName = await globalSettingsService.GetSettingValueAsync(SettingsMap.ProjectName);
        var brandName = await globalSettingsService.GetSettingValueAsync(SettingsMap.BrandName);
        var brandHomeUrl = await globalSettingsService.GetSettingValueAsync(SettingsMap.BrandHomeUrl);
        var logoUrl = await globalSettingsService.GetLogoUrlAsync();
        var rasterLogoUrl = SeoMetadataExtractor.IsRasterImageUrl(logoUrl)
            ? SeoMetadataExtractor.ResolveAbsoluteUrl(logoUrl, baseUrl)
            : $"{baseUrl.TrimEnd('/')}/apple-touch-icon.png";

        var resolvedProject = string.IsNullOrWhiteSpace(projectName) ? "MoongladeV2" : projectName.Trim();
        var resolvedBrand = string.IsNullOrWhiteSpace(brandName) ? resolvedProject : brandName.Trim();

        return new SiteSeoContext(
            BaseUrl: baseUrl,
            ProjectName: resolvedProject,
            BrandName: resolvedBrand,
            BrandHomeUrl: brandHomeUrl,
            LogoUrl: logoUrl,
            RasterLogoUrl: rasterLogoUrl,
            DisallowAll: robotsOptions.Value.DisallowAll);
    }

    private sealed record SiteSeoContext(
        string BaseUrl,
        string ProjectName,
        string BrandName,
        string BrandHomeUrl,
        string LogoUrl,
        string? RasterLogoUrl,
        bool DisallowAll);

    private static string BuildIndexPageTitle(string? tag, string? query, int currentPage)
    {
        if (!string.IsNullOrWhiteSpace(tag))
        {
            return currentPage > 1 ? $"Tag: {tag} - Page {currentPage}" : $"Tag: {tag}";
        }

        if (!string.IsNullOrWhiteSpace(query))
        {
            return $"Search: {query}";
        }

        return currentPage > 1 ? $"Page {currentPage}" : "Latest Posts";
    }

    private static string BuildExcerpt(string markdown) =>
        BlogExcerptHelper.BuildExcerpt(markdown);
}
