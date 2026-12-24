using System.ComponentModel.DataAnnotations;
using System.Globalization;
using Aiursoft.CSTools.Tools;
using Aiursoft.MoongladeV2.Configuration;
using Aiursoft.MoongladeV2.Models.HomeViewModels;
using Aiursoft.MoongladeV2.Services;
using Aiursoft.UiStack.Navigation;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Aiursoft.MoongladeV2.Entities;
using Aiursoft.WebTools.Attributes;
using Aiursoft.MoongladeV2.Authorization;


namespace Aiursoft.MoongladeV2.Controllers;

[LimitPerMin]
public class HomeController(
    ILogger<HomeController> logger,
    UserManager<User> userManager,
    TemplateDbContext context,
    MoongladeV2Service mtohService,
    DocumentAuthorizationService documentAuthorizationService,
    GlobalSettingsService globalSettingsService,
    PostUrlService postUrlService) : Controller
{
    [RenderInNavBar(
        NavGroupName = "Features",
        NavGroupOrder = 1,
        CascadedLinksGroupName = "Home",
        CascadedLinksIcon = "home",
        CascadedLinksOrder = 1,
        LinkText = "Write Post",
        LinkOrder = 1
    )]

    [Route("/Home")]
    [Route("/Home/Editor")]
    [HttpGet]
    [Authorize]
    public async Task<IActionResult> Editor()
    {
        var accessLevel = await documentAuthorizationService.GetAccessLevelAsync(User);
        if (accessLevel == DocumentAccessLevel.None) return Forbid();
        var model = new IndexViewModel("Untitled Post");
        await LoadOptionsAsync(model);
        return this.StackView(model);
    }

    private async Task LoadOptionsAsync(IndexViewModel model)
    {
        model.Categories = await context.BlogCategories.AsNoTracking()
            .OrderBy(c => c.SortOrder).ThenBy(c => c.Name).ToListAsync();
        var tags = await context.MarkdownDocuments.AsNoTracking().Where(d => d.Tags != null)
            .Select(d => d.Tags).ToListAsync();
        model.SuggestedTags = tags.SelectMany(BlogTagParser.ParseTags)
            .GroupBy(t => t, StringComparer.OrdinalIgnoreCase).OrderByDescending(g => g.Count())
            .Take(24).Select(g => g.Key).ToList();
    }

    private static bool WebUrl(string value) =>
        Uri.TryCreate(value, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https";

    private async Task ApplyOptionsAsync(IndexViewModel model, MarkdownDocument doc)
    {
        if (!model.OptionsSubmitted) return;
        if (model.HeroImageUrl is { } hero && !WebUrl(hero) && !Url.IsLocalUrl(hero))
            ModelState.AddModelError(nameof(model.HeroImageUrl), "Use a local or HTTP(S) cover URL.");
        if (model.OriginUrl is { } origin && !WebUrl(origin))
            ModelState.AddModelError(nameof(model.OriginUrl), "Use an HTTP(S) source URL.");
        if (model.PublishedAt > DateTime.UtcNow || model.PublishedAt?.Year < 1000)
            ModelState.AddModelError(nameof(model.PublishedAt), "Select a valid past date in UTC.");
        if (model.OriginalLanguage is { } language &&
            !IndexViewModel.Languages.Any(c => c.Name == language))
            ModelState.AddModelError(nameof(model.OriginalLanguage), "Select a valid language.");
        var categories = await context.BlogCategories.Where(c => model.CategoryIds.Contains(c.Id)).ToListAsync();
        if (categories.Count != model.CategoryIds.Distinct().Count())
            ModelState.AddModelError(nameof(model.CategoryIds), "A selected category no longer exists.");
        if (!ModelState.IsValid) return;

        doc.Categories = categories;
        doc.Tags = model.Tags == null ? null : string.Join(",", BlogTagParser.ParseTags(model.Tags));
        doc.IsFeatured = model.IsFeatured;
        doc.HeroImageUrl = model.HeroImageUrl;
        doc.AuthorOverride = model.AuthorOverride?.Trim();
        doc.OriginUrl = model.OriginUrl;
        doc.CommentsDisabled = model.CommentsDisabled;
        doc.ExcludeFromFeed = model.ExcludeFromFeed;
        if (doc.SourceCultureManual || model.OriginalLanguage != null)
        {
            if (doc.SourceCulture != model.OriginalLanguage) doc.UpdatedAt = DateTime.UtcNow;
            doc.SourceCulture = model.OriginalLanguage;
            doc.SourceCultureManual = model.OriginalLanguage != null;
        }
        // A datetime-local field displays minutes. Keep the exact timestamp on an unrelated edit.
        var previousDate = doc.PublishedAt ?? (doc.IsPublic ? doc.CreationTime : (DateTime?)null);
        if (previousDate?.Ticks / TimeSpan.TicksPerMinute != model.PublishedAt?.Ticks / TimeSpan.TicksPerMinute)
            doc.PublishedAt = model.PublishedAt ?? (doc.IsPublic ? previousDate : null);
        else
            doc.PublishedAt = previousDate;
    }

    private string EditorLink(MarkdownDocument doc)
    {
        var path = doc.IsPublic ? PostUrlService.BuildUrl(doc) : $"/share/{doc.Id}";
        return $"{Request.Scheme}://{Request.Host}{Request.PathBase}{path}";
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    [Authorize]
    public async Task<IActionResult> SaveNew(IndexViewModel model)
    {
        var accessLevel = await documentAuthorizationService.GetAccessLevelAsync(User);
        if (accessLevel == DocumentAccessLevel.None) return Forbid();
        var userId = userManager.GetUserId(User);
        if (string.IsNullOrWhiteSpace(userId))
        {
            return Unauthorized();
        }

        var newDocument = new MarkdownDocument { UserId = userId };
        await ApplyOptionsAsync(model, newDocument);
        if (!ModelState.IsValid)
        {
            await LoadOptionsAsync(model);
            return this.StackView(model, viewName: nameof(Editor));
        }

        if (await context.MarkdownDocuments.AnyAsync(d => d.Id == model.DocumentId))
        {
            return Conflict("A document with this ID already exists. Use SaveUpdate to modify an existing draft.");
        }

        model.DocumentId = Guid.NewGuid();
        logger.LogInformation("Creating a new document with ID: '{Id}'.", model.DocumentId);
        newDocument.Id = model.DocumentId;
        newDocument.Revision = Guid.NewGuid();
        newDocument.Content = model.InputMarkdown;
        newDocument.Title = string.IsNullOrWhiteSpace(model.Title)
            ? model.InputMarkdown.SafeSubstring(40)
            : model.Title.Trim();
        context.MarkdownDocuments.Add(newDocument);
        var slugResult = await postUrlService.ChangeAsync(newDocument, model.Slug, model.ConfirmHistoricalSlugReuse);
        if (slugResult != SlugChangeResult.Success)
        {
            await LoadOptionsAsync(model);
            return SlugErrorResult(model, slugResult, ajax: false);
        }

        await context.SaveChangesAsync();
        return RedirectToAction(nameof(Edit), new { id = model.DocumentId, saved = true });
    }

    [Authorize]
    public async Task<IActionResult> Edit([Required][FromRoute] Guid id, [FromQuery] bool? saved = false)
    {
        var accessLevel = await documentAuthorizationService.GetAccessLevelAsync(User);
        if (accessLevel == DocumentAccessLevel.None) return Forbid();
        var document = await context.MarkdownDocuments
            .Include(d => d.Categories)
            .FirstOrDefaultAsync(d => d.Id == id);

        if (document == null)
        {
            return NotFound("The document was not found.");
        }

        if (!DocumentAuthorizationService.CanModify(accessLevel, document)) return Forbid();

        var model = new IndexViewModel(document.Title ?? "Untitled Post")
        {
            DocumentId = document.Id,
            Title = document.Title,
            InputMarkdown = document.Content ?? string.Empty,
            OutputHtml = mtohService.ConvertMarkdownToHtml(document.Content ?? string.Empty),
            IsEditing = true,
            SavedSuccessfully = saved ?? false,
            IsPublic = document.IsPublic,
            PublicLink = EditorLink(document),
            Slug = document.Slug,
            Revision = document.Revision,
            PublishedAt = document.PublishedAt ?? (document.IsPublic ? document.CreationTime : null),
            Tags = document.Tags,
            CategoryIds = document.Categories.Select(c => c.Id).ToArray(),
            HeroImageUrl = document.HeroImageUrl,
            IsFeatured = document.IsFeatured,
            AuthorOverride = document.AuthorOverride,
            OriginUrl = document.OriginUrl,
            OriginalLanguage = document.SourceCultureManual ? document.SourceCulture : null,
            CommentsDisabled = document.CommentsDisabled,
            ExcludeFromFeed = document.ExcludeFromFeed
        };
        await LoadOptionsAsync(model);

        return this.StackView(model: model, viewName: nameof(Editor));
    }

    /// <summary>
    /// AJAX quick save endpoint for Ctrl+S. Saves the document without page refresh.
    /// </summary>
    [HttpPost]
    [Authorize]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> SaveUpdate(IndexViewModel model)
    {
        var accessLevel = await documentAuthorizationService.GetAccessLevelAsync(User);
        if (accessLevel == DocumentAccessLevel.None) return Forbid();
        if (!ModelState.IsValid)
        {
            var errors = ModelState.Values
                .SelectMany(v => v.Errors)
                .Select(e => e.ErrorMessage)
                .ToList();
            return BadRequest(new { success = false, errors });
        }

        var userId = userManager.GetUserId(User);
        if (string.IsNullOrWhiteSpace(userId))
        {
            return Unauthorized();
        }

        var documentInDb = await context.MarkdownDocuments.Include(d => d.Categories)
            .FirstOrDefaultAsync(d => d.Id == model.DocumentId);

        if (documentInDb == null)
        {
            return NotFound("Document not found. Use SaveNew to create a new document.");
        }

        if (!DocumentAuthorizationService.CanModify(accessLevel, documentInDb)) return Forbid();

        if (model.Visibility != null && accessLevel != DocumentAccessLevel.Full) return Forbid();
        if (model.Visibility is not (null or "publish" or "unpublish")) return BadRequest();
        if (model.Revision.HasValue && model.Revision != documentInDb.Revision)
            return Conflict(new { error = "This post changed in another session. Copy your edits before reloading." });

        await ApplyOptionsAsync(model, documentInDb);
        if (!ModelState.IsValid)
            return BadRequest(new { errors = ModelState.Values.SelectMany(v => v.Errors).Select(e => e.ErrorMessage) });
        documentInDb.Revision = Guid.NewGuid();
        if (model.Visibility != null) documentInDb.IsPublic = model.Visibility == "publish";
        if (documentInDb.IsPublic) documentInDb.PublishedAt ??= DateTime.UtcNow;

        var content = model.InputMarkdown;
        if (documentInDb.Content != content || documentInDb.Title != model.Title)
        {
            documentInDb.UpdatedAt = DateTime.UtcNow;
            documentInDb.Content = content;
            documentInDb.Title = model.Title;
            if (!documentInDb.SourceCultureManual) documentInDb.SourceCulture = null;
            // A detection job may have classified the previous revision while this edit was being saved.
            context.Entry(documentInDb).Property(d => d.SourceCulture).IsModified = true;
        }

        try
        {
            var slugResult = await postUrlService.ChangeAsync(documentInDb, model.Slug, model.ConfirmHistoricalSlugReuse);
            if (slugResult != SlugChangeResult.Success) return SlugErrorResult(model, slugResult, ajax: true);
            await context.SaveChangesAsync();
        }
        catch (DbUpdateConcurrencyException)
        {
            return Conflict(new
            {
                success = false,
                error = "The document's publication state changed while it was being edited. Reload before trying again."
            });
        }

        return Ok(new
        {
            success = true,
            documentId = model.DocumentId,
            revision = documentInDb.Revision,
            publicLink = EditorLink(documentInDb),
            slug = documentInDb.Slug,
            date = (documentInDb.PublishedAt ?? DateTime.UtcNow).ToString("yyyy/MM/dd", CultureInfo.InvariantCulture)
        });
    }

    private IActionResult SlugErrorResult(IndexViewModel model, SlugChangeResult result, bool ajax)
    {
        var message = result switch
        {
            SlugChangeResult.Invalid => "Use only lowercase English letters, numbers, and single hyphens.",
            SlugChangeResult.Occupied => "That URL is already used by this date's current or historical post.",
            SlugChangeResult.ConfirmationRequired => "This slug was previously used by this post. Reusing it may cause cached 301 redirects or a redirect loop.",
            _ => "The slug could not be saved."
        };
        if (ajax) return Conflict(new { success = false, code = result.ToString(), error = message });
        ModelState.AddModelError(nameof(model.Slug), message);
        return this.StackView(model, viewName: nameof(Editor));
    }

    [Authorize]
    [RenderInNavBar(
    NavGroupName = "Features",
    NavGroupOrder = 1,
    CascadedLinksGroupName = "Home",
    CascadedLinksIcon = "file-text",
    CascadedLinksOrder = 2,
    LinkText = "Posts",
    LinkOrder = 2)]
    public async Task<IActionResult> Posts([FromQuery] string? search)
    {
        var accessLevel = await documentAuthorizationService.GetAccessLevelAsync(User);
        if (accessLevel == DocumentAccessLevel.None) return Forbid();
        var trimmedSearch = string.IsNullOrWhiteSpace(search) ? null : search.Trim();

        var documentsQuery = context.MarkdownDocuments
            .Include(d => d.User)
            .AsQueryable();

        if (trimmedSearch != null)
        {
            documentsQuery = documentsQuery.Where(d =>
                (d.Title != null && d.Title.Contains(trimmedSearch)) ||
                (d.Content != null && d.Content.Contains(trimmedSearch)) ||
                d.User.DisplayName.Contains(trimmedSearch) ||
                (d.User.UserName != null && d.User.UserName.Contains(trimmedSearch)));
        }

        var documents = await documentsQuery
            .OrderByDescending(d => d.CreationTime)
            .ToListAsync();

        var model = new PostsViewModel
        {
            Posts = documents,
            SearchQuery = trimmedSearch
        };
        return this.StackView(model);
    }

    [Authorize, HttpGet]
    public async Task<IActionResult> Trash()
    {
        var access = await documentAuthorizationService.GetAccessLevelAsync(User);
        if (access == DocumentAccessLevel.None) return Forbid();
        var posts = await context.MarkdownDocuments.IgnoreQueryFilters().AsNoTracking()
            .Where(d => d.DeletedAt != null && (access == DocumentAccessLevel.Full || !d.IsPublic))
            .OrderByDescending(d => d.DeletedAt).ToListAsync();
        return this.StackView(new PostsViewModel { Posts = posts, PageTitle = "Recycle bin" });
    }

    [Authorize, HttpPost, ValidateAntiForgeryToken]
    public Task<IActionResult> Restore(Guid id) => ChangeTrashAsync(id, false);

    [Authorize(Policy = AppPermissionNames.CreateEditOrPublishAnyDocument), HttpPost, ValidateAntiForgeryToken]
    public Task<IActionResult> Purge(Guid id) => ChangeTrashAsync(id, true);

    private async Task<IActionResult> ChangeTrashAsync(Guid id, bool purge)
    {
        var access = await documentAuthorizationService.GetAccessLevelAsync(User);
        var doc = await context.MarkdownDocuments.IgnoreQueryFilters()
            .SingleOrDefaultAsync(d => d.Id == id && d.DeletedAt != null);
        if (doc == null) return NotFound();
        if (!DocumentAuthorizationService.CanModify(access, doc)) return Forbid();
        if (purge)
        {
            // Non-relational providers only cascade to tracked dependents.
            if (!context.Database.IsRelational())
            {
                await context.Comments.IgnoreQueryFilters().Where(c => c.DocumentId == id).LoadAsync();
                await context.LocalizedDocuments.IgnoreQueryFilters().Where(l => l.DocumentId == id).LoadAsync();
                await context.LocalizedAbstracts.IgnoreQueryFilters().Where(l => l.DocumentId == id).LoadAsync();
                await context.PostLikes.IgnoreQueryFilters().Where(l => l.DocumentId == id).LoadAsync();
                await context.PostSlugAliases.IgnoreQueryFilters().Where(a => a.DocumentId == id).LoadAsync();
                await context.Entry(doc).Collection(d => d.Categories).LoadAsync();
            }
            context.MarkdownDocuments.Remove(doc);
        }
        else
        {
            doc.DeletedAt = null;
            doc.Revision = Guid.NewGuid();
        }

        try
        {
            await context.SaveChangesAsync();
        }
        catch (DbUpdateConcurrencyException)
        {
            return Conflict("The recycle bin changed. Reload before trying again.");
        }
        return RedirectToAction(nameof(Trash));
    }

    // GET: /Home/Delete/{guid}
    [Authorize]
    public async Task<IActionResult> Delete(Guid? id)
    {
        var accessLevel = await documentAuthorizationService.GetAccessLevelAsync(User);
        if (accessLevel == DocumentAccessLevel.None) return Forbid();
        if (id == null)
        {
            return NotFound();
        }

        var document = await context.MarkdownDocuments
            .Include(d => d.User)
            .FirstOrDefaultAsync(d => d.Id == id);

        if (document == null)
        {
            return NotFound();
        }

        if (!DocumentAuthorizationService.CanModify(accessLevel, document)) return Forbid();

        return this.StackView(new DeleteViewModel
        {
            Document = document
        });
    }

    // POST: /Home/Delete/{guid}
    [HttpPost, ActionName("Delete")]
    [ValidateAntiForgeryToken]
    [Authorize]
    public async Task<IActionResult> DeleteConfirmed(Guid id)
    {
        var accessLevel = await documentAuthorizationService.GetAccessLevelAsync(User);
        if (accessLevel == DocumentAccessLevel.None) return Forbid();
        var userId = userManager.GetUserId(User);
        var document = await context.MarkdownDocuments
            .FirstOrDefaultAsync(d => d.Id == id);

        if (document == null)
        {
            return NotFound();
        }

        if (!DocumentAuthorizationService.CanModify(accessLevel, document)) return Forbid();

        document.DeletedAt = DateTime.UtcNow;
        document.Revision = Guid.NewGuid();
        try
        {
            await context.SaveChangesAsync();
        }
        catch (DbUpdateConcurrencyException)
        {
            return Conflict("The document's publication state changed before deletion. Reload before trying again.");
        }

        logger.LogInformation("Document with ID: '{Id}' was deleted by user: '{UserId}'.", id, userId);

        return RedirectToAction(nameof(Posts));
    }

    /// <summary>
    /// Make a document public.
    /// </summary>
    [HttpPost]
    [Authorize(Policy = AppPermissionNames.CreateEditOrPublishAnyDocument)]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> MakePublic([Required][FromRoute] Guid id)
    {
        var document = await context.MarkdownDocuments
            .FirstOrDefaultAsync(d => d.Id == id);

        if (document == null)
        {
            return NotFound("The document was not found.");
        }

        if (!document.IsPublic)
        {
            document.IsPublic = true;
            document.Revision = Guid.NewGuid();
            document.PublishedAt ??= DateTime.UtcNow;
            var result = await postUrlService.ChangeAsync(document, document.Slug, false);
            if (result != SlugChangeResult.Success) return Conflict("Publication URL unavailable.");
            await context.SaveChangesAsync();
            var userId = userManager.GetUserId(User);
            logger.LogInformation("Document with ID: '{DocumentId}' was made public by user: '{UserId}'.",
                id, userId);
        }

        return Ok();
    }

    /// <summary>
    /// Make a document private.
    /// </summary>
    [HttpPost]
    [Authorize(Policy = AppPermissionNames.CreateEditOrPublishAnyDocument)]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> MakePrivate([Required][FromRoute] Guid id)
    {
        var document = await context.MarkdownDocuments
            .FirstOrDefaultAsync(d => d.Id == id);

        if (document == null)
        {
            return NotFound("The document was not found.");
        }

        if (document.IsPublic)
        {
            document.IsPublic = false;
            document.Revision = Guid.NewGuid();
            await context.SaveChangesAsync();
            var userId = userManager.GetUserId(User);
            logger.LogInformation("Document with ID: '{DocumentId}' was made private by user: '{UserId}'.",
                id, userId);
        }

        return Ok();
    }

    /// <summary>
    /// GET: Localization editor for a document. Shows all configured languages and their translations.
    /// </summary>
    [Authorize(Policy = AppPermissionNames.CreateEditOrPublishAnyDocument)]
    [HttpGet]
    public async Task<IActionResult> Localize([Required][FromRoute] Guid id)
    {
        var document = await context.MarkdownDocuments
            .Include(d => d.LocalizedDocuments)
            .FirstOrDefaultAsync(d => d.Id == id);

        if (document == null)
        {
            return NotFound("The document was not found.");
        }

        var languagesRaw = await globalSettingsService.GetSettingValueAsync(SettingsMap.LocalizationLanguages);
        var cultures = languagesRaw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var languageList = new List<LanguageInfo>();

        foreach (var code in cultures)
        {
            try
            {
                var cultureInfo = CultureInfo.GetCultureInfo(code);
                var localized = document.LocalizedDocuments
                    .FirstOrDefault(ld => string.Equals(ld.Culture, code, StringComparison.OrdinalIgnoreCase));

                languageList.Add(new LanguageInfo
                {
                    Culture = code,
                    NativeName = cultureInfo.NativeName,
                    HasTranslation = localized != null,
                    LastLocalizedAt = localized?.LastLocalizedAt
                });
            }
            catch (CultureNotFoundException)
            {
                logger.LogWarning("Invalid culture code in LocalizationLanguages setting: {Code}", code);
            }
        }

        var model = new LocalizeViewModel(document.Title ?? "Untitled Document")
        {
            DocumentId = document.Id,
            DocumentTitle = document.Title ?? "Untitled Document",
            SourceCulture = document.SourceCulture,
            UpdatedAt = document.UpdatedAt,
            Languages = languageList
        };

        return this.StackView(model, nameof(Localize));
    }

    /// <summary>
    /// GET: Returns JSON with localization data for a specific document and culture.
    /// </summary>
    [Authorize(Policy = AppPermissionNames.CreateEditOrPublishAnyDocument)]
    [HttpGet]
    public async Task<IActionResult> LocalizeData([Required] Guid id, [Required] string culture)
    {
        var document = await context.MarkdownDocuments
            .Include(d => d.LocalizedDocuments)
            .FirstOrDefaultAsync(d => d.Id == id);

        if (document == null)
        {
            return NotFound("The document was not found.");
        }

        var localized = document.LocalizedDocuments
            .FirstOrDefault(ld => string.Equals(ld.Culture, culture, StringComparison.OrdinalIgnoreCase));

        return Json(new
        {
            documentId = document.Id,
            documentTitle = document.Title,
            sourceCulture = document.SourceCulture,
            updatedAt = document.UpdatedAt,
            culture,
            localizedTitle = localized?.LocalizedTitle ?? string.Empty,
            localizedContent = localized?.LocalizedContent ?? string.Empty,
            lastLocalizedAt = localized?.LastLocalizedAt
        });
    }

    /// <summary>
    /// POST: Saves a manual localization correction via AJAX.
    /// </summary>
    [Authorize(Policy = AppPermissionNames.CreateEditOrPublishAnyDocument)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> SaveLocalization([Required] Guid documentId, [Required] string culture,
        string localizedTitle, string localizedContent)
    {
        var document = await context.MarkdownDocuments
            .FirstOrDefaultAsync(d => d.Id == documentId);

        if (document == null)
        {
            return NotFound("The document was not found.");
        }

        if (!ModelState.IsValid || localizedTitle is null or { Length: > 200 } || localizedContent is null or { Length: > MarkdownDocument.MaxContentLength })
            return BadRequest(new { error = "Check the translation length. The limits are 200 characters for titles and 1,000,000 for content." });

        var existing = await context.LocalizedDocuments
            .FirstOrDefaultAsync(ld => ld.DocumentId == documentId &&
                                       ld.Culture == culture);

        if (existing == null)
        {
            context.LocalizedDocuments.Add(new LocalizedDocument
            {
                DocumentId = documentId,
                Culture = culture,
                LocalizedTitle = localizedTitle,
                LocalizedContent = localizedContent,
                LastLocalizedAt = DateTime.UtcNow
            });
        }
        else
        {
            existing.LocalizedTitle = localizedTitle;
            existing.LocalizedContent = localizedContent;
            existing.LastLocalizedAt = DateTime.UtcNow;
        }

        await context.SaveChangesAsync();

        var userId = userManager.GetUserId(User);
        logger.LogInformation(
            "User '{UserId}' manually updated localization for document '{DocumentId}' to culture '{Culture}'.",
            userId, documentId, culture);

        return Ok(new { success = true });
    }

    /// <summary>
    /// GET: Abstract localization editor for a document. Shows all configured languages and their abstracts.
    /// </summary>
    [Authorize(Policy = AppPermissionNames.CreateEditOrPublishAnyDocument)]
    [HttpGet]
    public async Task<IActionResult> AbstractLocalize([Required][FromRoute] Guid id)
    {
        var document = await context.MarkdownDocuments
            .FirstOrDefaultAsync(d => d.Id == id);

        if (document == null)
        {
            return NotFound("The document was not found.");
        }

        var languagesRaw = await globalSettingsService.GetSettingValueAsync(SettingsMap.LocalizationLanguages);
        var cultures = languagesRaw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        var allAbstracts = await context.LocalizedAbstracts
            .Where(la => la.DocumentId == id)
            .ToListAsync();

        var languageList = new List<AbstractLanguageInfo>();

        foreach (var code in cultures)
        {
            try
            {
                var cultureInfo = CultureInfo.GetCultureInfo(code);
                var localized = allAbstracts
                    .FirstOrDefault(la => string.Equals(la.Culture, code, StringComparison.OrdinalIgnoreCase));

                languageList.Add(new AbstractLanguageInfo
                {
                    Culture = code,
                    NativeName = cultureInfo.NativeName,
                    HasTranslation = localized != null,
                    LastGeneratedAt = localized?.LastGeneratedAt,
                    IsSourceCulture = string.Equals(code, document.SourceCulture, StringComparison.OrdinalIgnoreCase)
                });
            }
            catch (CultureNotFoundException)
            {
                logger.LogWarning("Invalid culture code in LocalizationLanguages setting: {Code}", code);
            }
        }

        var model = new AbstractLocalizeViewModel(document.Title ?? "Untitled Document")
        {
            DocumentId = document.Id,
            DocumentTitle = document.Title ?? "Untitled Document",
            SourceCulture = document.SourceCulture,
            UpdatedAt = document.UpdatedAt,
            Languages = languageList
        };

        return this.StackView(model, nameof(AbstractLocalize));
    }

    /// <summary>
    /// GET: Returns JSON with abstract data for a specific document and culture.
    /// </summary>
    [Authorize(Policy = AppPermissionNames.CreateEditOrPublishAnyDocument)]
    [HttpGet]
    public async Task<IActionResult> AbstractLocalizeData([Required] Guid id, [Required] string culture)
    {
        var document = await context.MarkdownDocuments
            .FirstOrDefaultAsync(d => d.Id == id);

        if (document == null)
        {
            return NotFound("The document was not found.");
        }

        var localized = await context.LocalizedAbstracts
            .FirstOrDefaultAsync(la => la.DocumentId == id &&
                                       la.Culture == culture);

        var isSourceCulture = string.Equals(culture, document.SourceCulture, StringComparison.OrdinalIgnoreCase);

        return Json(new
        {
            documentId = document.Id,
            documentTitle = document.Title,
            sourceCulture = document.SourceCulture,
            culture,
            abstractText = localized?.Abstract ?? string.Empty,
            lastGeneratedAt = localized?.LastGeneratedAt,
            isSourceCulture
        });
    }

    /// <summary>
    /// POST: Saves a manual abstract correction via AJAX.
    /// </summary>
    [Authorize(Policy = AppPermissionNames.CreateEditOrPublishAnyDocument)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> SaveAbstractLocalization([Required] Guid documentId, [Required] string culture,
        string abstractText)
    {
        var document = await context.MarkdownDocuments
            .FirstOrDefaultAsync(d => d.Id == documentId);

        if (document == null)
        {
            return NotFound("The document was not found.");
        }

        if (abstractText is null or { Length: > 8192 })
            return BadRequest(new { error = "Abstracts must be at most 8192 characters." });

        var existing = await context.LocalizedAbstracts
            .FirstOrDefaultAsync(la => la.DocumentId == documentId &&
                                       la.Culture == culture);

        if (existing == null)
        {
            context.LocalizedAbstracts.Add(new LocalizedAbstract
            {
                DocumentId = documentId,
                Culture = culture,
                Abstract = abstractText,
                LastGeneratedAt = DateTime.UtcNow
            });
        }
        else
        {
            existing.Abstract = abstractText;
            existing.LastGeneratedAt = DateTime.UtcNow;
        }

        var isSourceCulture = string.Equals(culture, document.SourceCulture, StringComparison.OrdinalIgnoreCase);

        if (isSourceCulture)
        {
            var otherAbstracts = await context.LocalizedAbstracts
                .Where(la => la.DocumentId == documentId &&
                             la.Culture != culture)
                .ToListAsync();

            foreach (var other in otherAbstracts)
            {
                other.LastGeneratedAt = DateTime.MinValue;
            }

            var userId = userManager.GetUserId(User);
            logger.LogInformation(
                "User '{UserId}' updated source abstract for document '{DocumentId}' ({Culture}). " +
                "{Count} other language abstract(s) invalidated for re-translation.",
                userId, documentId, culture, otherAbstracts.Count);
        }
        else
        {
            var userId = userManager.GetUserId(User);
            logger.LogInformation(
                "User '{UserId}' manually updated abstract for document '{DocumentId}' to culture '{Culture}'.",
                userId, documentId, culture);
        }

        await context.SaveChangesAsync();

        return Ok(new { success = true, isSourceCulture });
    }
}
