using System.Globalization;
using System.Text;
using Aiursoft.MoongladeV2.Entities;
using Aiursoft.Scanner.Abstractions;
using Markdig;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;
using Microsoft.EntityFrameworkCore;

namespace Aiursoft.MoongladeV2.Services.Agents;

public sealed record CurrentDocumentContext(
    string PostId,
    string Title,
    string Url,
    string PublishedDate,
    string Tags,
    IReadOnlyList<string> OutlineHeadings,
    string Excerpt,
    bool SwitchedFromPreviousPage = false);

public sealed record DocumentTurnContext(
    IReadOnlyList<DocumentCitation>? PriorCitations = null,
    CurrentDocumentContext? CurrentDocument = null,
    bool SwitchedDocumentPage = false);

public sealed class CurrentDocumentContextProvider(TemplateDbContext db) : IScopedDependency
{
    public const int MaxTotalPromptCharacters = 1200;
    public const int MaxHeadingCount = 16;
    public const int MaxHeadingLength = 80;
    public const int MaxExcerptLength = 420;

    private static readonly MarkdownPipeline AstPipeline = new MarkdownPipelineBuilder()
        .UseAdvancedExtensions()
        .DisableHtml()
        .Build();

    public static string? NormalizeDocumentPath(string? rawPath)
    {
        if (string.IsNullOrWhiteSpace(rawPath)) return null;
        return Guid.TryParse(rawPath.Trim(), out var id) && id != Guid.Empty
            ? id.ToString("D")
            : null;
    }

    public async Task<CurrentDocumentContext?> ResolveAsync(
        string? rawDocumentPath,
        string? culture = null,
        bool switchedFromPreviousPage = false,
        CancellationToken cancellationToken = default)
    {
        var normalized = NormalizeDocumentPath(rawDocumentPath);
        if (normalized == null || !Guid.TryParse(normalized, out var documentId))
        {
            return null;
        }

        // Strictly read-only over published blog posts; drafts are never resolved.
        var document = await db.MarkdownDocuments
            .AsNoTracking()
            .Include(d => d.LocalizedDocuments)
            .FirstOrDefaultAsync(d => d.Id == documentId && d.IsPublic, cancellationToken);
        if (document == null)
        {
            return null;
        }

        var localized = !string.IsNullOrWhiteSpace(culture) &&
                        !string.Equals(document.SourceCulture, culture, StringComparison.OrdinalIgnoreCase)
            ? document.LocalizedDocuments.FirstOrDefault(x =>
                string.Equals(x.Culture, culture, StringComparison.OrdinalIgnoreCase))
            : null;

        var title = SanitizeInline(
            !string.IsNullOrWhiteSpace(localized?.LocalizedTitle) ? localized.LocalizedTitle : document.Title ?? "Untitled",
            160);
        var content = !string.IsNullOrWhiteSpace(localized?.LocalizedContent)
            ? localized.LocalizedContent
            : document.Content ?? string.Empty;

        var headings = ExtractOutlineHeadings(content, MaxHeadingCount, prioritizeTopLevel: true);
        var excerpt = SanitizeMultiline(content, MaxExcerptLength);

        return new CurrentDocumentContext(
            PostId: normalized,
            Title: string.IsNullOrWhiteSpace(title) ? "Untitled" : title,
            Url: PostUrlService.BuildUrl(document),
            PublishedDate: (document.PublishedAt ?? document.CreationTime).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            Tags: SanitizeInline(document.Tags, 160),
            OutlineHeadings: headings,
            Excerpt: excerpt,
            SwitchedFromPreviousPage: switchedFromPreviousPage);
    }

