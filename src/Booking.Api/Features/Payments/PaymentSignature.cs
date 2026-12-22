using System.Security.Cryptography;
using System.Text;

namespace Booking.Api.Features.Payments;

public sealed class PaymentOptions
{
    public const string Section = "Payments";
    public string WebhookSecret { get; set; } = "";
}

// The provider signs the raw body with a shared secret: X-Signature: hex(HMAC-SHA256(secret, body)).
public static class PaymentSignature
{
    public static string Compute(string secret, ReadOnlySpan<byte> body) =>
        ToHexLower(HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), body));

    public static bool IsValid(string secret, ReadOnlySpan<byte> body, string? signature)
    {
        if (string.IsNullOrEmpty(signature)) return false;
        var expected = Encoding.ASCII.GetBytes(Compute(secret, body));
        var actual = Encoding.ASCII.GetBytes(signature.Trim().ToLowerInvariant());
        return CryptographicOperations.FixedTimeEquals(expected, actual);
    }

    public static string BodyHash(ReadOnlySpan<byte> body) => ToHexLower(SHA256.HashData(body));

    private static string ToHexLower(byte[] hash) => Convert.ToHexString(hash).ToLowerInvariant();
}
