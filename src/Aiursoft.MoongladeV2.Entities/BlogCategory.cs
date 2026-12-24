using System.ComponentModel.DataAnnotations;
using Microsoft.EntityFrameworkCore;

namespace Aiursoft.MoongladeV2.Entities;

[Index(nameof(Name), IsUnique = true)]
public class BlogCategory
{
    public Guid Id { get; set; }
    [MaxLength(80)]
    public required string Name { get; set; }
    public int SortOrder { get; set; }
    public ICollection<MarkdownDocument> Posts { get; init; } = new List<MarkdownDocument>();
}
