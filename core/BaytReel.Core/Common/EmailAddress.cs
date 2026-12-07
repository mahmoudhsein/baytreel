using System.Globalization;
using System.Net.Mail;
using System.Text;

namespace BaytReel.Core.Common;

/// <summary>Sign-in emails: one spelling per address, so the same person always finds the same account.</summary>
public static class EmailAddress
{
    /// <summary>RFC 5321 limit for a forward path.</summary>
    public const int MaxLength = 254;

    private static readonly IdnMapping Idn = new();

    /// <summary>
    /// Trims and lowercases a typed address and checks it is a plain <c>local@domain.tld</c> address
    /// (no display name, no comments, no IP-literal domains). Non-ASCII domains are stored in their
    /// ASCII (punycode) form; the local part is kept as typed, lowercased.
    /// </summary>
    public static bool TryNormalize(string? input, out string email)
    {
        email = "";
        var value = input?.Trim();
        if (string.IsNullOrEmpty(value) || value.Length > MaxLength || value.Any(c => char.IsWhiteSpace(c) || char.IsControl(c)))
        {
            return false;
        }

        var at = value.LastIndexOf('@');
        if (at <= 0 || at == value.Length - 1 || value.IndexOf('@') != at)
        {
            return false;
        }

        var local = value[..at];
        string domain;
        try
        {
            domain = Idn.GetAscii(value[(at + 1)..]).ToLowerInvariant();
        }
        catch (ArgumentException)
        {
            return false;
        }

        if (local.Length > 64 || local.StartsWith('.') || local.EndsWith('.') || local.Contains("..")
            || local.IndexOfAny(['"', '(', ')', '<', '>', ',', ';', ':', '\\', '[', ']']) >= 0)
        {
            return false;
        }

        var labels = domain.Split('.');
        if (labels.Length < 2 || labels.Any(l => l.Length is 0 or > 63 || l.StartsWith('-') || l.EndsWith('-') || !l.All(c => char.IsAsciiLetterOrDigit(c) || c == '-'))
            || labels[^1].All(char.IsAsciiDigit))
        {
            return false;
        }

        var candidate = $"{local.ToLowerInvariant().Normalize(NormalizationForm.FormC)}@{domain}";
        if (candidate.Length > MaxLength || !MailAddress.TryCreate(candidate, out var parsed) || parsed.Address != candidate)
        {
            return false;
        }

        email = candidate;
        return true;
    }
}
