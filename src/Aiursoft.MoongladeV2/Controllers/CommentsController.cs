using System.ComponentModel.DataAnnotations;
using Aiursoft.MoongladeV2.Authorization;
using Aiursoft.MoongladeV2.Configuration;
using Aiursoft.MoongladeV2.Entities;
using Aiursoft.MoongladeV2.Services;
using Aiursoft.WebTools.Attributes;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Aiursoft.MoongladeV2.Controllers;

[LimitPerMin]
public class CommentsController(
    TemplateDbContext db,
    UserManager<User> userManager,
    GlobalSettingsService globalSettingsService,
    CommentCaptchaService commentCaptchaService) : Controller
{
    [HttpGet]
    [AllowAnonymous]
    public async Task<IActionResult> Captcha([FromQuery] Guid documentId)
    {
        if (!await db.MarkdownDocuments.AnyAsync(d => d.Id == documentId && d.IsPublic && !d.CommentsDisabled))
            return NotFound();

        Response.Headers.CacheControl = "no-store";
        var (imageBase64, token) = commentCaptchaService.Create(documentId);
        return Json(new { imageBase64, token });
    }

    [HttpPost]
    [AllowAnonymous]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Post(
        [Required][FromForm] Guid documentId,
        [FromForm] Guid? parentCommentId,
        [Required][FromForm][MaxLength(65535)] string content,
        [FromForm][MaxLength(64)] string? guestName,
        [FromForm][EmailAddress][MaxLength(254)] string? guestEmail,
        [FromForm] string? captchaToken,
        [FromForm] string? captchaAnswer)
    {
        var enableComments = await globalSettingsService.GetBoolSettingAsync(SettingsMap.EnableComments);
        if (!enableComments) return Forbid();

        if (string.IsNullOrWhiteSpace(content) || content.Length > 65535)
            return BadRequest();

        if (!commentCaptchaService.Verify(documentId, captchaToken, captchaAnswer))
            return BadRequest("Verification failed or expired. Refresh the page and try again.");

        var userId = userManager.GetUserId(User);
        var normalizedGuestName = string.IsNullOrWhiteSpace(guestName) ? null : guestName.Trim();
        var normalizedGuestEmail = string.IsNullOrWhiteSpace(guestEmail) ? null : guestEmail.Trim();
        if (userId == null)
        {
            if (!await globalSettingsService.GetBoolSettingAsync(SettingsMap.AllowAnonymousComments))
                return Forbid();
            if (normalizedGuestName == null || normalizedGuestName.Length > 64 ||
                normalizedGuestEmail?.Length > 254 ||
                (normalizedGuestEmail != null && !new EmailAddressAttribute().IsValid(normalizedGuestEmail)))
                return BadRequest();
        }

        var document = await db.MarkdownDocuments.AsNoTracking()
            .FirstOrDefaultAsync(d => d.Id == documentId && d.IsPublic && !d.CommentsDisabled);
        if (document == null)
            return NotFound();

        if (parentCommentId.HasValue)
        {
            var parent = await db.Comments
                .FirstOrDefaultAsync(c => c.Id == parentCommentId.Value && c.DocumentId == documentId);
            if (parent == null || parent.PendingReview || parent.ParentCommentId != null) // max 2 levels
                return BadRequest();
        }

        var comment = new Comment
        {
            Id = Guid.NewGuid(),
            DocumentId = documentId,
            UserId = userId,
            GuestName = userId == null ? normalizedGuestName : null,
            GuestEmail = userId == null ? normalizedGuestEmail : null,
            ParentCommentId = parentCommentId,
            Content = content.Trim(),
            PendingReview = await globalSettingsService.GetBoolSettingAsync(SettingsMap.ModerateComments),
            CreatedAt = DateTime.UtcNow
        };

        db.Comments.Add(comment);
        await db.SaveChangesAsync();

        if (comment.PendingReview) TempData["CommentPending"] = true;
        return LocalRedirect($"{PostUrlService.BuildUrl(document)}#comments");
    }

    [HttpPost, ValidateAntiForgeryToken]
    [Authorize(Policy = AppPermissionNames.CanManageComments)]
    public async Task<IActionResult> Approve([FromForm] Guid commentId)
    {
        var comment = await db.Comments.SingleOrDefaultAsync(c => c.Id == commentId);
        if (comment == null) return NotFound();
        if (comment.PendingReview)
        {
            comment.PendingReview = false;
            comment.ReviewedAt = DateTime.UtcNow;
            await db.SaveChangesAsync();
        }
        return RedirectToAction("Comments", "Admin");
    }

    [HttpPost]
    [Authorize]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Delete([Required][FromForm] Guid commentId, [FromQuery] bool fromAdmin = false)
    {
        var comment = await db.Comments
            .Include(c => c.Replies)
            .FirstOrDefaultAsync(c => c.Id == commentId);

        if (comment == null)
            return NotFound();

        var userId = userManager.GetUserId(User);
        var canManageComments = User.HasClaim(AppPermissions.Type, AppPermissionNames.CanManageComments);

        if (comment.UserId != userId && !canManageComments)
            return Forbid();

        // Delete replies first, then the comment itself
        db.Comments.RemoveRange(comment.Replies);
        db.Comments.Remove(comment);
        await db.SaveChangesAsync();

        if (fromAdmin && canManageComments) return RedirectToAction("Comments", "Admin");
        var document = await db.MarkdownDocuments
            .Where(d => d.Id == comment.DocumentId)
            .FirstOrDefaultAsync();
        return LocalRedirect($"{PostUrlService.BuildUrl(document!)}#comments");
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    [Authorize(Policy = AppPermissionNames.CanManageComments)]
    public async Task<IActionResult> DeleteSelected([FromForm] List<Guid>? commentIds)
    {
        if (commentIds == null || commentIds.Count == 0)
            return RedirectToAction("Comments", "Admin");

        var comments = await db.Comments
            .Include(c => c.Replies)
            .Where(c => commentIds.Contains(c.Id))
            .ToListAsync();

        foreach (var comment in comments)
        {
            db.Comments.RemoveRange(comment.Replies);
            db.Comments.Remove(comment);
        }

        await db.SaveChangesAsync();
        return RedirectToAction("Comments", "Admin");
    }
}
