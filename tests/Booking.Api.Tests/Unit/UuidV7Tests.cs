using Booking.Api.Infrastructure;

namespace Booking.Api.Tests.Unit;

public sealed class UuidV7Tests
{
    [Fact]
    public void Has_version_variant_and_timestamp_of_a_uuid_v7()
    {
        // Timestamp from the RFC 9562 example: 0x017F22E279B0 milliseconds.
        var id = UuidV7.NewGuid(DateTimeOffset.FromUnixTimeMilliseconds(0x017F22E279B0)).ToString();

        Assert.StartsWith("017f22e2-79b0-7", id);
        Assert.Contains(id[19], "89ab");
    }
}
