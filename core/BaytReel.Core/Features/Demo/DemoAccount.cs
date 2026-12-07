using System.Security.Cryptography;
using System.Text;
using BaytReel.Core.Common;
using BaytReel.Core.Features.Admin;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Options;

namespace BaytReel.Core.Features.Demo;

/// <summary>
/// A demo account for people and AI reviewers who can't receive a sign-in email (staging only). It signs in
/// with a fixed code and belongs only to a demo agency filled with fictional listings (<see cref="DemoSeeder"/>);
/// it is never a platform admin. Off unless <c>Demo:Enabled</c> is set.
/// </summary>
public sealed class DemoOptions
{
    public const string SectionName = "Demo";

    public bool Enabled { get; set; }

    /// <summary>The demo sign-in email. Nothing is ever sent to it.</summary>
    public string Email { get; set; } = "";

    /// <summary>The fixed 6-digit sign-in code of the demo email.</summary>
    public string Code { get; set; } = "";

    /// <summary>How the seeder finds the demo agency; an agency with this slug that the demo user doesn't own is left alone.</summary>
    public string AgencySlug { get; set; } = "baytreel-demo";

    public string AgencyName { get; set; } = "Cedar Coast Realty (demo)";

    /// <summary>The site's public address, for the demo listings' placeholder photos (served at /demo-photos/).</summary>
    public string PublicUrl { get; set; } = "";

    /// <summary>Monthly AI budget of the demo agency's Fix product, in USD.</summary>
    public decimal AiBudgetUsd { get; set; } = 5;
}

/// <summary>Recognises the demo email and its code (constant time). Every check is false while the demo is off.</summary>
public sealed class DemoAccount
{
    private readonly string? _email;
    private readonly byte[] _code;

    public DemoAccount(IOptions<DemoOptions> options)
    {
        var demo = options.Value;
        if (demo.Enabled && EmailAddress.TryNormalize(demo.Email, out var email))
        {
            _email = email;
        }

        _code = Encoding.ASCII.GetBytes(demo.Code.Trim());
    }

    /// <summary>The normalized demo email while the demo is on.</summary>
    public string? Email => _email;

    public bool IsDemo(string email) => _email is not null && email == _email;

    public bool Matches(string email, string code) =>
        IsDemo(email) && CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(code), _code);

    /// <summary>Refuses a demo setup that would be unsafe or couldn't sign in; called when the API starts.</summary>
    public static void Validate(IConfiguration configuration)
    {
        var demo = configuration.GetSection(DemoOptions.SectionName).Get<DemoOptions>() ?? new DemoOptions();
        if (!demo.Enabled)
        {
            return;
        }

        if (!EmailAddress.TryNormalize(demo.Email, out var email))
        {
            throw new InvalidOperationException("Demo:Email must be a valid email address when Demo:Enabled is set.");
        }

        var code = demo.Code.Trim();
        if (code.Length != 6 || !code.All(char.IsAsciiDigit))
        {
            throw new InvalidOperationException("Demo:Code must be 6 digits when Demo:Enabled is set.");
        }

        var admins = configuration.GetSection(AdminOptions.SectionName).Get<AdminOptions>()?.Emails ?? [];
        if (admins.Any(a => EmailAddress.TryNormalize(a, out var admin) && admin == email))
        {
            throw new InvalidOperationException("The demo email must not be a platform admin (Admin:Emails).");
        }
    }
}
