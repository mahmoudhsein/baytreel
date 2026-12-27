using System.Text.RegularExpressions;

namespace BaytReel.Assistant.Leads;

public enum ReplyLocale { English, Arabic, Arabizi }

/// <summary>One conversation locale, including a separate Latin-script Lebanese mode.</summary>
public static class ReplyLanguage
{
    private static readonly Regex Arabizi = new(@"\b(?:bde|bdi|baddi|badde|bade|biddi|shu|shou|sho|kifak|kifik|keefak|kefak|kefik|kifek|marhaba|shukran|shokran|tayeb|mneeh|akid|tekram|aymtn|aymta|gayra|ghayra|mezaneye|nom|be3|fo2|ahla|khabberne|badak|baddak|hayde|mafi|ma3ak|manta2a|ade|adde|yalla|fene|fini|fiyye|fek|fik|shuf|shouf|tshuf|tshouf|mish|mesh|msh|mfta7a|mftu7a|mazbout|ziyar[aeh]|ghoraf|ghorfe|ghorfet|se3er|se3ra|she2a|sha2a|she22a|ajar|ejar|ba7es|ba3atle|ba3atlak|ba3d|3ande|3andak|3ndk|3afwan|tmm)\b|\b(?=[a-z0-9]*[a-z][a-z0-9]*[a-z])[a-z]*[23789][a-z]+(?:[23789][a-z]+)*\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex Neutral = new(@"^\s*(?:[\d.,$€]+\s*[kKmM]?|open|ok(?:ay)?(?: thanks)?|yes|no|merci|thanks|thank you|(?:ref\s+)?[a-z]{1,5}-?\d{3,}|[!?؟.]+)\s*[.!?؟]*\s*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    // A full English clause is stronger evidence than an ambiguous model language label. Also catch a full English
    // sentence appended to an otherwise Arabic/Arabizi reply; borrowed words such as budget and property names are fine.
    private static readonly Regex EnglishClause = new(@"(?:^|[.!?؟\r\n])\s*(?:(?:actually|well|okay|ok|sure|yes|no),\s*)?(?:i\s+(?:want|need|would|am|have|can|prefer|don't|do not)|i['’](?:m|d|ll|ve)\b|my\s+(?:budget|maximum)|(?:can|could|would|will)\s+(?:i|you|we)\b|please\s+(?:send|show|tell|give|find|check|reply|help)|(?:what|where|how)\s+(?:is|are|can|many|much|do|about)\b|here(?:['’]s|\s+(?:is|are))\b|there\s+(?:is|are)\b|we\s+(?:have|found|can|will)\b|the\s+team\s+(?:will|can|has)\b|you\s+(?:can|could|will)\b)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex OtherOptions = new(@"^(?:bs\s+we[7h]de\s+3nd[ak]|bas\s+wa[7h]de\s+3andak|m\s+fe\s+(?:gayra|ghayra)\s+azde\s+b\s+hek\s+se3er|only\s+one(?:\s+listing)?|just\s+one|بس\s+وحدة\s+عندك|ما\s+في\s+غيرها)\s*[?؟.!]*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    public static ReplyLocale From(string? language) => language switch
    {
        "arabic" => ReplyLocale.Arabic,
        "arabizi" => ReplyLocale.Arabizi,
        _ => ReplyLocale.English,
    };

    public static string Code(this ReplyLocale locale) => locale switch
    {
        ReplyLocale.Arabic => "arabic",
        ReplyLocale.Arabizi => "arabizi",
        _ => "english",
    };

    public static string Pick(this ReplyLocale locale, string english, string arabic, string arabizi) => locale switch
    {
        ReplyLocale.Arabic => arabic,
        ReplyLocale.Arabizi => arabizi,
        _ => english,
    };

    public static ReplyLocale Resolve(string? detected, string text, string? previous)
    {
        if (previous is not null && IsNeutral(text)) return From(previous);
        if (AutoReplies.IsArabic(text)) return ReplyLocale.Arabic;
        if (HasArabic(text) && !EnglishClause.IsMatch(text)) return ReplyLocale.Arabic;
        if (Arabizi.IsMatch(text)) return ReplyLocale.Arabizi;
        if (EnglishClause.IsMatch(text)) return ReplyLocale.English;
        if (detected is "arabizi" or "arabic") return ReplyLocale.Arabizi;
        return detected == "english" ? ReplyLocale.English : From(previous);
    }

    public static bool Matches(ReplyLocale locale, string text) => locale switch
    {
        ReplyLocale.Arabic => AutoReplies.IsArabic(text) && !EnglishClause.IsMatch(text),
        ReplyLocale.Arabizi => !HasArabic(text) && Arabizi.IsMatch(text) && !EnglishClause.IsMatch(text),
        _ => !HasArabic(text) && !Arabizi.IsMatch(text),
    };

    public static bool IsNeutral(string text) => Neutral.IsMatch(text) || !text.Any(char.IsLetter);
    public static bool HasArabic(string text) => text.Any(c => char.IsLetter(c) && c is >= '\u0600' and <= '\u06ff');
    public static bool RequestsOtherOptions(string text) => OtherOptions.IsMatch(text.Trim());
    public static string Isolate(string value) => "\u2068" + value + "\u2069";
}
