using BaytReel.Core.Common;
using BaytReel.Core.Features.Admin;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace BaytReel.Core.Tests;

public class AdminAccessTests
{
    private static AdminAccess With(params string[] numbers) => new(
        Options.Create(new AdminOptions { PhoneNumbers = numbers }),
        Options.Create(new PhoneOptions()),
        NullLogger<AdminAccess>.Instance);

    [Theory]
    [InlineData("+96171557121")]
    [InlineData("71557121")]
    [InlineData("71 557 121")]
    [InlineData("0096171557121")]
    [InlineData(" +961 71 557 121 ")]
    [InlineData("96171557121")]
    public void ConfiguredNumber_InAnyCommonFormat_MatchesTheSignInNumber(string configured) =>
        Assert.True(With(configured).IsAdmin("+96171557121"));

    [Fact]
    public void EveryConfiguredIndex_IsRead()
    {
        var access = With("+96181056225", "96171557121");

        Assert.True(access.IsAdmin("+96181056225"));
        Assert.True(access.IsAdmin("+96171557121"));
    }

    [Fact]
    public void OtherNumbers_AndInvalidEntries_AreNotAdmins()
    {
        var access = With("not a number", "", "+96170123456");

        Assert.False(access.IsAdmin("+96171557121"));
        Assert.True(access.IsAdmin("+96170123456"));
    }
}
