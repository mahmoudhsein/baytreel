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
    /// <summary>The phone used up its sends for the current window.</summary>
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

    public async Task<OtpRequestResult> RequestAsync(string phoneNumber, string language, CancellationToken cancellationToken)
    {
        if (demo.IsDemo(phoneNumber))
        {
            // The demo number has a fixed code: nothing is sent, and reviewers can sign in again at any time.
            return new(OtpRequestOutcome.Sent, _options.ResendCooldown);
        }

        await using var db = platformDb.Create();
        var now = time.GetUtcNow();
        var otp = await db.OtpCodes.FindAsync([phoneNumber], cancellationToken);

        if (otp is null)
        {
            otp = new OtpCode { PhoneNumber = phoneNumber, SendWindowStartedAt = now };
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
        otp.CodeHash = Hash(phoneNumber, code);
        otp.ExpiresAt = now + _options.CodeLifetime;
        otp.Attempts = 0;
        otp.LastSentAt = now;
        otp.SendsInWindow++;

        // Send first: if delivery fails, the phone keeps its quota and can retry right away.
        await sender.SendAsync(phoneNumber, code, language, cancellationToken);

        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException)
        {
            // A parallel request for the same phone won; its code is the one that counts.
            return new(OtpRequestOutcome.TooSoon, _options.ResendCooldown);
        }

        return new(OtpRequestOutcome.Sent, _options.ResendCooldown);
    }

    public async Task<OtpVerifyOutcome> VerifyAsync(string phoneNumber, string code, CancellationToken cancellationToken)
    {
        if (demo.IsDemo(phoneNumber))
        {
            // Guessing is bounded by the per-IP sign-in limit (Otp:IpPermitLimit).
            return demo.Matches(phoneNumber, code) ? OtpVerifyOutcome.Verified : OtpVerifyOutcome.Invalid;
        }

        await using var db = platformDb.Create();
        var now = time.GetUtcNow();
        var otp = await db.OtpCodes.FindAsync([phoneNumber], cancellationToken);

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
            Encoding.ASCII.GetBytes(Hash(phoneNumber, code)),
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
            // Another attempt for this phone was saved first; reject so attempts can't be raced.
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
    private string Hash(string phoneNumber, string code)
    {
        var mac = HMACSHA256.HashData(Encoding.UTF8.GetBytes(_options.HashKey), Encoding.UTF8.GetBytes($"{phoneNumber}:{code}"));
        return Convert.ToBase64String(mac);
    }
}
