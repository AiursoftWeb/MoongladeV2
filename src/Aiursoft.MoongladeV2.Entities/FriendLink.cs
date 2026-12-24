using System.ComponentModel.DataAnnotations;

namespace Aiursoft.MoongladeV2.Entities;

public class FriendLink
{
    public Guid Id { get; set; }

    [Required, MaxLength(64)]
    public string Title { get; set; } = "";

    [Required, MaxLength(256)]
    public string LinkUrl { get; set; } = "";
}
