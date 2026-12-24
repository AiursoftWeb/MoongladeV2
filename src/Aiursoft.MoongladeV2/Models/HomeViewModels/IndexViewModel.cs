using System.ComponentModel.DataAnnotations;
using System.Globalization;
using Aiursoft.MoongladeV2.Configuration;
using Aiursoft.UiStack.Layout;
using Aiursoft.MoongladeV2.Entities;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Aiursoft.MoongladeV2.Attributes;
using Aiursoft.MoongladeV2.Services;

namespace Aiursoft.MoongladeV2.Models.HomeViewModels;

public class IndexViewModel : UiStackLayoutViewModel
{
    // ReSharper disable once UnusedMember.Global
    [Obsolete("This constructor is only used for framework!", true)]
    public IndexViewModel()
    {
        PageTitle = "Post Editor";
    }

    public IndexViewModel(string? articleTitle = null)
    {
        if (string.IsNullOrWhiteSpace(articleTitle))
        {
            articleTitle = "Untitled Post";
        }
        PageTitle = $"{articleTitle} - Post Editor";
    }

    [MaxLength(MarkdownDocument.MaxContentLength)]
    [Required(ErrorMessage = "Please input your markdown content!")]
    [NoBadWords(ErrorMessage = "The post content contains sensitive words.")]
    public string InputMarkdown { get; set; } = """
                                                # New post

                                                Start writing your post here.

                                                ## Notes

                                                - Draft the main idea.
                                                - Add links, images, and code snippets as needed.

                                                """;

    public string OutputHtml { get; set; } = string.Empty;

    [Required(ErrorMessage = "Something went wrong, please try again later.")]
    public Guid DocumentId { get; set; } = Guid.NewGuid();

    public bool IsEditing { get; init; }

    [MaxLength(100)]
    [NoBadWords(ErrorMessage = "The post title contains sensitive words.")]
    public string? Title { get; set; }

    /// <summary>
    /// Indicates whether the document is publicly accessible.
    /// </summary>
    public bool IsPublic { get; set; }

    /// <summary>
    /// The public link to view this document.
    /// </summary>
    public string? PublicLink { get; set; }

    [MaxLength(PostUrlService.MaxSlugLength)]
    public string? Slug { get; set; }

    public bool ConfirmHistoricalSlugReuse { get; set; }

    public Guid? Revision { get; set; }
    public string? Visibility { get; set; }
    public bool OptionsSubmitted { get; set; }
    public DateTime? PublishedAt { get; set; }

    [MaxLength(500)]
    public string? Tags { get; set; }
    [MaxLength(500)]
    public string? HeroImageUrl { get; set; }
    [MaxLength(100)]
    public string? AuthorOverride { get; set; }
    [MaxLength(1000)]
    public string? OriginUrl { get; set; }
    // ICU enumerates some locales under script-specific names (zh-Hans-CN).
    // Include the exact BCP-47 codes used by the translation jobs too.
    public static readonly IReadOnlyList<CultureInfo> Languages = SettingsMap.DefaultLocalizationLanguages
        .Split(',').Select(CultureInfo.GetCultureInfo)
        .Concat(CultureInfo.GetCultures(CultureTypes.SpecificCultures))
        .Where(c => c.Name.Length <= 10)
        .DistinctBy(c => c.Name)
        .ToArray();

    [MaxLength(10)]
    public string? OriginalLanguage { get; set; }
    public bool IsFeatured { get; set; }
    public bool CommentsDisabled { get; set; }
    public bool ExcludeFromFeed { get; set; }
    public Guid[] CategoryIds { get; set; } = [];
    [BindNever] public List<BlogCategory> Categories { get; set; } = [];
    [BindNever] public List<string> SuggestedTags { get; set; } = [];


    public bool SavedSuccessfully { get; set; }
}
