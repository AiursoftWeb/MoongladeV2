using Aiursoft.Canon;
using Aiursoft.Canon.BackgroundJobs;
using Aiursoft.Dotlang.Shared;
using Aiursoft.GptClient.Abstractions;
using Aiursoft.GptClient.Services;
using Aiursoft.MoongladeV2.Configuration;
using Aiursoft.MoongladeV2.Entities;
using Aiursoft.MoongladeV2.Util;
using Microsoft.EntityFrameworkCore;

namespace Aiursoft.MoongladeV2.Services.BackgroundJobs;

/// <summary>
/// Generates and caches search-engine-optimized meta descriptions for blog posts
/// and their localized translations.
///
/// Behavior:
/// - When AI chat endpoint &amp; model are configured: asks the configured LLM to write
///   a single concise, complete-sentence, search-intent-focused meta description in
///   the post's language, validating target script and retrying once if over-length
///   or wrong-script. Transient AI failures leave LastSeoGeneratedAt unchanged so the
///   next scheduled run retries automatically.
/// - When AI is not configured: deterministically computes the description from
///   rendered Markdown via <see cref="SeoMetadataExtractor"/>.
/// - Only processes records whose description is missing or older than the latest
///   document/localization update timestamp.
/// </summary>
public class GenerateSeoMetadataJob(
    TemplateDbContext db,
    GlobalSettingsService settingsService,
    RetryEngine retryEngine,
    ChatClient chatClient,
    ILogger<GenerateSeoMetadataJob> logger) : IBackgroundJob
{
    private const int ContentSampleLength = 2500;
    private static readonly SemaphoreSlim RunLock = new(1, 1);

    public string Name => "Generate SEO Metadata";

    public string Description =>
        "Generates and caches search-engine-optimized meta descriptions for blog posts and " +
        "localized translations using AI (or deterministic markdown extraction when AI is disabled). " +
        "Only processes records whose meta description is missing or stale.";

    public async Task ExecuteAsync()
    {
        if (!await RunLock.WaitAsync(0))
        {
            logger.LogInformation("GenerateSeoMetadataJob: previous run is still active. Skipping.");
            return;
        }

        try
        {
            var aiEnabled = await IsAiSeoEnabledAsync();
            var translateDrafts = await settingsService.GetBoolSettingAsync(SettingsMap.TranslateDrafts);
            var docsUpdated = await ProcessSourceDocumentsAsync(aiEnabled, translateDrafts);
            var localizedUpdated = await ProcessLocalizedDocumentsAsync(aiEnabled, translateDrafts);

            logger.LogInformation(
                "GenerateSeoMetadataJob: done (aiEnabled={AiEnabled}). Updated {DocCount} source post(s) and {LocalizedCount} localized post(s).",
                aiEnabled, docsUpdated, localizedUpdated);
        }
        finally
        {
            RunLock.Release();
        }
    }

    private async Task<bool> IsAiSeoEnabledAsync()
    {
        var endpoint = await settingsService.GetSettingValueAsync(SettingsMap.OpenAiChatEndpoint);
        var model = await settingsService.GetSettingValueAsync(SettingsMap.OpenAiModel);
        return !string.IsNullOrWhiteSpace(endpoint) && !string.IsNullOrWhiteSpace(model);
    }

    private async Task<int> ProcessSourceDocumentsAsync(bool aiEnabled, bool includeDrafts)
    {
        var lastId = Guid.Empty;
        var updated = 0;

        while (true)
        {
            var currentLastId = lastId;
            var pending = await db.MarkdownDocuments
                .Where(d => (d.IsPublic || (includeDrafts && !string.IsNullOrWhiteSpace(d.Content))) &&
                            d.Id.CompareTo(currentLastId) > 0 &&
                            (d.MetaDescription == null || d.LastSeoGeneratedAt < d.UpdatedAt))
                .OrderBy(d => d.Id)
                .Take(20)
                .ToListAsync();

            if (pending.Count == 0)
            {
                break;
            }

            foreach (var doc in pending)
            {
                var description = await BuildDescriptionAsync(
                    doc.Title ?? "Untitled",
                    doc.Content ?? string.Empty,
                    doc.SourceCulture,
                    aiEnabled);

                if (!string.IsNullOrWhiteSpace(description))
                {
                    doc.MetaDescription = description;
                    doc.LastSeoGeneratedAt = DateTime.UtcNow;
                    updated++;
                    await db.SaveChangesAsync();
                }
            }

            lastId = pending.Max(d => d.Id);
        }

        return updated;
    }

    private async Task<int> ProcessLocalizedDocumentsAsync(bool aiEnabled, bool includeDrafts)
    {
        var lastId = 0;
        var updated = 0;

        while (true)
        {
            var currentLastId = lastId;
            var pending = await db.LocalizedDocuments
                .Include(ld => ld.Document)
                .Where(ld => ld.Id > currentLastId &&
                             (ld.Document.IsPublic || includeDrafts) &&
                             (ld.MetaDescription == null || ld.LastSeoGeneratedAt < ld.LastLocalizedAt))
                .OrderBy(ld => ld.Id)
                .Take(20)
                .ToListAsync();

            if (pending.Count == 0)
            {
                break;
            }

            foreach (var loc in pending)
            {
                var title = !string.IsNullOrWhiteSpace(loc.LocalizedTitle)
                    ? loc.LocalizedTitle
                    : loc.Document.Title ?? "Untitled";
                var content = !string.IsNullOrWhiteSpace(loc.LocalizedContent)
                    ? loc.LocalizedContent
                    : loc.Document.Content ?? string.Empty;

                var description = await BuildDescriptionAsync(title, content, loc.Culture, aiEnabled);
                if (!string.IsNullOrWhiteSpace(description))
                {
                    loc.MetaDescription = description;
                    loc.LastSeoGeneratedAt = DateTime.UtcNow;
                    updated++;
                    await db.SaveChangesAsync();
                }
            }

            lastId = pending.Max(ld => ld.Id);
        }

        return updated;
    }

    private async Task<string?> BuildDescriptionAsync(string title, string markdown, string? culture, bool aiEnabled)
    {
        if (!aiEnabled)
        {
            return ExtractDeterministicDescription(title, markdown);
        }

        var draft = await GenerateDescriptionWithAiAsync(title, markdown, culture);
        if (string.IsNullOrWhiteSpace(draft))
        {
            // Transient AI failure: leave LastSeoGeneratedAt untouched so the next run retries.
            return null;
        }

        var cleaned = CleanRawDescription(draft);

        // Guard 1: validate script for non-Latin target cultures.
        if (!string.IsNullOrWhiteSpace(culture) &&
            TranslationScriptValidator.IsTranslationLikelyFailed(cleaned, culture))
        {
            logger.LogWarning(
                "GenerateSeoMetadataJob: AI meta description for '{Title}' ({Culture}) failed script validation. Retrying...",
                title, culture);

            var languageName = GetLanguageHint(culture);
            var retried = await RetryDescriptionWithAiAsync(
                title, markdown, culture, cleaned,
                $"The previous draft was not written in {languageName}. Rewrite it strictly in {languageName} while preserving brand/product names and technical terms verbatim.");
            if (!string.IsNullOrWhiteSpace(retried))
            {
                var retriedCleaned = CleanRawDescription(retried);
                if (!TranslationScriptValidator.IsTranslationLikelyFailed(retriedCleaned, culture))
                {
                    cleaned = retriedCleaned;
                }
                else
                {
                    logger.LogWarning(
                        "GenerateSeoMetadataJob: retry for '{Title}' ({Culture}) still failed script validation. Skipping persistence so next run retries.",
                        title, culture);
                    return null;
                }
            }
            else
            {
                return null;
            }
        }

        // Guard 2: retry once if the draft exceeds 160 chars without a complete sentence that fits.
        if (cleaned.Length > SeoMetadataExtractor.DefaultMaxDescriptionLength &&
            !SeoMetadataExtractor.TryTrimToLastSentence(cleaned, SeoMetadataExtractor.DefaultMaxDescriptionLength, out _))
        {
            logger.LogInformation(
                "GenerateSeoMetadataJob: AI meta description for '{Title}' ({Culture}) is {Length} chars with no sentence break under {Max}. Retrying with tighter length constraint...",
                title, culture ?? "source", cleaned.Length, SeoMetadataExtractor.DefaultMaxDescriptionLength);

            var targetRange = GetTargetLengthHint(culture);
            var shortened = await RetryDescriptionWithAiAsync(
                title, markdown, culture, cleaned,
                $"The previous draft was too long ({cleaned.Length} characters) and would be truncated mid-sentence. Rewrite it into ONE shorter complete sentence ({targetRange}) preserving the core news/technical takeaway and all product/brand names verbatim.");
            if (!string.IsNullOrWhiteSpace(shortened))
            {
                var shortenedCleaned = CleanRawDescription(shortened);
                var scriptOk = string.IsNullOrWhiteSpace(culture) ||
                               !TranslationScriptValidator.IsTranslationLikelyFailed(shortenedCleaned, culture);
                if (scriptOk && !string.IsNullOrWhiteSpace(shortenedCleaned))
                {
                    cleaned = shortenedCleaned;
                }
            }
        }

        return SeoMetadataExtractor.FitToSeoLimit(cleaned);
    }

    private static string ExtractDeterministicDescription(string title, string markdown)
    {
        var extracted = SeoMetadataExtractor.ExtractDescriptionFromMarkdown(markdown);
        return string.IsNullOrWhiteSpace(extracted)
            ? SeoMetadataExtractor.TruncateAtWordBoundary(title)
            : extracted;
    }

    protected virtual async Task<string?> GenerateDescriptionWithAiAsync(string title, string markdown, string? culture)
    {
        var prompt = BuildGenerationPrompt(title, markdown, culture);
        return await AskAiModelAsync(prompt, title, culture);
    }

    protected virtual async Task<string?> RetryDescriptionWithAiAsync(
        string title,
        string markdown,
        string? culture,
        string previousDraft,
        string feedback)
    {
        var prompt = BuildRetryPrompt(title, markdown, culture, previousDraft, feedback);
        return await AskAiModelAsync(prompt, title, culture);
    }

    private async Task<string?> AskAiModelAsync(string prompt, string title, string? culture)
    {
        try
        {
            var endpoint = await settingsService.GetSettingValueAsync(SettingsMap.OpenAiChatEndpoint);
            var model = await settingsService.GetSettingValueAsync(SettingsMap.OpenAiModel);
            var token = await settingsService.GetSettingValueAsync(SettingsMap.OpenAiApiToken);

            var result = await retryEngine.RunWithRetry(async _ =>
            {
                var response = await chatClient.AskModel(new OpenAiRequestModel
                {
                    Model = model,
                    Stream = false,
                    Messages =
                    [
                        new MessagesItem
                        {
                            Role = "user",
                            Content = prompt
                        }
                    ]
                }, endpoint, token, CancellationToken.None);

                return response.GetAnswerPart().Trim();
            }, attempts: 3);

            if (string.IsNullOrWhiteSpace(result))
            {
                return null;
            }

            logger.LogInformation(
                "GenerateSeoMetadataJob: generated AI meta description for '{Title}' ({Culture}).",
                title, culture ?? "source");
            return result;
        }
        catch (Exception ex)
        {
            logger.LogError(ex,
                "GenerateSeoMetadataJob: failed to generate AI meta description for '{Title}' ({Culture}).",
                title, culture ?? "source");
            return null;
        }
    }

    public static string BuildGenerationPrompt(string title, string markdown, string? culture)
    {
        var sample = markdown.Length > ContentSampleLength
            ? markdown[..ContentSampleLength]
            : markdown;
        if (string.IsNullOrWhiteSpace(sample))
        {
            sample = title;
        }

        var languageHint = GetLanguageHint(culture);
        var lengthHint = GetTargetLengthHint(culture);

        return
            $"Write ONE concise, search-engine-friendly HTML meta description ({lengthHint}) in {languageHint} for the following blog post.\n" +
            "Rules:\n" +
            "- Write a single complete sentence ending with proper punctuation; never trail off mid-sentence.\n" +
            "- Summarize the specific announcement, release, feature, or engineering takeaway of this post.\n" +
            "- Do NOT start with generic boilerplate prefixes such as \"This post discusses\", \"In this article\", \"Learn how to\", \"Discover how\", or their equivalents in other languages.\n" +
            "- Preserve brand names, product names, operating system names, version numbers, software names, CLI commands, and technical proper nouns verbatim as written in the source.\n" +
            "- Do NOT use quotes, markdown formatting, bullet points, or labels like \"Description:\".\n" +
            "- Reply with ONLY the plain-text meta description.\n\n" +
            $"Title: {title}\n\n" +
            $"Content:\n{sample}";
    }

    public static string BuildRetryPrompt(
        string title,
        string markdown,
        string? culture,
        string previousDraft,
        string feedback)
    {
        var languageHint = GetLanguageHint(culture);
        return
            $"{BuildGenerationPrompt(title, markdown, culture)}\n\n" +
            $"Previous draft:\n{previousDraft}\n\n" +
            $"Correction required ({languageHint}): {feedback}\n" +
            "Reply with ONLY the corrected plain-text meta description.";
    }

    internal static string GetTargetLengthHint(string? culture) =>
        IsCjkCulture(culture)
            ? "between 50 and 90 characters, strictly under 110 characters"
            : "between 95 and 135 characters, strictly under 150 characters";

    private static string GetLanguageHint(string? culture) =>
        !string.IsNullOrWhiteSpace(culture)
            ? LanguageMetadata.SupportedCultures.GetValueOrDefault(culture, culture)
            : "the same language as the blog post";

    private static bool IsCjkCulture(string? culture)
    {
        if (string.IsNullOrWhiteSpace(culture))
        {
            return false;
        }

        return culture.StartsWith("zh", StringComparison.OrdinalIgnoreCase) ||
               culture.StartsWith("ja", StringComparison.OrdinalIgnoreCase) ||
               culture.StartsWith("ko", StringComparison.OrdinalIgnoreCase);
    }

    public static string CleanRawDescription(string raw)
    {
        var cleaned = raw.Trim().Trim('"', '\'', '`', '“', '”', '「', '」');
        if (cleaned.StartsWith("Meta Description:", StringComparison.OrdinalIgnoreCase))
        {
            cleaned = cleaned["Meta Description:".Length..].Trim();
        }
        else if (cleaned.StartsWith("Description:", StringComparison.OrdinalIgnoreCase))
        {
            cleaned = cleaned["Description:".Length..].Trim();
        }

        return cleaned.Trim().Trim('"', '\'', '`', '“', '”', '「', '」');
    }

    public static string NormalizeDescription(string raw) =>
        SeoMetadataExtractor.FitToSeoLimit(CleanRawDescription(raw));
}
