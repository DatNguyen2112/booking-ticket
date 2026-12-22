using System.Buffers.Binary;
using System.Security.Cryptography;

namespace Booking.Api.Infrastructure;

// Guid.CreateVersion7() only exists from .NET 9. Same layout (RFC 9562): a 48-bit Unix
// timestamp in milliseconds first, then random bits, so new ids land at the end of the
// primary key index instead of on random pages.
public static class UuidV7
{
    public static Guid NewGuid() => NewGuid(DateTimeOffset.UtcNow);

    public static Guid NewGuid(DateTimeOffset timestamp)
    {
        Span<byte> b = stackalloc byte[16];
        RandomNumberGenerator.Fill(b);
        var ms = timestamp.ToUnixTimeMilliseconds();
        var timeHigh = (int)(ms >> 16);
        var timeLow = (short)ms;
        var versionAndRandom = (short)((BinaryPrimitives.ReadInt16BigEndian(b[6..]) & 0x0FFF) | 0x7000);
        var variant = (byte)((b[8] & 0x3F) | 0x80);
        return new Guid(timeHigh, timeLow, versionAndRandom, variant, b[9], b[10], b[11], b[12], b[13], b[14], b[15]);
    }
}
