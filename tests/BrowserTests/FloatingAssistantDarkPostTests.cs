using System.Text.RegularExpressions;
using Aiursoft.MoongladeV2.Configuration;
using Aiursoft.MoongladeV2.Controllers;
using Aiursoft.MoongladeV2.Entities;
using Aiursoft.MoongladeV2.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Aiursoft.MoongladeV2.Tests.BrowserTests;

[TestClass]
public sealed class FloatingAssistantDarkPostTests : BrowserTestBase
{
    [TestMethod]
    public async Task DarkModeBlogPostRendersDarkFloatingAssistantAndHidesEmptyMobileTextareaScrollbar()
    {
        var pageErrors = new List<string>();
        Page.PageError += (_, error) => pageErrors.Add(error);
        var screenshotDir = Environment.GetEnvironmentVariable("CAPTURE_ASSISTANT_SCREENSHOTS_DIR");
        if (!string.IsNullOrWhiteSpace(screenshotDir))
        {
            Directory.CreateDirectory(screenshotDir);
        }

        async Task MaybeScreenshotAsync(string fileName)
        {
            if (!string.IsNullOrWhiteSpace(screenshotDir))
            {
                await Page.ScreenshotAsync(new PageScreenshotOptions
                {
                    Path = Path.Combine(screenshotDir, fileName)
                });
            }
        }

        var slug = $"dark-post-assistant-{Guid.NewGuid():N}";
        using (var scope = Server!.Services.CreateScope())
        {
            var settings = scope.ServiceProvider.GetRequiredService<GlobalSettingsService>();
            await settings.UpdateSettingAsync(SettingsMap.OpenAiAgentInstance, "https://agent.example/v1/chat/completions");
            await settings.UpdateSettingAsync(SettingsMap.OpenAiAgentModel, "test-model");
            await settings.UpdateSettingAsync(SettingsMap.AllowAnonymousAgent, "True");

            var db = scope.ServiceProvider.GetRequiredService<TemplateDbContext>();
            var admin = await db.Users.FirstAsync();
            db.MarkdownDocuments.Add(new MarkdownDocument
            {
                Id = Guid.NewGuid(),
                UserId = admin.Id,
                Title = "Dark Mode Post Assistant Check",
                Slug = slug,
                CreationTime = new DateTime(2026, 12, 20, 10, 0, 0, DateTimeKind.Utc),
                SlugDate = new DateTime(2026, 12, 20, 0, 0, 0, DateTimeKind.Utc),
                Tags = "ui,darkmode",
                Content = "## Section One\nVerifies the floating assistant matches dark-mode blog post pages.",
                IsPublic = true
            });
            await db.SaveChangesAsync();
        }

        try
        {
            await Page.Context.AddCookiesAsync(
            [
                new Cookie
                {
                    Name = ThemeController.ThemeCookieKey,
                    Value = true.ToString(),
                    Url = Http.BaseAddress!.AbsoluteUri
                }
            ]);

            await Page.SetViewportSizeAsync(1280, 820);
            var response = await Page.GotoAsync($"/post/2026/12/20/{slug}");
            Assert.IsNotNull(response);
            Assert.IsTrue(response.Ok, $"Expected HTTP 200 for post page, got {response.Status}.");

            await Expect(Page.Locator("html")).ToHaveAttributeAsync("data-bs-theme", "dark");
            await Expect(Page.Locator("article.article-post-slug")).ToBeVisibleAsync();
            await Expect(Page.Locator("#doc-assistant-widget")).ToHaveClassAsync(new Regex("\\bis-dark\\b"));

            await Page.Locator("#doc-assistant-toggle").ClickAsync();
            await Expect(Page.Locator("#doc-assistant-widget")).ToHaveClassAsync(new Regex("\\bis-open\\b"));
            await Page.Locator("#doc-assistant-expand").ClickAsync();
            await Page.WaitForFunctionAsync("() => document.getElementById('doc-assistant-panel').getBoundingClientRect().width >= 660");

            var panelBg = await Page.EvaluateAsync<string>(
                "() => getComputedStyle(document.getElementById('doc-assistant-panel')).backgroundColor");
            Assert.AreEqual("rgb(27, 32, 44)", panelBg, $"Expected dark panel surface rgb(27, 32, 44), got {panelBg}.");
            await MaybeScreenshotAsync("moonglade-dark-post-desktop.png");

            // Tight 360x800 mobile viewport: empty textarea must hide vertical scrollbar and truncate placeholder
            await Page.SetViewportSizeAsync(360, 800);
            await Page.WaitForFunctionAsync("() => document.getElementById('doc-assistant-panel').getBoundingClientRect().width <= 360");

            var emptyOverflowY = await Page.EvaluateAsync<string>(
                "() => getComputedStyle(document.getElementById('doc-assistant-input')).overflowY");
            Assert.AreEqual("hidden", emptyOverflowY, $"Expected empty textarea overflow-y hidden on 360px mobile, got {emptyOverflowY}.");
            await MaybeScreenshotAsync("moonglade-dark-post-mobile-360.png");

            // 8 lines of text should clamp at 108px and restore vertical scrolling
            await Page.Locator("#doc-assistant-input").FillAsync("Line 1\nLine 2\nLine 3\nLine 4\nLine 5\nLine 6\nLine 7\nLine 8");
            var filledMetrics = await Page.EvaluateAsync<string>(@"() => {
                const el = document.getElementById('doc-assistant-input');
                return `${Math.round(el.getBoundingClientRect().height)}:${getComputedStyle(el).overflowY}`;
            }");
            var parts = filledMetrics.Split(':');
            var filledHeight = int.Parse(parts[0]);
            Assert.IsTrue(filledHeight is >= 96 and <= 112, $"Expected filled textarea height in [96, 112], got {filledMetrics}.");
            Assert.AreEqual("auto", parts[1], $"Expected filled textarea overflow-y auto, got {filledMetrics}.");

            // Clearing input restores hidden overflow-y
            await Page.Locator("#doc-assistant-input").FillAsync(string.Empty);
            var clearedOverflowY = await Page.EvaluateAsync<string>(
                "() => getComputedStyle(document.getElementById('doc-assistant-input')).overflowY");
            Assert.AreEqual("hidden", clearedOverflowY, $"Expected cleared textarea overflow-y hidden, got {clearedOverflowY}.");

            Assert.AreEqual(0, pageErrors.Count, $"Unexpected browser page errors: {string.Join(" | ", pageErrors)}");
        }
        finally
        {
            using var scope = Server!.Services.CreateScope();
            var settings = scope.ServiceProvider.GetRequiredService<GlobalSettingsService>();
            await settings.UpdateSettingAsync(SettingsMap.OpenAiAgentInstance, string.Empty);
            await settings.UpdateSettingAsync(SettingsMap.OpenAiAgentModel, string.Empty);
            await settings.UpdateSettingAsync(SettingsMap.AllowAnonymousAgent, "True");
        }
    }
}
