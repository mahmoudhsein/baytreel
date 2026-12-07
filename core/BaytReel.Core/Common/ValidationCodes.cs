namespace BaytReel.Core.Common;

/// <summary>
/// Machine-readable validation messages. The API returns these codes in problem details
/// "errors"; the web app maps them to Arabic and English text.
/// </summary>
public static class ValidationCodes
{
    public const string Required = "required";
    public const string TooShort = "too_short";
    public const string TooLong = "too_long";
    public const string TooMany = "too_many";
    public const string TooLarge = "too_large";
    public const string InvalidPhone = "invalid_phone";
    public const string InvalidEmail = "invalid_email";
    public const string InvalidCode = "invalid_code";
    public const string Unsupported = "unsupported";
    public const string OutOfRange = "out_of_range";
    /// <summary>A value was given where none is allowed.</summary>
    public const string NotAllowed = "not_allowed";
    public const string InvalidUrl = "invalid_url";
}
