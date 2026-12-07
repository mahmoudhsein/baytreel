using BaytReel.Core.Common;
using BaytReel.Core.Features.Admin;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace BaytReel.Core.Tests;

public class AdminAccessTests
{
    private static AdminAccess With(params string[] emails) => new(
        Options.Create(new AdminOptions { Emails = emails, PhoneNumbers = ["71 557 121"] }),
        Options.Create(new PhoneOptions()),
        NullLogger<AdminAccess>.Instance);

    [Theory]
    [InlineData("staff@baytreel.com")]
    [InlineData("Staff@BaytReel.com")]
    [InlineData(" staff@baytreel.com ")]
    public void ConfiguredEmail_AsTyped_MatchesTheSignInEmail(string configured) =>
        Assert.True(With(configured).IsAdmin("staff@baytreel.com"));

    [Fact]
    public void OtherEmails_InvalidEntries_AndAccountsWithoutEmail_AreNotAdmins()
    {
        var access = With("not an email", "", "+96170123456", "ops@baytreel.com");

        Assert.False(access.IsAdmin("staff@baytreel.com"));
        Assert.False(access.IsAdmin(null));
        Assert.True(access.IsAdmin("ops@baytreel.com"));
    }

    [Fact]
    public void OldAdminNumber_CountsOnlyForAnAccountWithoutAnEmail()
    {
        var access = With("ops@baytreel.com");

        Assert.True(access.IsAdmin(null, "+96171557121"));
        Assert.False(access.IsAdmin("someone@agency.com", "+96171557121"));
        Assert.True(access.IsAdmin("ops@baytreel.com", "+96170000000"));
        Assert.False(access.IsAdmin(null, "+96170000000"));
        Assert.False(access.IsAdmin("+96171557121"));
    }
}
