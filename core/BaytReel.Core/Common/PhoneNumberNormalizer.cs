using PhoneNumbers;

namespace BaytReel.Core.Common;

public sealed class PhoneOptions
{
    public const string SectionName = "Phone";

    /// <summary>ISO region used when a number is entered without a country code (LB = Lebanon).</summary>
    public string DefaultRegion { get; set; } = "LB";
}

public static class PhoneNumberNormalizer
{
    private static readonly PhoneNumberUtil Util = PhoneNumberUtil.GetInstance();

    /// <summary>
    /// Parses a user-entered number (with or without country code, spaces, leading 0) and
    /// returns it in E.164 form, e.g. "03 123 456" in LB → "+9613123456".
    /// </summary>
    public static bool TryNormalize(string? input, string defaultRegion, out string e164)
    {
        e164 = "";
        if (string.IsNullOrWhiteSpace(input))
        {
            return false;
        }

        try
        {
            var number = Util.Parse(input, defaultRegion);
            if (!Util.IsValidNumber(number))
            {
                return false;
            }

            e164 = Util.Format(number, PhoneNumberFormat.E164);
            return true;
        }
        catch (NumberParseException)
        {
            return false;
        }
    }
}
