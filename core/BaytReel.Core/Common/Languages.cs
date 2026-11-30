namespace BaytReel.Core.Common;

public static class Languages
{
    public const string English = "en";
    public const string Arabic = "ar";
    public const string French = "fr";

    public static readonly IReadOnlySet<string> Supported = new HashSet<string> { English, Arabic, French };

    public static string OrDefault(string? language) =>
        language is not null && Supported.Contains(language) ? language : English;
}
