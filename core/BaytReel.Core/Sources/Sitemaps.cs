namespace BaytReel.Core.Sources;

/// <summary>Shared rules for walking sitemaps.</summary>
internal static class Sitemaps
{
    /// <summary>
    /// A URL inside a plain sitemap (urlset) that is itself a sitemap, such as a "dynamic-sitemap" entry that
    /// leads to the listing sitemaps. Some sites nest them this way instead of using a sitemap index.
    /// </summary>
    public static bool IsNestedSitemap(Uri url) =>
        url.AbsolutePath.Contains("sitemap", StringComparison.OrdinalIgnoreCase);

    /// <summary>At most <paramref name="count"/> items spread evenly over the list, first and last included.</summary>
    public static List<T> Spread<T>(IReadOnlyList<T> items, int count)
    {
        if (items.Count <= count)
        {
            return [.. items];
        }

        return Enumerable.Range(0, count)
            .Select(i => items[(int)((long)i * (items.Count - 1) / (count - 1))])
            .Distinct()
            .ToList();
    }
}
