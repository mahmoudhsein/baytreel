namespace BaytReel.Core.Tests.Infrastructure;

/// <summary>Unique valid Lebanese mobile numbers (+961 71 xxx xxx) so tests never share a user.</summary>
public static class TestPhones
{
    private static int _next = Random.Shared.Next(100_000, 400_000);

    public static string Next() => $"+96171{Interlocked.Increment(ref _next):D6}";
}
