using Booking.Api.Data;
using Booking.Api.Domain;
using Booking.Api.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Booking.Api.Features.Holds;

// Redis keys expire on their own; this job brings Postgres back in line by
// returning seats whose hold expired (and was never booked) to Available.
public sealed class HoldExpiryService : BackgroundService
{
    private readonly IServiceScopeFactory _scopes;
    private readonly IOptions<HoldOptions> _opt;
    private readonly TimeProvider _clock;
    private readonly ILogger<HoldExpiryService> _log;

    public HoldExpiryService(
        IServiceScopeFactory scopes,
        IOptions<HoldOptions> opt,
        TimeProvider clock,
        ILogger<HoldExpiryService> log)
    {
        _scopes = scopes;
        _opt = opt;
        _clock = clock;
        _log = log;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(_opt.Value.ExpirySweepSeconds));
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                await SweepAsync(stoppingToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _log.LogError(ex, "Hold expiry sweep failed");
            }
        }
    }

    public async Task<int> SweepAsync(CancellationToken ct)
    {
        await using var scope = _scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<BookingDbContext>();
        var now = _clock.GetUtcNow();

        var released = await db.Database.ExecuteSqlInterpolatedAsync($@"
            UPDATE seats s SET ""Status"" = {(int)SeatStatus.Available}
            WHERE s.""Status"" = {(int)SeatStatus.Held}
              AND NOT EXISTS (
                SELECT 1 FROM seat_holds h
                WHERE h.""SeatId"" = s.""Id"" AND h.""ExpiresAt"" > {now})", ct);

        await db.Database.ExecuteSqlInterpolatedAsync(
            $@"DELETE FROM seat_holds WHERE ""ExpiresAt"" <= {now}", ct);

        if (released > 0) _log.LogInformation("Released {Count} expired seat holds", released);
        return released;
    }
}
