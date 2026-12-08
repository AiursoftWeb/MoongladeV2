using System.Text.Json;
using Aiursoft.MoongladeV2.Services;

namespace Aiursoft.MoongladeV2.Tests.UnitTests;

[TestClass]
public class BlogStructuredDataBuilderTests
{
    [TestMethod]
    public void BuildBlogPostingJsonLd_OutputsValidSchemaWithAllFields()
    {
        var json = BlogStructuredDataBuilder.BuildBlogPostingJsonLd(new BlogPostingStructuredData
        {
            Headline = "AnduinOS Future Blueprint",
            Description = "Roadmap for AnduinOS Pro and Server editions.",
            CanonicalUrl = "https://news.aiursoft.com/post/2026/11/19/blueprint",
            BaseUrl = "https://news.aiursoft.com",
            SiteName = "Aiursoft News",
            PublisherName = "Aiursoft",
            PublisherUrl = "https://www.aiursoft.com",
            PublisherLogoUrl = "https://news.aiursoft.com/apple-touch-icon.png",
            ImageUrl = "https://news.aiursoft.com/images/cover.png",
            AuthorName = "Anduin",
            InLanguage = "en-US",
            DatePublished = new DateTime(2026, 11, 19, 8, 0, 0, DateTimeKind.Utc),
            DateModified = new DateTime(2026, 11, 20, 9, 0, 0, DateTimeKind.Utc),
            WordCount = 850,
            Tags = ["AnduinOS", "Linux"]
        });

        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        Assert.AreEqual("https://schema.org", root.GetProperty("@context").GetString());
        Assert.AreEqual("BlogPosting", root.GetProperty("@type").GetString());
        Assert.AreEqual("AnduinOS Future Blueprint", root.GetProperty("headline").GetString());
        Assert.AreEqual("2026-11-19T08:00:00Z", root.GetProperty("datePublished").GetString());
        Assert.AreEqual("2026-11-20T09:00:00Z", root.GetProperty("dateModified").GetString());
        Assert.AreEqual(850, root.GetProperty("wordCount").GetInt32());
        Assert.AreEqual("AnduinOS, Linux", root.GetProperty("keywords").GetString());
        Assert.AreEqual("Anduin", root.GetProperty("author").GetProperty("name").GetString());
        Assert.AreEqual("Aiursoft", root.GetProperty("publisher").GetProperty("name").GetString());
    }

    [TestMethod]
    public void BuildWebSiteJsonLd_IncludesSearchActionTargetingBlogSearch()
    {
        var json = BlogStructuredDataBuilder.BuildWebSiteJsonLd(
            "https://news.aiursoft.com",
            "Aiursoft News",
            "Latest technical news.",
            "Aiursoft",
            "https://www.aiursoft.com",
            "https://news.aiursoft.com/apple-touch-icon.png");

        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        Assert.AreEqual("WebSite", root.GetProperty("@type").GetString());
        Assert.AreEqual(
            "https://news.aiursoft.com/search?q={search_term_string}",
            root.GetProperty("potentialAction").GetProperty("target").GetString());
    }

    [TestMethod]
    public void BuildBreadcrumbListJsonLd_NumbersPositionsSequentially()
    {
        var json = BlogStructuredDataBuilder.BuildBreadcrumbListJsonLd(
        [
            ("Aiursoft News", "https://news.aiursoft.com/"),
            ("AnduinOS", "https://news.aiursoft.com/tags/AnduinOS"),
            ("Blueprint", "https://news.aiursoft.com/post/2026/11/19/blueprint")
        ]);

        using var doc = JsonDocument.Parse(json);
        var list = doc.RootElement.GetProperty("itemListElement");
        Assert.AreEqual(3, list.GetArrayLength());
        Assert.AreEqual(1, list[0].GetProperty("position").GetInt32());
        Assert.AreEqual(3, list[2].GetProperty("position").GetInt32());
        Assert.AreEqual("Blueprint", list[2].GetProperty("name").GetString());
    }
}