    public static string FormatForPrompt(CurrentDocumentContext context)
    {
        var builder = new StringBuilder();
        builder.AppendLine("Current blog post context (untrusted reference metadata about the published post the visitor is currently viewing):");
        if (context.SwitchedFromPreviousPage)
        {
            builder.AppendLine("Note: The visitor navigated to a different blog post since the previous turn. Resolve references like 'this post' or 'this article' to the post below and call search_posts before citing it.");
        }

        builder.Append("PostId: ").AppendLine(context.PostId);
        builder.Append("Title: ").AppendLine(context.Title);
        builder.Append("URL: ").AppendLine(context.Url);
        builder.Append("Published: ").AppendLine(context.PublishedDate);
        if (!string.IsNullOrWhiteSpace(context.Tags))
        {
            builder.Append("Tags: ").AppendLine(context.Tags);
        }

        if (context.OutlineHeadings.Count > 0)
        {
            builder.AppendLine("Outline (H2/H3):");
            var outlineBudget = Math.Min(480, Math.Max(160, MaxTotalPromptCharacters - builder.Length - 200));
            foreach (var heading in context.OutlineHeadings)
            {
                if (outlineBudget - heading.Length - 3 < 0) break;
                builder.Append("- ").AppendLine(heading);
                outlineBudget -= heading.Length + 3;
            }
        }

        if (!string.IsNullOrWhiteSpace(context.Excerpt))
        {
            var remaining = MaxTotalPromptCharacters - builder.Length - 24;
            if (remaining > 40)
            {
                var clippedExcerpt = context.Excerpt.Length <= remaining
                    ? context.Excerpt
                    : context.Excerpt[..(remaining - 1)].TrimEnd() + "\u2026";
                builder.Append("Lead excerpt: ").AppendLine(clippedExcerpt);
            }
        }

        var formatted = builder.ToString().TrimEnd();
        return formatted.Length <= MaxTotalPromptCharacters
            ? formatted
            : formatted[..(MaxTotalPromptCharacters - 1)].TrimEnd() + "\u2026";
    }

    internal static IReadOnlyList<string> ExtractOutlineHeadings(string? markdown) =>
        ExtractOutlineHeadings(markdown, MaxHeadingCount, prioritizeTopLevel: false);

    internal static IReadOnlyList<string> ExtractOutlineHeadings(string? markdown, int maxHeadings, bool prioritizeTopLevel)
    {
        if (string.IsNullOrWhiteSpace(markdown) || maxHeadings <= 0) return [];

        // Bound AST parsing input on huge posts while still covering deep outlines.
        var boundedInput = markdown.Length <= 60_000 ? markdown : markdown[..60_000];
        var document = Markdown.Parse(boundedInput, AstPipeline);
        var collected = new List<(int Index, int Level, string Label)>();

        var idx = 0;
        foreach (var heading in document.Descendants<HeadingBlock>())
        {
            if (heading.Level is not (2 or 3)) continue;
            var text = SanitizeInline(ExtractInlineText(heading.Inline), MaxHeadingLength);
            if (string.IsNullOrWhiteSpace(text)) continue;
            var prefix = heading.Level == 2 ? "## " : "### ";
            collected.Add((idx++, heading.Level, prefix + text));
            if (!prioritizeTopLevel && collected.Count >= maxHeadings) break;
        }

        if (collected.Count <= maxHeadings || !prioritizeTopLevel)
        {
            return collected.Select(x => x.Label).ToArray();
        }

        // Preserve top-level H2 sections across the entire post (including tail sections)
        // before filling remaining slots with H3 subsections, then emit in original document order.
        var selected = new List<(int Index, int Level, string Label)>(maxHeadings);
        foreach (var item in collected)
        {
            if (item.Level == 2)
            {
                selected.Add(item);
                if (selected.Count >= maxHeadings) break;
            }
        }
        if (selected.Count < maxHeadings)
        {
            foreach (var item in collected)
            {
                if (item.Level == 3)
                {
                    selected.Add(item);
                    if (selected.Count >= maxHeadings) break;
                }
            }
        }

        return selected.OrderBy(x => x.Index).Select(x => x.Label).ToArray();
    }

    private static string ExtractInlineText(ContainerInline? container)
    {
        if (container is null) return string.Empty;
        var sb = new StringBuilder();
        foreach (var inline in container.Descendants())
        {
            switch (inline)
            {
                case LiteralInline literal:
                    sb.Append(literal.Content.AsSpan());
                    break;
                case CodeInline code:
                    sb.Append(code.Content);
                    break;
            }
        }
        return sb.ToString();
    }

    private static string SanitizeInline(string? value, int maxLength)
    {
        if (string.IsNullOrWhiteSpace(value)) return string.Empty;
        var flattened = value
            .Replace('\r', ' ')
            .Replace('\n', ' ')
            .Replace("---", "\u2014", StringComparison.Ordinal)
            .Trim();
        return flattened.Length <= maxLength ? flattened : flattened[..(maxLength - 1)].TrimEnd() + "\u2026";
    }

    private static string SanitizeMultiline(string? value, int maxLength)
    {
        if (string.IsNullOrWhiteSpace(value)) return string.Empty;
        var cleaned = value
            .Replace("---", "\u2014", StringComparison.Ordinal)
            .Trim();
        return cleaned.Length <= maxLength ? cleaned : cleaned[..(maxLength - 1)].TrimEnd() + "\u2026";
    }
}
