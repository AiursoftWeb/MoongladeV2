using Aiursoft.MoongladeV2.Entities;
using Aiursoft.UiStack.Layout;

namespace Aiursoft.MoongladeV2.Models.BlogViewModels;

public class PostViewModel : UiStackLayoutViewModel
{
    public PostViewModel()
    {
        PageTitle = "Post";
    }

    public Guid DocumentId { get; set; }
    public string Title { get; set; } = "Untitled";
    public string ContentHtml { get; set; } = string.Empty;
    public DateTime PublishedAt { get; set; }
    public long ViewCount { get; set; }
    public string AuthorName { get; set; } = "Unknown Author";
    public string AuthorAvatarPath { get; set; } = string.Empty;
    public string? HeroImageUrl { get; set; }
    public IReadOnlyList<string> Tags { get; set; } = [];
    public List<Comment> Comments { get; set; } = [];
    public int CommentCount => Comments.Count;
    public bool EnableComments { get; set; }
    public bool AllowAnonymousComments { get; set; }
    public string CaptchaImageBase64 { get; set; } = string.Empty;
    public string CaptchaToken { get; set; } = string.Empty;
    public SocialMetaViewModel? SocialMeta { get; set; }
}
