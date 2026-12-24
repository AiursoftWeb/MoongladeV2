using System.Net;
using Aiursoft.MoongladeV2.Authorization;
using Aiursoft.MoongladeV2.Entities;
using Aiursoft.MoongladeV2.Services;
using Microsoft.EntityFrameworkCore;

namespace Aiursoft.MoongladeV2.Tests.IntegrationTests;

[TestClass]
public class PublishingTests : TestBase
{
    private static async Task<MarkdownDocument> SeedPost(TemplateDbContext db, bool published = false)
    {
        var post = new MarkdownDocument
        {
            Title = "Saved draft",
            Content = "Old text",
            Slug = "saved-draft",
            SlugDate = new DateTime(2020, 2, 3),
            CreationTime = new DateTime(2020, 2, 3),
            UserId = (await db.Users.FirstAsync()).Id,
            IsPublic = published
        };
        db.MarkdownDocuments.Add(post);
        await db.SaveChangesAsync();
        return post;
    }

    [TestMethod]
    public async Task Publish_SavesCurrentContentAndOptions_RejectsStaleChanges()
    {
        await LoginAsAdmin();
        using var scope = Server!.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<TemplateDbContext>();
        var post = await SeedPost(db);
        var category = new BlogCategory { Name = "Development" };
        db.BlogCategories.Add(category);
        await db.SaveChangesAsync();
        var edit = $"/Home/Edit/{post.Id}";
        StringAssert.Contains(await Http.GetStringAsync(edit), $"/share/{post.Id}");
        var form = new Dictionary<string, string>
        {
            ["Title"] = "Latest changes", ["InputMarkdown"] = new string('x', 66000) + "TAIL",
            ["DocumentId"] = post.Id.ToString(), ["Slug"] = "latest-changes", ["Visibility"] = "publish",
            ["Revision"] = post.Revision.ToString(), ["OptionsSubmitted"] = "true",
            ["CategoryIds"] = category.Id.ToString(), ["Tags"] = "dotnet，Azure,Dotnet",
            ["AuthorOverride"] = "Byline", ["HeroImageUrl"] = "/images/cover.jpg",
            ["IsFeatured"] = "true", ["ExcludeFromFeed"] = "true", ["CommentsDisabled"] = "true",
            ["OriginalLanguage"] = "en-US"
        };
        var before = DateTime.UtcNow;
        var response = await PostForm("/Home/SaveUpdate", form, edit);
        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode, await response.Content.ReadAsStringAsync());
        using var result = System.Text.Json.JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.AreEqual("latest-changes", result.RootElement.GetProperty("slug").GetString());
        Assert.AreNotEqual(Guid.Empty, result.RootElement.GetProperty("revision").GetGuid());
        db.ChangeTracker.Clear();
        var saved = await db.MarkdownDocuments.Include(d => d.Categories).SingleAsync(d => d.Id == post.Id);
        Assert.IsTrue(saved.IsPublic && saved.PublishedAt >= before);
        Assert.AreEqual(saved.PublishedAt.Value.Date, saved.SlugDate);
        Assert.AreEqual("Development", saved.Categories.Single().Name);
        Assert.AreEqual("dotnet,Azure", saved.Tags);
        Assert.AreEqual(form["InputMarkdown"], saved.Content);
        var url = PostUrlService.BuildUrl(saved);
        var html = await Http.GetStringAsync(url);
        StringAssert.Contains(html, "Byline");
        Assert.IsFalse(html.Contains("id=\"comment-form\""));
        StringAssert.Contains(await Http.GetStringAsync($"/?category={category.Id}&featured=true"), saved.Title!);
        Assert.IsFalse((await Http.GetStringAsync("/rss")).Contains(url));
        form["InputMarkdown"] = "Stale tab";
        Assert.AreEqual(HttpStatusCode.Conflict, (await PostForm("/Home/SaveUpdate", form, edit)).StatusCode);
        form["Revision"] = saved.Revision.ToString();
        form["Visibility"] = "unpublish";
        form["InputMarkdown"] = "Updated during unpublish";
        Assert.AreEqual(HttpStatusCode.OK, (await PostForm("/Home/SaveUpdate", form, edit)).StatusCode);
        await db.Entry(saved).ReloadAsync();
        Assert.IsFalse(saved.IsPublic);
        Assert.AreEqual(form["InputMarkdown"], saved.Content);
        Assert.AreEqual(HttpStatusCode.NotFound, (await Http.GetAsync(url)).StatusCode);
    }

    [TestMethod]
    public async Task InvalidPublish_LeavesDraftUnchanged()
    {
        await LoginAsAdmin();
        using var scope = Server!.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<TemplateDbContext>();
        var draft = await SeedPost(db);
        var form = new Dictionary<string, string>
        {
            ["DocumentId"] = draft.Id.ToString(), ["InputMarkdown"] = "New text",
            ["Slug"] = "bad slug", ["Visibility"] = "publish"
        };
        var edit = $"/Home/Edit/{draft.Id}";
        Assert.AreEqual(HttpStatusCode.Conflict, (await PostForm("/Home/SaveUpdate", form, edit)).StatusCode);
        form["Slug"] = "valid-slug";
        form["InputMarkdown"] = new string('x', MarkdownDocument.MaxContentLength + 1);
        Assert.AreEqual(HttpStatusCode.BadRequest, (await PostForm("/Home/SaveUpdate", form, edit)).StatusCode);
        await db.Entry(draft).ReloadAsync();
        Assert.IsFalse(draft.IsPublic);
        Assert.AreEqual("Old text", draft.Content);
        Assert.IsNull(draft.PublishedAt);
    }

    [TestMethod]
    public async Task DraftEditors_CannotPublishThroughSaveUpdate()
    {
        var (email, password) = await RegisterAndLoginAsync();
        await GrantPermissionToUser(email, AppPermissionNames.CreateEditOrDeleteDraftDocument);
        await ReloginAsync(email, password);
        using var scope = Server!.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<TemplateDbContext>();
        var post = await SeedPost(db);
        var response = await PostForm("/Home/SaveUpdate", new()
        {
            ["DocumentId"] = post.Id.ToString(), ["InputMarkdown"] = "New", ["Visibility"] = "publish"
        }, $"/Home/Edit/{post.Id}");
        Assert.IsTrue(response.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.Redirect);
        await db.Entry(post).ReloadAsync();
        Assert.IsFalse(post.IsPublic);
    }

    [TestMethod]
    public async Task RecycleBin_HidesPostAndRelatedData_RestoresAndPurges()
    {
        await LoginAsAdmin();
        using var scope = Server!.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<TemplateDbContext>();
        var post = await SeedPost(db, true);
        db.Comments.Add(new Comment { DocumentId = post.Id, GuestName = "Reader", Content = "Keep me" });
        db.LocalizedDocuments.Add(new LocalizedDocument
        {
            DocumentId = post.Id, Culture = "zh-CN", LocalizedTitle = "Translation", LocalizedContent = "Translated body"
        });
        await db.SaveChangesAsync();
        var url = PostUrlService.BuildUrl(post);
        StringAssert.Contains(await Http.GetStringAsync(url + "?language=zh-CN"), "Translated body");
        StringAssert.Contains(await Http.GetStringAsync(url + "?mode=original"), "Old text");
        var delete = $"/Home/Delete/{post.Id}";
        AssertRedirect(await PostForm(delete, new()), "/Home/Posts");
        Assert.AreEqual(HttpStatusCode.NotFound, (await Http.GetAsync(url)).StatusCode);
        Assert.IsFalse((await Http.GetStringAsync("/rss")).Contains(url));
        Assert.IsFalse((await Http.GetStringAsync("/sitemap.xml")).Contains(url));
        Assert.IsFalse(await db.Comments.AnyAsync(c => c.DocumentId == post.Id));
        Assert.IsTrue(await db.Comments.IgnoreQueryFilters().AnyAsync(c => c.DocumentId == post.Id));
        AssertRedirect(await PostForm($"/Home/Restore/{post.Id}", new(), "/Home/Trash"), "/Home/Trash");
        StringAssert.Contains(await Http.GetStringAsync(url), "Keep me");
        Assert.IsTrue(await db.LocalizedDocuments.AnyAsync(d => d.DocumentId == post.Id));
        AssertRedirect(await PostForm(delete, new()), "/Home/Posts");
        AssertRedirect(await PostForm($"/Home/Purge/{post.Id}", new(), "/Home/Trash"), "/Home/Trash");
        Assert.IsFalse(await db.MarkdownDocuments.IgnoreQueryFilters().AnyAsync(d => d.Id == post.Id));
        Assert.IsFalse(await db.Comments.IgnoreQueryFilters().AnyAsync(d => d.DocumentId == post.Id));
    }

    [TestMethod]
    public async Task TagManagement_MergesAndRemovesTagsWithoutChangingTheArticle()
    {
        await LoginAsAdmin();
        using var scope = Server!.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<TemplateDbContext>();
        var post = await SeedPost(db, true);
        post.Tags = "CLI, .NET, documentation";
        await db.SaveChangesAsync();
        var initialRevision = post.Revision;
        var management = "/Publishing";
        var merge = await PostForm("/Publishing/Tag", new() { ["tag"] = "cli", ["replacement"] = ".NET" }, management);
        Assert.AreEqual(HttpStatusCode.Redirect, merge.StatusCode);
        await db.Entry(post).ReloadAsync();
        Assert.AreEqual(".NET,documentation", post.Tags);
        Assert.AreNotEqual(initialRevision, post.Revision);
        await PostForm("/Publishing/Tag", new() { ["tag"] = ".NET", ["remove"] = "true" }, management);
        await db.Entry(post).ReloadAsync();
        Assert.AreEqual("documentation", post.Tags);
        Assert.AreEqual("Old text", post.Content);
    }

    [TestMethod]
    public async Task LongTranslation_IsPreservedAndOversizeReplacementRejected()
    {
        await LoginAsAdmin();
        using var scope = Server!.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<TemplateDbContext>();
        var post = await SeedPost(db);
        var form = new Dictionary<string, string>
        {
            ["documentId"] = post.Id.ToString(), ["culture"] = "zh-CN",
            ["localizedTitle"] = "Long translation", ["localizedContent"] = new string('文', 66000) + "TAIL"
        };
        var saved = await PostForm("/Home/SaveLocalization", form, $"/Home/Edit/{post.Id}");
        Assert.AreEqual(HttpStatusCode.OK, saved.StatusCode);
        var expected = form["localizedContent"];
        form["localizedContent"] = new string('x', MarkdownDocument.MaxContentLength + 1);
        var rejected = await PostForm("/Home/SaveLocalization", form, $"/Home/Edit/{post.Id}");
        Assert.AreEqual(HttpStatusCode.BadRequest, rejected.StatusCode);
        var translation = await db.LocalizedDocuments.SingleAsync(l => l.DocumentId == post.Id);
        Assert.AreEqual(expected, translation.LocalizedContent);
    }

    [TestMethod]
    public async Task DoNotTrack_DoesNotIncrementViews()
    {
        using var scope = Server!.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<TemplateDbContext>();
        var post = await SeedPost(db, true);
        var views = scope.ServiceProvider.GetRequiredService<ViewCountService>();
        var before = views.GetCount(post.Id);
        using var request = new HttpRequestMessage(HttpMethod.Get, PostUrlService.BuildUrl(post));
        request.Headers.Add("DNT", "1");
        (await Http.SendAsync(request)).EnsureSuccessStatusCode();
        Assert.AreEqual(before, views.GetCount(post.Id));
    }

    [TestMethod]
    public async Task ReaderCanLikeOnceAndUndo()
    {
        using var scope = Server!.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<TemplateDbContext>();
        var post = await SeedPost(db, true);
        var url = PostUrlService.BuildUrl(post);
        var endpoint = $"/posts/{post.Id}/like";
        foreach (var liked in new[] { true, true, false })
        {
            var result = await PostForm(endpoint, new() { ["liked"] = liked.ToString() }, url);
            Assert.AreEqual(HttpStatusCode.OK, result.StatusCode);
            Assert.AreEqual(liked ? 1 : 0, await db.PostLikes.CountAsync(l => l.DocumentId == post.Id));
        }
    }
}
