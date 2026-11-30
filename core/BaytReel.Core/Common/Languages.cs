namespace BaytReel.Core.Common;

public static class Languages
{
    public const string English = "en";
    public const string Arabic = "ar";

    public static readonly IReadOnlySet<string> Supported = new HashSet<string> { English, Arabic };

    public static string OrDefault(string? language) =>
        language is not null && Supported.Contains(language) ? language : English;
}
