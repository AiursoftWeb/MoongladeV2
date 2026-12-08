using Aiursoft.MoongladeV2.Services;

namespace Aiursoft.MoongladeV2.Tests.UnitTests;

[TestClass]
public class SeoMetadataExtractorTests
{
    [TestMethod]
    public void BuildSocialMeta_PrefersHeroRasterImageOverBodyAndLogo()
    {
        var meta = SeoMetadataExtractor.BuildSocialMeta(
            type: "article",
            title: "Release Notes",
            description: "Summary",
            url: "https://news.aiursoft.com/post/2026/12/01/release",
            siteName: "Aiursoft News",
            heroImageUrl: "/images/hero.webp",
            renderedHtml: "<p><img src=\"/images/body.png\" /></p>",
            configuredLogoUrl: "/logo.svg",
            baseUrl: "https://news.aiursoft.com");

        Assert.AreEqual("https://news.aiursoft.com/images/hero.webp", meta.ImageUrl);
        Assert.AreEqual("summary_large_image", meta.TwitterCard);
    }

    [TestMethod]
    public void BuildSocialMeta_FallsBackToFirstRasterBodyImageWhenHeroMissingOrSvg()
    {
        var meta = SeoMetadataExtractor.BuildSocialMeta(
            type: "article",
            title: "Release Notes",
            description: "Summary",
            url: "https://news.aiursoft.com/post/2026/12/01/release",
            siteName: "Aiursoft News",
            heroImageUrl: "/images/hero.svg",
            renderedHtml: "<p><img src=\"/icon.svg\" /><img src=\"/images/screenshot.png\" /></p>",
            configuredLogoUrl: "/logo.svg",
            baseUrl: "https://news.aiursoft.com");

        Assert.AreEqual("https://news.aiursoft.com/images/screenshot.png", meta.ImageUrl);
        Assert.AreEqual("summary_large_image", meta.TwitterCard);
    }

    [TestMethod]
    public void BuildSocialMeta_FallsBackToAppleTouchIconWhenOnlySvgLogoExists()
    {
        var meta = SeoMetadataExtractor.BuildSocialMeta(
            type: "website",
            title: "Aiursoft News",
            description: "News",
            url: "https://news.aiursoft.com/",
            siteName: "Aiursoft News",
            heroImageUrl: null,
            renderedHtml: "<p>No images</p>",
            configuredLogoUrl: "/logo.svg",
            baseUrl: "https://news.aiursoft.com");

        Assert.AreEqual("https://news.aiursoft.com/apple-touch-icon.png", meta.ImageUrl);
        Assert.AreEqual("summary", meta.TwitterCard);
    }

    [TestMethod]
    public void FitToSeoLimit_PrefersCompleteSentenceBoundary()
    {
        var text = "AnduinOS 2.1.0 ships with Ubuntu 26.10, GNOME 51, and full Secure Boot support. " +
                   "This second sentence pushes the total length way past the one hundred and sixty character search engine limit for descriptions.";

        var fitted = SeoMetadataExtractor.FitToSeoLimit(text);
        Assert.AreEqual("AnduinOS 2.1.0 ships with Ubuntu 26.10, GNOME 51, and full Secure Boot support.", fitted);
    }

    [TestMethod]
    public void CountWordsFromHtml_HandlesMixedEnglishAndCjk()
    {
        var count = SeoMetadataExtractor.CountWordsFromHtml("<p>Hello world 你好世界</p>");
        Assert.AreEqual(6, count);
    }
}
