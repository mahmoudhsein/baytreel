using BaytReel.Core.Common;

namespace BaytReel.Core.Tests;

public class PhoneNumberNormalizerTests
{
    [Theory]
    [InlineData("03 123 456", "+9613123456")]
    [InlineData("71 123 456", "+96171123456")]
    [InlineData("+961 71 123 456", "+96171123456")]
    [InlineData("00961 3 123456", "+9613123456")]
    [InlineData("+971 50 123 4567", "+971501234567")]
    public void TryNormalize_ReturnsE164(string input, string expected)
    {
        Assert.True(PhoneNumberNormalizer.TryNormalize(input, "LB", out var e164));
        Assert.Equal(expected, e164);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("123")]
    [InlineData("not a number")]
    [InlineData("+961 99 999 999")]
    public void TryNormalize_RejectsInvalidNumbers(string? input)
    {
        Assert.False(PhoneNumberNormalizer.TryNormalize(input, "LB", out _));
    }
}
