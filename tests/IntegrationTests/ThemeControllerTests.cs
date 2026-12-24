using Aiursoft.MoongladeV2.Configuration;
using Aiursoft.MoongladeV2.Models.ManageViewModels;

namespace Aiursoft.MoongladeV2.Tests.IntegrationTests;

[TestClass]
public class ThemeControllerTests : TestBase
{
    [TestMethod]
    public async Task BlogTheme_DefaultAppliesAcrossPublicViews()
    {
        StringAssert.Contains(await Http.GetStringAsync("/"), "data-default-theme=\"classic\"");
        await LoginAsAdmin();
        var page = await Http.GetStringAsync("/GlobalSettings");
        StringAssert.Contains(page, "id=\"form-BlogTheme\"");
        Assert.IsFalse(page.Contains("Classic (v1)"));
        var response = await PostForm("/GlobalSettings/Edit", new()
        {
            ["Key"] = SettingsMap.BlogTheme, ["Value"] = "modern"
        }, "/GlobalSettings");
        Assert.AreEqual(System.Net.HttpStatusCode.Found, response.StatusCode);
        foreach (var path in new[] { "/", "/tags", "/archive", "/search?q=example" })
        {
            var html = await Http.GetStringAsync(path);
            StringAssert.Contains(html, "data-default-theme=\"modern\"");
            Assert.IsFalse(html.Contains("data-blog-choice"));
            Assert.IsFalse(html.Contains("form-BlogTheme"));
            StringAssert.Contains(html, "blog-classic.css");
        }
    }

    [TestMethod]
    public async Task TestSwitchTheme()
    {
        var model = new SwitchThemeViewModel { Theme = "dark" };
        var response = await Http.PostAsJsonAsync("/api/switch-theme", model);
        response.EnsureSuccessStatusCode();
        
        // Verify cookie
        var cookies = response.Headers.GetValues("Set-Cookie");
        Assert.IsTrue(cookies.Any(c => c.Contains("prefer-dark=True")));
        using var request = new HttpRequestMessage(HttpMethod.Get, "/");
        request.Headers.Add("Cookie", "prefer-dark=True");
        using var home = await Http.SendAsync(request);
        StringAssert.Contains(await home.Content.ReadAsStringAsync(), "data-bs-theme=\"dark\"");
    }
}
