using System.Security.Cryptography;
using System.Text;
using BaytReel.Core.Common;
using BaytReel.Core.Features.Admin;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Options;

namespace BaytReel.Core.Features.Demo;

/// <summary>
/// A demo account for people and AI reviewers who can't receive a WhatsApp code (staging only). It signs in
/// with a fixed code and belongs only to a demo agency filled with fictional listings (<see cref="DemoSeeder"/>);
/// it is never a platform admin. Off unless <c>Demo:Enabled</c> is set.
/// </summary>
public sealed class DemoOptions
{
    public const string SectionName = "Demo";

    public bool Enabled { get; set; }

    /// <summary>The demo sign-in number. Nothing is ever sent to it.</summary>
    public string PhoneNumber { get; set; } = "";

    /// <summary>The fixed 6-digit sign-in code of the demo number.</summary>
    public string Code { get; set; } = "";

    /// <summary>How the seeder finds the demo agency; an agency with this slug that the demo user doesn't own is left alone.</summary>
    public string AgencySlug { get; set; } = "baytreel-demo";

    public string AgencyName { get; set; } = "Cedar Coast Realty (demo)";

    /// <summary>The site's public address, for the demo listings' placeholder photos (served at /demo-photos/).</summary>
    public string PublicUrl { get; set; } = "";

    /// <summary>Monthly AI budget of the demo agency's Fix product, in USD.</summary>
    public decimal AiBudgetUsd { get; set; } = 5;
}

/// <summary>Recognises the demo number and its code (constant time). Every check is false while the demo is off.</summary>
public sealed class DemoAccount
{
    private readonly string? _phoneNumber;
    private readonly byte[] _code;

    public DemoAccount(IOptions<DemoOptions> options, IOptions<PhoneOptions> phoneOptions)
    {
        var demo = options.Value;
        if (demo.Enabled && PhoneNumberNormalizer.TryNormalize(demo.PhoneNumber, phoneOptions.Value.DefaultRegion, out var e164))
        {
            _phoneNumber = e164;
        }

        _code = Encoding.ASCII.GetBytes(demo.Code.Trim());
    }

    public bool IsDemo(string phoneNumber) => _phoneNumber is not null && phoneNumber == _phoneNumber;

    public bool Matches(string phoneNumber, string code) =>
        IsDemo(phoneNumber) && CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(code), _code);

    /// <summary>Refuses a demo setup that would be unsafe or couldn't sign in; called when the API starts.</summary>
    public static void Validate(IConfiguration configuration)
    {
        var demo = configuration.GetSection(DemoOptions.SectionName).Get<DemoOptions>() ?? new DemoOptions();
        if (!demo.Enabled)
        {
            return;
        }

        var region = configuration[$"{PhoneOptions.SectionName}:{nameof(PhoneOptions.DefaultRegion)}"] ?? new PhoneOptions().DefaultRegion;
        if (!PhoneNumberNormalizer.TryNormalize(demo.PhoneNumber, region, out var phone))
        {
            throw new InvalidOperationException("Demo:PhoneNumber must be a valid phone number when Demo:Enabled is set.");
        }

        var code = demo.Code.Trim();
        if (code.Length != 6 || !code.All(char.IsAsciiDigit))
        {
            throw new InvalidOperationException("Demo:Code must be 6 digits when Demo:Enabled is set.");
        }

        var admins = configuration.GetSection(AdminOptions.SectionName).Get<AdminOptions>()?.PhoneNumbers ?? [];
        if (admins.Any(a => PhoneNumberNormalizer.TryNormalize(a, region, out var admin) && admin == phone))
        {
            throw new InvalidOperationException("The demo number must not be a platform admin (Admin:PhoneNumbers).");
        }
    }
}
