using System.Text;
using Aiursoft.MoongladeV2.Authorization;
using Aiursoft.MoongladeV2.Entities;
using Aiursoft.MoongladeV2.Models;
using Aiursoft.MoongladeV2.Services;
using Aiursoft.UiStack.Layout;
using Aiursoft.UiStack.Navigation;
using Aiursoft.WebTools.Attributes;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Aiursoft.MoongladeV2.Controllers;

[Authorize(Policy = AppPermissionNames.CanManageGlobalSettings)]
[LimitPerMin]
public class FriendLinksController(TemplateDbContext context, GlobalSettingsService settings) : Controller
{
    [HttpGet]
    [RenderInNavBar(
        NavGroupName = "Features",
        NavGroupOrder = 1,
        CascadedLinksGroupName = "Home",
        CascadedLinksIcon = "file-stack",
        CascadedLinksOrder = 3,
        LinkText = "Friend Links",
        LinkOrder = 5)]
    public async Task<IActionResult> Index(Guid? id)
    {
        if (!ModelState.IsValid) return BadRequest();
        var input = id.HasValue ? await context.FriendLinks.FindAsync(id.Value) : new FriendLink();
        return input == null ? NotFound() : await RenderAsync(input);
    }

    private async Task<IActionResult> RenderAsync(FriendLink input) =>
        this.StackView(new FriendLinksViewModel
        {
            Links = await settings.GetFriendLinksAsync(),
            Input = input
        }, nameof(Index));

    [HttpGet]
    public async Task<IActionResult> Export()
    {
        static string Quote(string value)
        {
            // Prevent spreadsheet applications from evaluating titles as formulas.
            if (value.TrimStart().FirstOrDefault() is '=' or '+' or '-' or '@') value = "'" + value;
            return "\"" + value.Replace("\"", "\"\"") + "\"";
        }

        var csv = new StringBuilder("\uFEFFId,Title,LinkUrl\r\n");
        foreach (var link in await settings.GetFriendLinksAsync())
        {
            csv.Append($"{link.Id},{Quote(link.Title)},{Quote(link.LinkUrl)}\r\n");
        }
        return File(Encoding.UTF8.GetBytes(csv.ToString()), "text/csv; charset=utf-8", "moonglade-friendlinks.csv");
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Save([FromForm(Name = "Input")] FriendLink input)
    {
        if (!ModelState.IsValid ||
            !Uri.TryCreate(input.LinkUrl?.Trim(), UriKind.Absolute, out var url) ||
            !url.IsWellFormedOriginalString() || url.Scheme is not ("http" or "https") ||
            url.Host.Length == 0 || url.UserInfo.Length != 0)
        {
            ModelState.AddModelError("", "Invalid link");
            return await RenderAsync(input);
        }

        var link = input.Id == Guid.Empty ? new FriendLink() : await context.FriendLinks.FindAsync(input.Id);
        if (link == null) return NotFound();
        link.Title = input.Title.Trim();
        link.LinkUrl = url.OriginalString;
        if (input.Id == Guid.Empty) context.FriendLinks.Add(link);
        await context.SaveChangesAsync();
        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Delete([FromForm] Guid id)
    {
        var link = await context.FriendLinks.FindAsync(id);
        if (link == null) return NotFound();
        context.FriendLinks.Remove(link);
        await context.SaveChangesAsync();
        return RedirectToAction(nameof(Index));
    }
}
