using System.ComponentModel.DataAnnotations;
using Microsoft.EntityFrameworkCore;

namespace Aiursoft.MoongladeV2.Entities;

[PrimaryKey(nameof(DocumentId), nameof(Reader))]
public class PostLike
{
    public Guid DocumentId { get; set; }
    public MarkdownDocument Document { get; set; } = null!;
    [MaxLength(80)]
    public required string Reader { get; set; }
}
