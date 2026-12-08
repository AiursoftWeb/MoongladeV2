using System.Globalization;
using System.Net;
using System.Text.RegularExpressions;
using Aiursoft.MoongladeV2.Models;
using Markdig;

namespace Aiursoft.MoongladeV2.Services;

public static partial class SeoMetadataExtractor
{
    public const int DefaultMaxDescriptionLength = 160;

    private static readonly MarkdownPipeline PlainTextPipeline = new MarkdownPipelineBuilder()
        .UseAdvancedExtensions()
        .DisableHtml()
        .Build();

    public static string GetPublicBaseUrl(HttpRequest request)
    {
        var scheme = string.IsNullOrWhiteSpace(request.Scheme) ? "https" : request.Scheme;
        var host = request.Host.Value;
        return string.IsNullOrWhiteSpace(host) ? "https://localhost" : $"{scheme}://{host}";
    }

    public static string? ExtractFirstImageUrlFromHtml(string? html, string baseUrl)
    {
        if (string.IsNullOrWhiteSpace(html))
        {
            return null;
        }

        foreach (Match match in ImgSrcRegex().Matches(html))
        {
            var rawSrc = WebUtility.HtmlDecode(match.Groups[1].Value).Trim();
            if (!IsRasterImageUrl(rawSrc))
            {
                continue;
            }

            var resolved = ResolveAbsoluteUrl(rawSrc, baseUrl);
            if (!string.IsNullOrWhiteSpace(resolved))
            {
                return resolved;
            }
        }

        return null;
    }

