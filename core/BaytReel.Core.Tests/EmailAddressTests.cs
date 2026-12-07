using BaytReel.Core.Common;
using BaytReel.Core.Features.Auth;

namespace BaytReel.Core.Tests;

public class EmailAddressTests
{
    [Theory]
    [InlineData("rami@agency.com", "rami@agency.com")]
    [InlineData("  Rami.Haddad@Agency.COM ", "rami.haddad@agency.com")]
    [InlineData("sales+fix@agency.com.lb", "sales+fix@agency.com.lb")]
    [InlineData("info@عقارات.lb", "info@xn--mgbaj0a2b2c.lb")]
    public void Normalizes_TypedAddresses(string input, string expected)
    {
        Assert.True(EmailAddress.TryNormalize(input, out var email));
        Assert.Equal(expected, email);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("71557121")]
    [InlineData("+96171557121")]
    [InlineData("rami")]
    [InlineData("rami@")]
    [InlineData("@agency.com")]
    [InlineData("rami@agency")]
    [InlineData("rami@@agency.com")]
    [InlineData("rami haddad@agency.com")]
    [InlineData("Rami <rami@agency.com>")]
    [InlineData("rami@agency.com, other@agency.com")]
    [InlineData("rami..h@agency.com")]
    [InlineData(".rami@agency.com")]
    [InlineData("rami@-agency.com")]
    [InlineData("rami@agency..com")]
    [InlineData("rami@[10.0.0.1]")]
    [InlineData("rami@10.0.0.1")]
    [InlineData("rami@agency.com\r\nBcc: x@y.com")]
    public void Refuses_AnythingButAPlainAddress(string? input) =>
        Assert.False(EmailAddress.TryNormalize(input, out _));

    [Fact]
    public void Refuses_TooLongAddresses() =>
        Assert.False(EmailAddress.TryNormalize(new string('a', 65) + "@agency.com", out _));

    [Theory]
    [InlineData("en", "Your BaytReel sign-in code: 482915", "expires in 5 minutes")]
    [InlineData("ar", "رمز الدخول إلى BaytReel: 482915", "ينتهي خلال 5 دقائق")]
    public void SignInEmail_CarriesTheCode_InTheReadersLanguage(string language, string subject, string expiry)
    {
        var (actualSubject, text, html) = OtpEmail.Compose("482915", language, TimeSpan.FromMinutes(5));

        Assert.Equal(subject, actualSubject);
        Assert.Contains("482915", text);
        Assert.Contains(expiry, text);
        Assert.Contains("482915", html);
        Assert.Contains(language == "ar" ? "dir=\"rtl\"" : "dir=\"ltr\"", html);
    }
}
