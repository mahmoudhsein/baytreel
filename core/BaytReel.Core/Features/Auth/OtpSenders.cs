using System.ComponentModel.DataAnnotations;
using System.Net;
using System.Net.Mail;
using System.Net.Mime;
using BaytReel.Core.Common;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace BaytReel.Core.Features.Auth;

public interface IOtpSender
{
    /// <param name="email">Normalized address (<see cref="EmailAddress"/>).</param>
    /// <param name="language">"en" or "ar": the language of the message.</param>
    Task SendAsync(string email, string code, string language, CancellationToken cancellationToken);
}

/// <summary>Thrown when a code could not be delivered; the endpoint answers 502.</summary>
public sealed class OtpDeliveryException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>Development only: writes the code to the log instead of sending it.</summary>
public sealed class LogOtpSender(ILogger<LogOtpSender> logger) : IOtpSender
{
    public Task SendAsync(string email, string code, string language, CancellationToken cancellationToken)
    {
        // Development only (refused in production): the code is the point of this sender.
        logger.LogWarning("DEV OTP for {Email}: {Code}", email, code);
        return Task.CompletedTask;
    }
}

/// <summary>Used while <c>Email:Host</c> is empty: refuses every send, so sign-in reports the problem instead of the API not starting.</summary>
public sealed class UnconfiguredOtpSender(ILogger<UnconfiguredOtpSender> logger) : IOtpSender
{
    public Task SendAsync(string email, string code, string language, CancellationToken cancellationToken)
    {
        logger.LogError("A sign-in code could not be sent: no mail server is configured (Email:Host)");
        throw new OtpDeliveryException("No mail server is configured.");
    }
}

/// <summary>The mail server that sends sign-in codes (any provider with SMTP submission).</summary>
public sealed class EmailOptions
{
    public const string SectionName = "Email";

    [Required]
    public string Host { get; set; } = "";

    /// <summary>587 (STARTTLS) by default. Implicit TLS on 465 is not supported by the client; use 587 or 2525.</summary>
    [Range(1, 65535)]
    public int Port { get; set; } = 587;

    /// <summary>Required to be on outside development: the code must never cross the network in clear text.</summary>
    public bool UseTls { get; set; } = true;

    public string UserName { get; set; } = "";

    public string Password { get; set; } = "";

    /// <summary>The sender address, on a domain verified with the provider (SPF and DKIM), e.g. no-reply@baytreel.com.</summary>
    [Required, EmailAddress]
    public string FromAddress { get; set; } = "";

    public string FromName { get; set; } = "BaytReel";

    public TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(15);
}

/// <summary>The sign-in email in English or Arabic. Plain text and a small HTML part; no links, no images, no tracking.</summary>
public static class OtpEmail
{
    public static (string Subject, string Text, string Html) Compose(string code, string language, TimeSpan lifetime)
    {
        var minutes = Math.Max(1, (int)Math.Round(lifetime.TotalMinutes));
        if (language == Languages.Arabic)
        {
            var subjectAr = $"رمز الدخول إلى BaytReel: {code}";
            var textAr = $"""
                رمز الدخول إلى BaytReel هو: {code}

                ينتهي خلال {minutes} دقائق. لا تشاركه مع أحد؛ فريق BaytReel لن يطلبه منك أبداً.
                إذا لم تطلب هذا الرمز، تجاهل هذه الرسالة.
                """;
            return (subjectAr, textAr, Html("ar", "rtl", "رمز الدخول إلى BaytReel", code,
                $"ينتهي خلال {minutes} دقائق. لا تشاركه مع أحد؛ فريق BaytReel لن يطلبه منك أبداً.",
                "إذا لم تطلب هذا الرمز، تجاهل هذه الرسالة."));
        }

        var subject = $"Your BaytReel sign-in code: {code}";
        var text = $"""
            Your BaytReel sign-in code is: {code}

            It expires in {minutes} minutes. Don't share it with anyone; the BaytReel team will never ask for it.
            If you didn't ask for this code, you can ignore this email.
            """;
        return (subject, text, Html("en", "ltr", "Your BaytReel sign-in code", code,
            $"It expires in {minutes} minutes. Don't share it with anyone; the BaytReel team will never ask for it.",
            "If you didn't ask for this code, you can ignore this email."));
    }

    // Every value here is ours (the code is six digits), so nothing needs escaping.
    private static string Html(string lang, string dir, string title, string code, string expiry, string ignore) => $"""
        <!DOCTYPE html>
        <html lang="{lang}" dir="{dir}">
        <body style="margin:0;padding:24px;background:#f6f1e9;font-family:Arial,Helvetica,sans-serif;color:#1f2a30">
          <div style="max-width:420px;margin:0 auto;background:#ffffff;border-radius:12px;padding:24px">
            <p style="margin:0 0 16px;font-size:18px;font-weight:bold;color:#0f5f6e">BaytReel</p>
            <p style="margin:0 0 12px;font-size:16px">{title}</p>
            <p dir="ltr" style="margin:0 0 16px;font-size:32px;font-weight:bold;letter-spacing:6px;text-align:center">{code}</p>
            <p style="margin:0 0 8px;font-size:14px">{expiry}</p>
            <p style="margin:0;font-size:13px;color:#6b7378">{ignore}</p>
          </div>
        </body>
        </html>
        """;
}

/// <summary>Emails the code through the configured SMTP server (BaytReel's own sending domain).</summary>
public sealed class SmtpOtpSender(IOptions<EmailOptions> options, IOptions<OtpOptions> otpOptions, ILogger<SmtpOtpSender> logger) : IOtpSender
{
    private readonly EmailOptions _options = options.Value;

    public async Task SendAsync(string email, string code, string language, CancellationToken cancellationToken)
    {
        var (subject, text, html) = OtpEmail.Compose(code, language, otpOptions.Value.CodeLifetime);
        using var message = new MailMessage
        {
            From = new MailAddress(_options.FromAddress, _options.FromName),
            Subject = subject,
            SubjectEncoding = System.Text.Encoding.UTF8,
            Body = text,
            BodyEncoding = System.Text.Encoding.UTF8,
            IsBodyHtml = false,
        };
        message.To.Add(new MailAddress(email));
        message.AlternateViews.Add(AlternateView.CreateAlternateViewFromString(html, System.Text.Encoding.UTF8, MediaTypeNames.Text.Html));
        // Mail clients shouldn't thread or auto-reply to codes.
        message.Headers.Add("Auto-Submitted", "auto-generated");

        using var client = new SmtpClient(_options.Host, _options.Port)
        {
            EnableSsl = _options.UseTls,
            DeliveryMethod = SmtpDeliveryMethod.Network,
            Timeout = (int)_options.Timeout.TotalMilliseconds,
        };
        if (!string.IsNullOrEmpty(_options.UserName))
        {
            client.Credentials = new NetworkCredential(_options.UserName, _options.Password);
        }

        try
        {
            await client.SendMailAsync(message, cancellationToken);
        }
        catch (Exception ex) when (ex is SmtpException or InvalidOperationException or IOException)
        {
            // Neither the address nor the code is logged.
            logger.LogError("Sign-in email could not be sent: {Error} ({Status})", ex.GetType().Name, (ex as SmtpException)?.StatusCode);
            throw new OtpDeliveryException("The sign-in email could not be sent.", ex);
        }
    }
}
