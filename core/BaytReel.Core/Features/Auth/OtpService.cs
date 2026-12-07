using System.Security.Cryptography;
using System.Text;
using BaytReel.Core.Data;
using BaytReel.Core.Features.Demo;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace BaytReel.Core.Features.Auth;

public enum OtpRequestOutcome
{
    Sent,
    /// <summary>The resend cooldown has not passed yet.</summary>
    TooSoon,
    /// <summary>The address used up its sends for the current window.</summary>
    TooMany,
}

public sealed record OtpRequestResult(OtpRequestOutcome Outcome, TimeSpan RetryAfter);

public enum OtpVerifyOutcome
{
    Verified,
    Invalid,
    Expired,
    TooManyAttempts,
}

/// <summary>One-time sign-in codes (ported from homereel). Uses the platform role: codes belong to no agency.</summary>
public sealed class OtpService(IPlatformDb platformDb, IOtpSender sender, IOptions<OtpOptions> options, TimeProvider time, DemoAccount demo)
{
    private const int CodeLength = 6;
    private readonly OtpOptions _options = options.Value;

    /// <param name="deliver">False for an address that has no account: the code is generated and counted the same
    /// way (so answers and limits don't reveal which addresses have accounts) but never sent.</param>
    public async Task<OtpRequestResult> RequestAsync(string email, string language, bool deliver, CancellationToken cancellationToken)
    {
        if (demo.IsDemo(email))
        {
            // The demo address has a fixed code: nothing is sent, and reviewers can sign in again at any time.
            return new(OtpRequestOutcome.Sent, _options.ResendCooldown);
        }

        await using var db = platformDb.Create();
        var now = time.GetUtcNow();
        var otp = await db.OtpCodes.FindAsync([email], cancellationToken);

        if (otp is null)
        {
            otp = new OtpCode { Email = email, SendWindowStartedAt = now };
            db.OtpCodes.Add(otp);
        }
        else
        {
            var cooldownEndsAt = otp.LastSentAt + _options.ResendCooldown;
            if (now < cooldownEndsAt)
            {
                return new(OtpRequestOutcome.TooSoon, cooldownEndsAt - now);
            }

            if (now >= otp.SendWindowStartedAt + _options.SendWindow)
            {
                otp.SendWindowStartedAt = now;
                otp.SendsInWindow = 0;
            }

            if (otp.SendsInWindow >= _options.MaxSendsPerWindow)
            {
                return new(OtpRequestOutcome.TooMany, otp.SendWindowStartedAt + _options.SendWindow - now);
            }
        }

        var code = GenerateCode();
        otp.CodeHash = Hash(email, code);
        otp.ExpiresAt = now + _options.CodeLifetime;
        otp.Attempts = 0;
        otp.LastSentAt = now;
        otp.SendsInWindow++;

        // Send first: if delivery fails, the address keeps its quota and can retry right away.
        if (deliver)
        {
            await sender.SendAsync(email, code, language, cancellationToken);
        }

        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException)
        {
            // A parallel request for the same address won; its code is the one that counts.
            return new(OtpRequestOutcome.TooSoon, _options.ResendCooldown);
        }

        return new(OtpRequestOutcome.Sent, _options.ResendCooldown);
    }

    public async Task<OtpVerifyOutcome> VerifyAsync(string email, string code, CancellationToken cancellationToken)
    {
        if (demo.IsDemo(email))
        {
            // Guessing is bounded by the per-IP sign-in limit (Otp:IpPermitLimit).
            return demo.Matches(email, code) ? OtpVerifyOutcome.Verified : OtpVerifyOutcome.Invalid;
        }

        await using var db = platformDb.Create();
        var now = time.GetUtcNow();
        var otp = await db.OtpCodes.FindAsync([email], cancellationToken);

        if (otp?.CodeHash is null)
        {
            return OtpVerifyOutcome.Invalid;
        }

        if (now >= otp.ExpiresAt)
        {
            return OtpVerifyOutcome.Expired;
        }

        if (otp.Attempts >= _options.MaxAttempts)
        {
            return OtpVerifyOutcome.TooManyAttempts;
        }

        otp.Attempts++;
        var matches = CryptographicOperations.FixedTimeEquals(
            Encoding.ASCII.GetBytes(Hash(email, code)),
            Encoding.ASCII.GetBytes(otp.CodeHash));

        if (matches)
        {
            otp.CodeHash = null; // single use
        }

        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            // Another attempt for this address was saved first; reject so attempts can't be raced.
            return OtpVerifyOutcome.Invalid;
        }

        if (matches)
        {
            return OtpVerifyOutcome.Verified;
        }

        return otp.Attempts >= _options.MaxAttempts ? OtpVerifyOutcome.TooManyAttempts : OtpVerifyOutcome.Invalid;
    }

    private static string GenerateCode() =>
        RandomNumberGenerator.GetInt32(0, (int)Math.Pow(10, CodeLength)).ToString($"D{CodeLength}");

    // Keyed hash: with only a million possible codes a plain hash could be brute-forced from a DB leak.
    private string Hash(string email, string code)
    {
        var mac = HMACSHA256.HashData(Encoding.UTF8.GetBytes(_options.HashKey), Encoding.UTF8.GetBytes($"{email}:{code}"));
        return Convert.ToBase64String(mac);
    }
}
