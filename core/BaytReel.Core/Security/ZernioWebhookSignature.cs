using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Http;

namespace BaytReel.Core.Security;

/// <summary>
/// Zernio's webhook signatures, shared by every product that receives its webhooks: the v1 one (<c>X-Zernio-Signature</c>: hex HMAC-SHA256
/// of the body) or the v2 one (Standard Webhooks, <c>webhook-signature</c>: <c>v1,</c> and the base64 HMAC-SHA256 of
/// <c>{webhook-id}.{webhook-timestamp}.{body}</c>), compared in constant time.
/// </summary>
public static class ZernioWebhookSignature
{
    public static bool IsValid(IHeaderDictionary headers, byte[] body, string secret)
    {
        var key = Encoding.UTF8.GetBytes(secret);
        var v1 = headers["X-Zernio-Signature"].ToString();
        if (!string.IsNullOrEmpty(v1))
        {
            try
            {
                return CryptographicOperations.FixedTimeEquals(Convert.FromHexString(v1.Trim()), HMACSHA256.HashData(key, body));
            }
            catch (FormatException)
            {
                return false;
            }
        }

        var v2 = headers["webhook-signature"].ToString();
        var id = headers["webhook-id"].ToString();
        var timestamp = headers["webhook-timestamp"].ToString();
        if (string.IsNullOrEmpty(v2) || id.Length == 0 || timestamp.Length == 0)
        {
            return false;
        }

        var signed = Encoding.UTF8.GetBytes($"{id}.{timestamp}.").Concat(body).ToArray();
        // Standard Webhooks: a secret given as "whsec_<base64>" keys the HMAC with the decoded bytes; any other secret is used as text.
        var keys = new List<byte[]> { key };
        if (secret.StartsWith("whsec_", StringComparison.Ordinal))
        {
            try
            {
                keys.Insert(0, Convert.FromBase64String(secret["whsec_".Length..]));
            }
            catch (FormatException)
            {
                // Not base64 after all: the secret is used as text.
            }
        }

        foreach (var candidate in keys)
        {
            var expected = HMACSHA256.HashData(candidate, signed);
            foreach (var part in v2.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                if (!part.StartsWith("v1,", StringComparison.Ordinal))
                {
                    continue;
                }

                try
                {
                    if (CryptographicOperations.FixedTimeEquals(Convert.FromBase64String(part[3..]), expected))
                    {
                        return true;
                    }
                }
                catch (FormatException)
                {
                    // A malformed entry never matches; the next one may.
                }
            }
        }

        return false;
    }
}
