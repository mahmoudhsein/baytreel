using System.Collections.Concurrent;
using BaytReel.Core.Features.Auth;

namespace BaytReel.Core.Tests.Infrastructure;

/// <summary>Records sent codes instead of delivering them; can simulate a delivery failure.</summary>
public sealed class CapturingOtpSender : IOtpSender
{
    private readonly ConcurrentDictionary<string, string> _lastCodes = new();

    public bool FailDelivery { get; set; }

    public string LastCodeFor(string phoneNumber) =>
        _lastCodes.TryGetValue(phoneNumber, out var code)
            ? code
            : throw new InvalidOperationException($"No code was sent to {phoneNumber}.");

    public Task SendAsync(string phoneNumber, string code, string language, CancellationToken cancellationToken)
    {
        if (FailDelivery)
        {
            throw new OtpDeliveryException("Simulated delivery failure.");
        }

        _lastCodes[phoneNumber] = code;
        return Task.CompletedTask;
    }
}
