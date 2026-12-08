using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace Aiursoft.MoongladeV2.Services;

public sealed record BlogPostingStructuredData
{
    public required string Headline { get; init; }
    public string? Description { get; init; }
    public required string CanonicalUrl { get; init; }
    public required string BaseUrl { get; init; }
    public string? SiteName { get; init; }
    public string? PublisherName { get; init; }
    public string? PublisherUrl { get; init; }
    public string? PublisherLogoUrl { get; init; }
    public string? ImageUrl { get; init; }
    public string? AuthorName { get; init; }
    public string? InLanguage { get; init; }
    public DateTime DatePublished { get; init; }
    public DateTime DateModified { get; init; }
    public int WordCount { get; init; }
    public IReadOnlyList<string> Tags { get; init; } = [];
}

public static class BlogStructuredDataBuilder
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        WriteIndented = false
    };

    public static string BuildBlogPostingJsonLd(BlogPostingStructuredData data)
    {
        var normalizedBaseUrl = NormalizeBaseUrl(data.BaseUrl);
        var siteName = NormalizeText(data.SiteName);
        var publisherName = NormalizeText(data.PublisherName) ?? siteName;
        var publisherUrl = NormalizeHttpUrl(data.PublisherUrl);
        var publisherLogo = NormalizeHttpUrl(data.PublisherLogoUrl);
        var imageUrl = NormalizeHttpUrl(data.ImageUrl);

        var payload = new Dictionary<string, object>
        {
            ["@context"] = "https://schema.org",
            ["@type"] = "BlogPosting",
            ["headline"] = data.Headline.Trim(),
            ["url"] = data.CanonicalUrl,
            ["mainEntityOfPage"] = new Dictionary<string, object>
            {
                ["@type"] = "WebPage",
                ["@id"] = data.CanonicalUrl
            }
        };

        AddIfNotNull(payload, "description", NormalizeText(data.Description));
        AddIfNotNull(payload, "image", imageUrl);
        AddIfNotNull(payload, "inLanguage", NormalizeText(data.InLanguage));

        if (data.DatePublished > DateTime.MinValue)
        {
            payload["datePublished"] = ToIso8601Utc(data.DatePublished);
        }

        var effectiveModified = data.DateModified > data.DatePublished ? data.DateModified : data.DatePublished;
        if (effectiveModified > DateTime.MinValue)
        {
            payload["dateModified"] = ToIso8601Utc(effectiveModified);
        }

        if (data.WordCount > 0)
        {
            payload["wordCount"] = data.WordCount;
        }

        var normalizedTags = data.Tags
            .Where(t => !string.IsNullOrWhiteSpace(t))
            .Select(t => t.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        if (normalizedTags.Length > 0)
        {
            payload["keywords"] = string.Join(", ", normalizedTags);
            payload["articleSection"] = normalizedTags[0];
        }

        var authorName = NormalizeText(data.AuthorName);
        if (authorName != null)
        {
            payload["author"] = new Dictionary<string, object>
            {
                ["@type"] = "Person",
                ["name"] = authorName
            };
        }

        if (siteName != null && normalizedBaseUrl != null)
        {
            payload["isPartOf"] = new Dictionary<string, object>
            {
                ["@type"] = "Blog",
                ["name"] = siteName,
                ["url"] = $"{normalizedBaseUrl}/"
            };
        }

        if (publisherName != null)
        {
            var publisher = BuildOrganization(publisherName, publisherUrl, publisherLogo);
            payload["publisher"] = publisher;
        }

        return JsonSerializer.Serialize(payload, JsonOptions);
    }

    public static string BuildWebSiteJsonLd(
        string baseUrl,
        string? siteName,
        string? description,
        string? publisherName,
        string? publisherUrl,
        string? publisherLogoUrl)
    {
        var normalizedBaseUrl = NormalizeBaseUrl(baseUrl) ?? "https://localhost";
        var resolvedSiteName = NormalizeText(siteName) ?? "MoongladeV2";
        var resolvedPublisherName = NormalizeText(publisherName) ?? resolvedSiteName;

        var payload = new Dictionary<string, object>
        {
            ["@context"] = "https://schema.org",
            ["@type"] = "WebSite",
            ["name"] = resolvedSiteName,
            ["url"] = $"{normalizedBaseUrl}/",
            ["publisher"] = BuildOrganization(
                resolvedPublisherName,
                NormalizeHttpUrl(publisherUrl),
                NormalizeHttpUrl(publisherLogoUrl)),
            ["potentialAction"] = new Dictionary<string, object>
            {
                ["@type"] = "SearchAction",
                ["target"] = $"{normalizedBaseUrl}/search?q={{search_term_string}}",
                ["query-input"] = "required name=search_term_string"
            }
        };
        AddIfNotNull(payload, "description", NormalizeText(description));
        return JsonSerializer.Serialize(payload, JsonOptions);
    }

    public static string BuildBlogJsonLd(
        string baseUrl,
        string? siteName,
        string? description,
        string? publisherName,
        string? publisherUrl,
        string? publisherLogoUrl)
    {
        var normalizedBaseUrl = NormalizeBaseUrl(baseUrl) ?? "https://localhost";
        var resolvedSiteName = NormalizeText(siteName) ?? "MoongladeV2";
        var resolvedPublisherName = NormalizeText(publisherName) ?? resolvedSiteName;

        var payload = new Dictionary<string, object>
        {
            ["@context"] = "https://schema.org",
            ["@type"] = "Blog",
            ["name"] = resolvedSiteName,
            ["url"] = $"{normalizedBaseUrl}/",
            ["publisher"] = BuildOrganization(
                resolvedPublisherName,
                NormalizeHttpUrl(publisherUrl),
                NormalizeHttpUrl(publisherLogoUrl))
        };
        AddIfNotNull(payload, "description", NormalizeText(description));
        return JsonSerializer.Serialize(payload, JsonOptions);
    }

    public static string BuildCollectionPageJsonLd(
        string baseUrl,
        string canonicalUrl,
        string name,
        string? description,
        string? siteName)
    {
        var normalizedBaseUrl = NormalizeBaseUrl(baseUrl) ?? "https://localhost";
        var payload = new Dictionary<string, object>
        {
            ["@context"] = "https://schema.org",
            ["@type"] = "CollectionPage",
            ["name"] = name.Trim(),
            ["url"] = canonicalUrl
        };
        AddIfNotNull(payload, "description", NormalizeText(description));
        var resolvedSite = NormalizeText(siteName);
        if (resolvedSite != null)
        {
            payload["isPartOf"] = new Dictionary<string, object>
            {
                ["@type"] = "WebSite",
                ["name"] = resolvedSite,
                ["url"] = $"{normalizedBaseUrl}/"
            };
        }
        return JsonSerializer.Serialize(payload, JsonOptions);
    }

    public static string BuildWebPageJsonLd(
        string baseUrl,
        string canonicalUrl,
        string name,
        string? description,
        string? siteName,
        DateTime? datePublished = null,
        DateTime? dateModified = null)
    {
        var normalizedBaseUrl = NormalizeBaseUrl(baseUrl) ?? "https://localhost";
        var payload = new Dictionary<string, object>
        {
            ["@context"] = "https://schema.org",
            ["@type"] = "WebPage",
            ["name"] = name.Trim(),
            ["url"] = canonicalUrl
        };
        AddIfNotNull(payload, "description", NormalizeText(description));
        if (datePublished is { } pub && pub > DateTime.MinValue)
        {
            payload["datePublished"] = ToIso8601Utc(pub);
        }
        if (dateModified is { } mod && mod > DateTime.MinValue)
        {
            payload["dateModified"] = ToIso8601Utc(mod);
        }
        var resolvedSite = NormalizeText(siteName);
        if (resolvedSite != null)
        {
            payload["isPartOf"] = new Dictionary<string, object>
            {
                ["@type"] = "WebSite",
                ["name"] = resolvedSite,
                ["url"] = $"{normalizedBaseUrl}/"
            };
        }
        return JsonSerializer.Serialize(payload, JsonOptions);
    }

    public static string BuildBreadcrumbListJsonLd(IReadOnlyList<(string Name, string Url)> trail)
    {
        var items = new List<Dictionary<string, object>>(trail.Count);
        var pos = 1;
        foreach (var (name, url) in trail)
        {
            if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(url))
            {
                continue;
            }

            items.Add(new Dictionary<string, object>
            {
                ["@type"] = "ListItem",
                ["position"] = pos++,
                ["name"] = name.Trim(),
                ["item"] = url
            });
        }

        var payload = new Dictionary<string, object>
        {
            ["@context"] = "https://schema.org",
            ["@type"] = "BreadcrumbList",
            ["itemListElement"] = items
        };
        return JsonSerializer.Serialize(payload, JsonOptions);
    }

    private static Dictionary<string, object> BuildOrganization(string name, string? url, string? logoUrl)
    {
        var org = new Dictionary<string, object>
        {
            ["@type"] = "Organization",
            ["name"] = name
        };
        AddIfNotNull(org, "url", url);
        if (logoUrl != null)
        {
            org["logo"] = new Dictionary<string, object>
            {
                ["@type"] = "ImageObject",
                ["url"] = logoUrl
            };
        }
        return org;
    }

    private static string ToIso8601Utc(DateTime dt) =>
        dt.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);

    private static string? NormalizeBaseUrl(string? baseUrl) =>
        string.IsNullOrWhiteSpace(baseUrl) ? null : baseUrl.Trim().TrimEnd('/');

    private static string? NormalizeText(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static string? NormalizeHttpUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url))
        {
            return null;
        }

        var trimmed = url.Trim();
        return Uri.TryCreate(trimmed, UriKind.Absolute, out var uri) &&
               (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps)
            ? trimmed
            : null;
    }

    private static void AddIfNotNull(Dictionary<string, object> target, string key, object? value)
    {
        if (value != null)
        {
            target[key] = value;
        }
    }
}
