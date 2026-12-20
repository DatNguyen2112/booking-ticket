namespace Booking.Api.Infrastructure;

public sealed class HoldOptions
{
    public const string Section = "Holds";
    public int TtlSeconds { get; set; } = 600;
    public int ExpirySweepSeconds { get; set; } = 30;
    public TimeSpan Ttl => TimeSpan.FromSeconds(TtlSeconds);
}