    public static bool IsRasterImageUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url))
        {
            return false;
        }

        var trimmed = url.Trim();
        if (trimmed.StartsWith("data:", StringComparison.OrdinalIgnoreCase) ||
            trimmed.StartsWith("javascript:", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var pathPart = trimmed;
        var queryIndex = pathPart.IndexOfAny(['?', '#']);
        if (queryIndex >= 0)
        {
            pathPart = pathPart[..queryIndex];
        }

        return !pathPart.EndsWith(".svg", StringComparison.OrdinalIgnoreCase);
    }

    public static string? ResolveAbsoluteUrl(string? url, string baseUrl)
    {
        if (string.IsNullOrWhiteSpace(url))
        {
            return null;
        }

        var trimmed = url.Trim();
        if (trimmed.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
            trimmed.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            return trimmed;
        }

        var normalizedBase = baseUrl.TrimEnd('/');
        if (trimmed.StartsWith("//", StringComparison.Ordinal))
        {
            var schemePrefix = normalizedBase.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
                ? "http:"
                : "https:";
            return schemePrefix + trimmed;
        }

        if (trimmed.StartsWith('/'))
        {
            return normalizedBase + trimmed;
        }

        return $"{normalizedBase}/{trimmed}";
    }

    public static SocialMetaViewModel BuildSocialMeta(
        string type,
        string title,
        string? description,
        string url,
        string? siteName,
        string? heroImageUrl,
        string? renderedHtml,
        string? configuredLogoUrl,
        string baseUrl,
        DateTime? publishedAt = null,
        DateTime? modifiedAt = null,
        string? author = null,
        IReadOnlyList<string>? tags = null)
    {
        var publishedIso = publishedAt is { } pub && pub > DateTime.MinValue
            ? pub.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture)
            : null;
        var modifiedIso = modifiedAt is { } mod && mod > DateTime.MinValue
            ? mod.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture)
            : null;

        var preferredImage = IsRasterImageUrl(heroImageUrl)
            ? ResolveAbsoluteUrl(heroImageUrl, baseUrl)
            : null;

        preferredImage ??= ExtractFirstImageUrlFromHtml(renderedHtml, baseUrl);

        if (!string.IsNullOrWhiteSpace(preferredImage))
        {
            return new SocialMetaViewModel
            {
                Type = type,
                Title = title,
                Description = description,
                Url = url,
                SiteName = siteName,
                ImageUrl = preferredImage,
                TwitterCard = "summary_large_image",
                PublishedTime = publishedIso,
                ModifiedTime = modifiedIso,
                Author = author,
                Tags = tags ?? []
            };
        }

        var fallbackImage = IsRasterImageUrl(configuredLogoUrl)
            ? ResolveAbsoluteUrl(configuredLogoUrl, baseUrl)
            : $"{baseUrl.TrimEnd('/')}/apple-touch-icon.png";

        return new SocialMetaViewModel
        {
            Type = type,
            Title = title,
            Description = description,
            Url = url,
            SiteName = siteName,
            ImageUrl = fallbackImage,
            TwitterCard = "summary",
            PublishedTime = publishedIso,
            ModifiedTime = modifiedIso,
            Author = author,
            Tags = tags ?? []
        };
    }

    public static string ExtractDescriptionFromMarkdown(string? markdown, int maxLength = DefaultMaxDescriptionLength)
    {
        if (string.IsNullOrWhiteSpace(markdown) || maxLength <= 0)
        {
            return string.Empty;
        }

        var html = Markdown.ToHtml(markdown, PlainTextPipeline);
        return ExtractDescriptionFromHtml(html, maxLength);
    }

    public static string ExtractDescriptionFromHtml(string? html, int maxLength = DefaultMaxDescriptionLength)
    {
        if (string.IsNullOrWhiteSpace(html) || maxLength <= 0)
        {
            return string.Empty;
        }

        var cleaned = ScriptStylePreH1Regex().Replace(html, " ");
        var plain = HtmlToPlainText(cleaned);

        if (string.IsNullOrWhiteSpace(plain))
        {
            var fallback = ScriptStyleRegex().Replace(html, " ");
            plain = HtmlToPlainText(fallback);
        }

        return FitToSeoLimit(plain, maxLength);
    }

    public static int CountWordsFromHtml(string? html)
    {
        if (string.IsNullOrWhiteSpace(html))
        {
            return 0;
        }

        var cleaned = ScriptStyleRegex().Replace(html, " ");
        var plain = HtmlToPlainText(cleaned);
        if (string.IsNullOrWhiteSpace(plain))
        {
            return 0;
        }

        // Count Latin/space-separated words plus individual CJK ideographs.
        var cjkCount = 0;
        foreach (var c in plain)
        {
            if (c is (>= '\u4E00' and <= '\u9FFF') or (>= '\u3040' and <= '\u30FF') or (>= '\uAC00' and <= '\uD7AF'))
            {
                cjkCount++;
            }
        }

        var nonCjk = CjkCharRegex().Replace(plain, " ");
        var wordTokens = nonCjk.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length;
        return wordTokens + cjkCount;
    }

    /// <summary>
    /// Fits a description into <paramref name="maxLength"/> characters, preferring a complete
    /// sentence boundary before falling back to word-boundary ellipsis truncation.
    /// </summary>
    public static string FitToSeoLimit(string? text, int maxLength = DefaultMaxDescriptionLength)
    {
        if (string.IsNullOrWhiteSpace(text) || maxLength <= 0)
        {
            return string.Empty;
        }

        var normalized = WhitespaceRegex().Replace(text, " ").Trim();
        if (normalized.Length <= maxLength)
        {
            return normalized;
        }

        if (TryTrimToLastSentence(normalized, maxLength, out var completeSentence))
        {
            return completeSentence;
        }

        return TruncateAtWordBoundary(normalized, maxLength);
    }

    public static bool TryTrimToLastSentence(string text, int maxLength, out string sentence)
    {
        sentence = string.Empty;
        if (string.IsNullOrWhiteSpace(text) || maxLength <= 0)
        {
            return false;
        }

        var normalized = WhitespaceRegex().Replace(text, " ").Trim();
        if (normalized.Length <= maxLength)
        {
            sentence = normalized;
            return true;
        }

        var minLength = Math.Min(50, Math.Max(1, maxLength / 2));
        for (var i = Math.Min(maxLength, normalized.Length) - 1; i >= minLength - 1; i--)
        {
            var c = normalized[i];
            if (c is '。' or '！' or '？')
            {
                sentence = normalized[..(i + 1)];
                return true;
            }

            if (c is '.' or '!' or '?')
            {
                var atBoundary = i + 1 == normalized.Length || char.IsWhiteSpace(normalized[i + 1]);
                if (!atBoundary)
                {
                    continue;
                }

                // Skip dotted abbreviations like "e.g." or "U.S."
                if (c == '.' && i >= 2 && normalized[i - 2] == '.')
                {
                    continue;
                }

                sentence = normalized[..(i + 1)];
                return true;
            }
        }

        return false;
    }

    public static string TruncateAtWordBoundary(string? text, int maxLength = DefaultMaxDescriptionLength)
    {
        if (string.IsNullOrWhiteSpace(text) || maxLength <= 0)
        {
            return string.Empty;
        }

        var normalized = WhitespaceRegex().Replace(text, " ").Trim();
        if (normalized.Length <= maxLength)
        {
            return normalized;
        }

        var limit = Math.Max(1, maxLength - 1);
        var slice = normalized[..limit];
        var lastSpace = slice.LastIndexOf(' ');
        if (lastSpace >= Math.Max(1, limit - 35))
        {
            slice = slice[..lastSpace];
        }

        return slice.TrimEnd(' ', ',', ';', ':', '-', '—', '–') + "…";
    }

    private static string HtmlToPlainText(string html)
    {
        var withSpaces = BlockTagRegex().Replace(html, " ");
        var stripped = AnyTagRegex().Replace(withSpaces, string.Empty);
        var decoded = WebUtility.HtmlDecode(stripped);
        return WhitespaceRegex().Replace(decoded, " ").Trim();
    }

    [GeneratedRegex(@"<img\b[^>]*?\bsrc\s*=\s*[""']([^""']+)[""']", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex ImgSrcRegex();

    [GeneratedRegex(@"<(script|style|pre|h1)\b[^>]*>.*?</\1>", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex ScriptStylePreH1Regex();

    [GeneratedRegex(@"<(script|style)\b[^>]*>.*?</\1>", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex ScriptStyleRegex();

    [GeneratedRegex(@"</?(p|br|div|li|tr|td|th|h[1-6]|blockquote|section|article)\b[^>]*>", RegexOptions.IgnoreCase)]
    private static partial Regex BlockTagRegex();

    [GeneratedRegex(@"<[^>]+>", RegexOptions.Singleline)]
    private static partial Regex AnyTagRegex();

    [GeneratedRegex(@"[\u4E00-\u9FFF\u3040-\u30FF\uAC00-\uD7AF]")]
    private static partial Regex CjkCharRegex();

    [GeneratedRegex(@"\s+")]
    private static partial Regex WhitespaceRegex();
}
