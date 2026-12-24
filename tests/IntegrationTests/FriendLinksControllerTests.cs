using System.Net;
using System.Text.RegularExpressions;

namespace Aiursoft.MoongladeV2.Tests.IntegrationTests;

[TestClass]
public class FriendLinksControllerTests : TestBase
{
    [TestMethod]
    public async Task AdminCanManagePublicLinks()
    {
        Assert.AreEqual(HttpStatusCode.Found, (await Http.GetAsync("/FriendLinks")).StatusCode);
        await LoginAsAdmin();
        Task<HttpResponseMessage> Save(string title, string url, string? id = null) =>
            PostForm("/FriendLinks/Save", new()
            {
                ["Input.Title"] = title,
                ["Input.LinkUrl"] = url,
                ["Input.Id"] = id ?? Guid.Empty.ToString()
            }, "/FriendLinks");

        Assert.AreEqual(HttpStatusCode.OK, (await Save("Unsafe", "javascript:alert(1)")).StatusCode);
        Assert.IsFalse((await Http.GetStringAsync("/")).Contains("friend-links"));
        Assert.AreEqual(HttpStatusCode.Found, (await Save("Zeta", "https://z.example/")).StatusCode);
        var page = await Http.GetStringAsync("/FriendLinks");
        var id = Regex.Match(page, "name=\"id\" value=\"([a-f0-9-]+)\"").Groups[1].Value;
        Assert.IsTrue(Guid.TryParse(id, out _));
        Assert.AreEqual(HttpStatusCode.Found, (await Save("Alpha", "https://a.example/")).StatusCode);
        var html = await Http.GetStringAsync("/");
        StringAssert.Contains(html, "https://a.example/");
        Assert.IsTrue(html.IndexOf("https://a.example/", StringComparison.Ordinal) <
                      html.IndexOf("https://z.example/", StringComparison.Ordinal));
        Assert.AreEqual(HttpStatusCode.Found, (await Save("Beta", "https://b.example/", id)).StatusCode);
        StringAssert.Contains(await Http.GetStringAsync("/"), "https://b.example/");
        StringAssert.Contains(await Http.GetStringAsync("/FriendLinks/Export"), "https://b.example/");
        var hidden = await PostForm("/GlobalSettings/Edit", new()
        {
            ["Key"] = "ShowFriendLinks", ["Value"] = "False"
        }, "/GlobalSettings");
        Assert.AreEqual(HttpStatusCode.Found, hidden.StatusCode);
        Assert.IsFalse((await Http.GetStringAsync("/")).Contains("friend-links"));
        var deleted = await PostForm("/FriendLinks/Delete", new() { ["id"] = id }, "/FriendLinks");
        Assert.AreEqual(HttpStatusCode.Found, deleted.StatusCode);
        Assert.IsFalse((await Http.GetStringAsync("/FriendLinks/Export")).Contains("https://b.example/"));
    }
}
