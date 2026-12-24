namespace Aiursoft.MoongladeV2.Services;

public static class BlogTagParser
{
    private static readonly char[] Separators = [',', ';', '|', '，', '、'];

    public static IReadOnlyList<string> ParseTags(string? rawTags)
    {
        if (string.IsNullOrWhiteSpace(rawTags))
        {
            return [];
        }

        return rawTags
            .Split(Separators, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(tag => !string.IsNullOrWhiteSpace(tag))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    // ASP.NET Core leaves encoded slashes in route values, e.g. CI%2FCD.
    public static string FromRoute(string tag) => tag.Replace("%2F", "/", StringComparison.OrdinalIgnoreCase);

    public static bool ContainsTag(string? rawTags, string expectedTag)
    {
        if (string.IsNullOrWhiteSpace(expectedTag))
        {
            return false;
        }

        return ParseTags(rawTags)
            .Any(tag => string.Equals(tag, expectedTag.Trim(), StringComparison.OrdinalIgnoreCase));
    }
}
