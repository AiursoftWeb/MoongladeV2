using System.Net;
using Aiursoft.MoongladeV2.Configuration;
using Aiursoft.MoongladeV2.Entities;
using Aiursoft.MoongladeV2.Services;
using Microsoft.EntityFrameworkCore;

namespace Aiursoft.MoongladeV2.Tests.IntegrationTests;

[TestClass]
public sealed class AgentControllerTests : TestBase
{
    private async Task ConfigureAgentAsync(bool configured, bool allowAnonymous = true)
    {
        using var scope = Server!.Services.CreateScope();
        var settings = scope.ServiceProvider.GetRequiredService<GlobalSettingsService>();
        await settings.UpdateSettingAsync(SettingsMap.OpenAiAgentInstance, configured ? "https://agent.example/v1/chat/completions" : string.Empty);
        await settings.UpdateSettingAsync(SettingsMap.OpenAiAgentModel, configured ? "test-model" : string.Empty);
        await settings.UpdateSettingAsync(SettingsMap.AllowAnonymousAgent, allowAnonymous ? "True" : "False");
    }

    private async Task<MarkdownDocument> SeedPublishedPostAsync()
    {
        using var scope = Server!.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<TemplateDbContext>();
        var admin = await db.Users.FirstAsync();
        var post = new MarkdownDocument
        {
            Id = Guid.NewGuid(),
            UserId = admin.Id,
            Title = "Hello Floating Blog Assistant",
            Slug = "hello-floating-blog-assistant",
            CreationTime = new DateTime(2026, 12, 14, 10, 0, 0, DateTimeKind.Utc),
            SlugDate = new DateTime(2026, 12, 14, 0, 0, 0, DateTimeKind.Utc),
            Tags = "ai,blog",
            Content = "## Intro\nThis published post is readable by visitors and the blog assistant.",
            IsPublic = true
        };
        db.MarkdownDocuments.Add(post);
        await db.SaveChangesAsync();
        return post;
    }

    [TestMethod]
    public async Task FloatingWidget_RendersForAnonymousVisitorsOnBlogAndPostPagesWhenConfigured()
    {
        await ConfigureAgentAsync(configured: true, allowAnonymous: true);
        var post = await SeedPublishedPostAsync();
        try
        {
            var homeResponse = await Http.GetAsync("/");
            Assert.AreEqual(HttpStatusCode.OK, homeResponse.StatusCode);
            var homeHtml = await homeResponse.Content.ReadAsStringAsync();
            Assert.Contains("id=\"doc-assistant-widget\"", homeHtml);
            Assert.Contains("Blog Assistant", homeHtml);
            Assert.Contains("Guest mode: up to 4 questions every 15 minutes.", homeHtml);

            var postUrl = PostUrlService.BuildUrl(post);
            var postResponse = await Http.GetAsync(postUrl);
            Assert.AreEqual(HttpStatusCode.OK, postResponse.StatusCode);
            var postHtml = await postResponse.Content.ReadAsStringAsync();
            Assert.Contains("id=\"doc-assistant-widget\"", postHtml);
            Assert.Contains($"data-current-doc-path=\"{post.Id:D}\"", postHtml);
            Assert.Contains("Hello Floating Blog Assistant", postHtml);
        }
        finally
        {
            using var scope = Server!.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<TemplateDbContext>();
            var existing = await db.MarkdownDocuments.FindAsync(post.Id);
            if (existing != null)
            {
                db.MarkdownDocuments.Remove(existing);
                await db.SaveChangesAsync();
            }
            await ConfigureAgentAsync(configured: false, allowAnonymous: true);
        }
    }

    [TestMethod]
    public async Task FloatingWidget_HiddenWhenUnconfiguredOrAnonymousDisabled()
    {
        await ConfigureAgentAsync(configured: false, allowAnonymous: true);
        var unconfiguredHome = await Http.GetAsync("/");
        Assert.AreEqual(HttpStatusCode.OK, unconfiguredHome.StatusCode);
        Assert.DoesNotContain("id=\"doc-assistant-widget\"", await unconfiguredHome.Content.ReadAsStringAsync());

        await ConfigureAgentAsync(configured: true, allowAnonymous: false);
        var anonBlockedHome = await Http.GetAsync("/");
        Assert.AreEqual(HttpStatusCode.OK, anonBlockedHome.StatusCode);
        Assert.DoesNotContain("id=\"doc-assistant-widget\"", await anonBlockedHome.Content.ReadAsStringAsync());

        var agentBlocked = await Http.GetAsync("/Agent");
        Assert.AreEqual(HttpStatusCode.Redirect, agentBlocked.StatusCode);

        await ConfigureAgentAsync(configured: false, allowAnonymous: true);
    }

    [TestMethod]
    public async Task StandaloneAgentPage_SetsNoIndexHeader_RejectsLegacyPost_AndRobotsDisallowsAgent()
    {
        await ConfigureAgentAsync(configured: true, allowAnonymous: true);

        var getResponse = await Http.GetAsync("/Agent");
        Assert.AreEqual(HttpStatusCode.OK, getResponse.StatusCode);
        Assert.AreEqual("noindex, nofollow", getResponse.Headers.GetValues("X-Robots-Tag").Single());
        var html = await getResponse.Content.ReadAsStringAsync();
        Assert.Contains("Blog Assistant", html);
        Assert.Contains("__RequestVerificationToken", html);

        var postResponse = await Http.PostAsync("/Agent", new FormUrlEncodedContent([
            new KeyValuePair<string, string>("Question", "spam bot submission")
        ]));
        Assert.AreEqual(HttpStatusCode.MethodNotAllowed, postResponse.StatusCode);

        var robotsResponse = await Http.GetAsync("/robots.txt");
        Assert.AreEqual(HttpStatusCode.OK, robotsResponse.StatusCode);
        var robotsText = await robotsResponse.Content.ReadAsStringAsync();
        Assert.Contains("Disallow: /Agent", robotsText);

        await ConfigureAgentAsync(configured: false, allowAnonymous: true);
    }
}
