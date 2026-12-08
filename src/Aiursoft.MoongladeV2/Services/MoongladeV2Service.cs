using System.Text.RegularExpressions;
using Aiursoft.Scanner.Abstractions;
using Ganss.Xss;
using Markdig;

namespace Aiursoft.MoongladeV2.Services;

public partial class MoongladeV2Service(MarkdownPipeline pipeline, HtmlSanitizer sanitizer) : ITransientDependency
{
    [GeneratedRegex(@"<img\s+(?![^>]*\bloading\s*=)", RegexOptions.Compiled | RegexOptions.IgnoreCase)]
    private static partial Regex ImgWithoutLoadingRegex();

    [GeneratedRegex(@"<img\s+(?![^>]*\bdecoding\s*=)", RegexOptions.Compiled | RegexOptions.IgnoreCase)]
    private static partial Regex ImgWithoutDecodingRegex();

    public string ConvertMarkdownToHtml(string markdown)
    {
        // Use the pre-built, singleton instances. No more 'new' keywords!
        var html = Markdown.ToHtml(markdown, pipeline);
        var outputHtml = sanitizer.Sanitize(html);
        outputHtml = ImgWithoutLoadingRegex().Replace(outputHtml, "<img loading=\"lazy\" ");
        outputHtml = ImgWithoutDecodingRegex().Replace(outputHtml, "<img decoding=\"async\" ");
        return outputHtml;
    }
}
