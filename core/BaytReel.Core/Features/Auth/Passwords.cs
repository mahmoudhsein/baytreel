using System.ComponentModel.DataAnnotations;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Options;

namespace BaytReel.Core.Features.Auth;

public sealed class PasswordOptions
{
    public const string SectionName = "Auth:Password";

    /// <summary>PBKDF2-SHA256 iterations for new hashes (OWASP 2023: 600,000). Older hashes are upgraded at sign-in.</summary>
    [Range(1_000, 10_000_000)]
    public int Iterations { get; set; } = 600_000;

    [Range(8, 64)]
    public int MinLength { get; set; } = 10;

    /// <summary>Wrong passwords in a row before the account is locked for <see cref="Lockout"/>.</summary>
    [Range(1, 100)]
    public int MaxFailedAttempts { get; set; } = 5;

    public TimeSpan Lockout { get; set; } = TimeSpan.FromMinutes(15);
}

/// <summary>
/// Password hashing: PBKDF2-SHA256 with a random 16-byte salt, stored as
/// <c>pbkdf2-sha256$iterations$salt$hash</c> (base64), compared in constant time.
/// </summary>
public sealed class PasswordHasher(IOptions<PasswordOptions> options)
{
    public const int MaxLength = 128;
    private const string Scheme = "pbkdf2-sha256";
    private const int SaltBytes = 16;
    private const int HashBytes = 32;

    /// <summary>A hash of a password nobody has, checked when the account doesn't exist so that the answer takes as long.</summary>
    private readonly Lazy<string> _dummy = new(() => Hash(Guid.NewGuid().ToString(), options.Value.Iterations));

    public PasswordOptions Options => options.Value;

    public string Hash(string password) => Hash(password, options.Value.Iterations);

    private static string Hash(string password, int iterations)
    {
        var salt = RandomNumberGenerator.GetBytes(SaltBytes);
        var hash = Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(password), salt, iterations, HashAlgorithmName.SHA256, HashBytes);
        return string.Join('$', Scheme, iterations.ToString(CultureInfo.InvariantCulture), Convert.ToBase64String(salt), Convert.ToBase64String(hash));
    }

    /// <param name="stored">The stored hash, or null when there is no account (a dummy hash is checked instead).</param>
    /// <param name="needsRehash">True when the password is right but was hashed with fewer iterations than today's.</param>
    public bool Verify(string? stored, string password, out bool needsRehash)
    {
        needsRehash = false;
        var parts = (stored ?? _dummy.Value).Split('$');
        if (parts.Length != 4 || parts[0] != Scheme || !int.TryParse(parts[1], CultureInfo.InvariantCulture, out var iterations))
        {
            return false;
        }

        var salt = Convert.FromBase64String(parts[2]);
        var expected = Convert.FromBase64String(parts[3]);
        var actual = Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(password), salt, iterations, HashAlgorithmName.SHA256, expected.Length);
        var ok = CryptographicOperations.FixedTimeEquals(actual, expected) && stored is not null;
        needsRehash = ok && iterations < options.Value.Iterations;
        return ok;
    }

    /// <summary>Null when the password is acceptable, otherwise a validation code.</summary>
    public string? Problem(string? password) =>
        string.IsNullOrEmpty(password) ? Common.ValidationCodes.Required
        : password.Length < options.Value.MinLength ? Common.ValidationCodes.TooShort
        : password.Length > MaxLength ? Common.ValidationCodes.TooLong
        : null;

    /// <summary>A temporary password a platform admin gives someone who forgot theirs: 12 easy-to-read characters.</summary>
    public static string Temporary() => AgencyCodes.Random(12);
}

/// <summary>
/// Agency codes people type to join their agency when they create their account (architecture §4.2), like
/// <c>CEDA-7K4Q9M</c>: four letters from the agency's link name, then six random characters without look-alikes.
/// </summary>
public static class AgencyCodes
{
    public const int MaxLength = 11;
    private const string Alphabet = "23456789ABCDEFGHJKMNPQRSTUVWXYZ";

    public static string New(string slug)
    {
        var letters = new string(slug.ToUpperInvariant().Where(char.IsAsciiLetterUpper).Take(4).ToArray()).PadRight(4, 'X');
        return $"{letters}-{Random(6)}";
    }

    /// <summary>What people type, made comparable: upper case, without spaces.</summary>
    public static string Normalize(string? code) =>
        new((code ?? "").Trim().ToUpperInvariant().Where(c => !char.IsWhiteSpace(c)).ToArray());

    internal static string Random(int length) =>
        string.Create(length, 0, (span, _) =>
        {
            for (var i = 0; i < span.Length; i++)
            {
                span[i] = Alphabet[RandomNumberGenerator.GetInt32(Alphabet.Length)];
            }
        });
}
