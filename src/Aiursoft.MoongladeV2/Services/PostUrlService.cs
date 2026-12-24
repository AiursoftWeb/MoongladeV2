using System.Data;
using System.Text.RegularExpressions;
using Aiursoft.MoongladeV2.Entities;
using Aiursoft.Scanner.Abstractions;
using Microsoft.EntityFrameworkCore;

namespace Aiursoft.MoongladeV2.Services;

public partial class PostUrlService(TemplateDbContext db) : IScopedDependency
{
    public const int MaxSlugLength = 200;
    public const int AliasLifetimeDays = 180;

    [GeneratedRegex("^[a-z0-9]+(?:-[a-z0-9]+)*$", RegexOptions.CultureInvariant)]
    private static partial Regex ValidSlugRegex();

    public static string BuildUrl(MarkdownDocument document) =>
        string.IsNullOrWhiteSpace(document.Slug)
            ? $"/post/{document.Id}"
            : $"/post/{(document.PublishedAt ?? document.CreationTime):yyyy/MM/dd}/{document.Slug}";

    public static string? Normalize(string? slug) =>
        string.IsNullOrWhiteSpace(slug) ? null : slug.Trim().ToLowerInvariant();

    public static bool IsValid(string? slug) =>
        slug is { Length: > 0 and <= MaxSlugLength } && ValidSlugRegex().IsMatch(slug);

    public async Task<SlugChangeResult> ChangeAsync(
        MarkdownDocument document,
        string? requestedSlug,
        bool confirmHistoricalReuse,
        CancellationToken cancellationToken = default)
    {
        var normalized = Normalize(requestedSlug);
        if (normalized != null && !IsValid(normalized))
            return SlugChangeResult.Invalid;
        var date = (document.PublishedAt ?? document.CreationTime).Date;
        var oldDate = document.SlugDate ?? document.CreationTime.Date;
        if (normalized == document.Slug && (normalized == null || date == oldDate))
            return SlugChangeResult.Success;

        var executionStrategy = db.Database.CreateExecutionStrategy();
        return await executionStrategy.ExecuteAsync(async () =>
        {
            await using var transaction = db.Database.IsRelational()
                ? await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken)
                : null;

            if (normalized != null)
            {
                var occupiedByCurrent = await db.MarkdownDocuments.IgnoreQueryFilters().AnyAsync(
                    d => d.Id != document.Id && (d.PublishedAt ?? d.CreationTime).Date == date && d.Slug == normalized,
                    cancellationToken);
                var occupiedByAlias = await db.PostSlugAliases.IgnoreQueryFilters().AnyAsync(
                    a => a.DocumentId != document.Id && a.PublishedDate == date && a.Slug == normalized && a.ExpiresAt > DateTime.UtcNow,
                    cancellationToken);
                if (occupiedByCurrent || occupiedByAlias)
                    return SlugChangeResult.Occupied;

                var ownAlias = await db.PostSlugAliases.FirstOrDefaultAsync(
                    a => a.DocumentId == document.Id && a.PublishedDate == date && a.Slug == normalized && a.ExpiresAt > DateTime.UtcNow,
                    cancellationToken);
                if (ownAlias != null && !confirmHistoricalReuse)
                    return SlugChangeResult.ConfirmationRequired;
                if (ownAlias != null)
                    db.PostSlugAliases.Remove(ownAlias);
            }

            if (!string.IsNullOrWhiteSpace(document.Slug))
            {
                var retiredAt = DateTime.UtcNow;
                var oldAlias = await db.PostSlugAliases.FirstOrDefaultAsync(
                    a => a.DocumentId == document.Id && a.PublishedDate == oldDate && a.Slug == document.Slug,
                    cancellationToken);
                if (oldAlias == null)
                {
                    db.PostSlugAliases.Add(new PostSlugAlias
                    {
                        Id = Guid.NewGuid(), DocumentId = document.Id, PublishedDate = oldDate,
                        Slug = document.Slug, RetiredAt = retiredAt,
                        ExpiresAt = retiredAt.AddDays(AliasLifetimeDays)
                    });
                }
                else
                {
                    oldAlias.RetiredAt = retiredAt;
                    oldAlias.ExpiresAt = retiredAt.AddDays(AliasLifetimeDays);
                }
            }

            document.Slug = normalized;
            document.SlugDate = normalized == null ? null : date;
            await db.SaveChangesAsync(cancellationToken);
            if (transaction != null) await transaction.CommitAsync(cancellationToken);
            return SlugChangeResult.Success;
        });
    }
}

public enum SlugChangeResult { Success, Invalid, Occupied, ConfirmationRequired }
