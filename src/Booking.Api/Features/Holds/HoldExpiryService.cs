using Booking.Api.Data;
using Booking.Api.Domain;
using Booking.Api.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Booking.Api.Features.Holds;

// Redis keys expire on their own; this job brings Postgres back in line by
// returning seats whose hold expired (and was never booked) to Available.
public sealed class HoldExpiryService(
    IServiceScopeFactory scopes, IOptions<HoldOptions> opt, TimeProvider clock,
    ILogger<HoldExpiryService> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(opt.Value.ExpirySweepSeconds), clock);
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                await SweepAsync(stoppingToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                log.LogError(ex, "Hold expiry sweep failed");
            }
        }
    }

    public async Task<int> SweepAsync(CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<BookingDbContext>();
        var now = clock.GetUtcNow();

        var released = await db.Seats
            .Where(s => s.Status == SeatStatus.Held
                        && !db.SeatHolds.Any(h => h.SeatId == s.Id && h.ExpiresAt > now))
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.Status, SeatStatus.Available), ct);

        await db.SeatHolds.Where(h => h.ExpiresAt <= now).ExecuteDeleteAsync(ct);

        if (released > 0) log.LogInformation("Released {Count} expired seat holds", released);
        return released;
    }
}
