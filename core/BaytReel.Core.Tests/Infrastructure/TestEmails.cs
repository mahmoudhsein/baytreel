namespace BaytReel.Core.Tests.Infrastructure;

/// <summary>Unique sign-in emails so tests never share a user.</summary>
public static class TestEmails
{
    private static int _next = Random.Shared.Next(100_000, 400_000);

    public static string Next() => $"user{Interlocked.Increment(ref _next):D6}@example.com";
}
