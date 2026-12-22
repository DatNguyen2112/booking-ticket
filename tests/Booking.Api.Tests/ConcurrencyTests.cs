using System.Net;
using System.Net.Http.Json;
using Booking.Api.Data;
using Booking.Api.Domain;
using Microsoft.EntityFrameworkCore;

namespace Booking.Api.Tests;

[Collection(ApiCollection.Name)]
public sealed class ConcurrencyTests : IAsyncLifetime
{
    private const int Concurrency = 100;
    private readonly ApiFixture _api;
    private readonly HttpClient _http;

    public ConcurrencyTests(ApiFixture api)
    {
        _api = api;
        _http = _api.CreateClient();
    }

    public async Task InitializeAsync() =>
        (await _http.PostAsync("/api/v1/admin/reset", null)).EnsureSuccessStatusCode();

    public Task DisposeAsync() => Task.CompletedTask;

    [Theory]
    [InlineData("optimistic")]
    [InlineData("pessimistic")]
    public async Task Concurrent_bookings_for_one_seat_produce_exactly_one_booking(string strategy)
    {
        var seatId = SeedData.SeatId(0, 1);

        var statuses = await Burst(i =>
            _http.PostAsJsonAsync($"/api/v1/{strategy}/seats/{seatId}/book", new { userId = $"user-{i}" }));

        Assert.Equal(1, statuses.Count(s => s == HttpStatusCode.Created));
        Assert.Equal(Concurrency - 1, statuses.Count(s => s == HttpStatusCode.Conflict));

        await using var db = _api.NewDb();
        Assert.Equal(1, await db.Bookings.CountAsync(b => b.SeatId == seatId));
        Assert.Equal(SeatStatus.Booked, (await db.Seats.SingleAsync(s => s.Id == seatId)).Status);
    }

    [Fact]
    public async Task Naive_endpoint_races_but_unique_index_prevents_double_booking()
    {
        var seatId = SeedData.SeatId(0, 2);

        var statuses = await Burst(i =>
            _http.PostAsJsonAsync($"/api/v1/naive/seats/{seatId}/book", new { userId = $"user-{i}" }));

        // The race may or may not hit on a given run; the database guarantees the outcome either way.
        Assert.Equal(1, statuses.Count(s => s == HttpStatusCode.Created));
        await using var db = _api.NewDb();
        Assert.Equal(1, await db.Bookings.CountAsync(b => b.SeatId == seatId && b.Status != BookingStatus.Cancelled));
    }

    [Fact]
    public async Task Concurrent_holds_for_one_seat_have_exactly_one_winner()
    {
        var seatId = SeedData.SeatId(1, 1);

        var statuses = await Burst(i =>
            _http.PostAsJsonAsync($"/api/v1/seats/{seatId}/hold", new { userId = $"user-{i}" }));

        Assert.Equal(1, statuses.Count(s => s == HttpStatusCode.OK));
        Assert.Equal(Concurrency - 1, statuses.Count(s => s == HttpStatusCode.Conflict));
    }

    [Fact]
    public async Task Held_seat_can_only_be_booked_by_the_holder()
    {
        var seatId = SeedData.SeatId(1, 2);
        (await _http.PostAsJsonAsync($"/api/v1/seats/{seatId}/hold", new { userId = "alice" })).EnsureSuccessStatusCode();

        var bob = await _http.PostAsJsonAsync($"/api/v1/optimistic/seats/{seatId}/book", new { userId = "bob" });
        var alice = await _http.PostAsJsonAsync($"/api/v1/optimistic/seats/{seatId}/book", new { userId = "alice" });

        Assert.Equal(HttpStatusCode.Conflict, bob.StatusCode);
        Assert.Equal(HttpStatusCode.Created, alice.StatusCode);
    }

    [Fact]
    public async Task Expired_hold_releases_the_seat()
    {
        var seatId = SeedData.SeatId(1, 3);
        (await _http.PostAsJsonAsync($"/api/v1/seats/{seatId}/hold", new { userId = "alice" })).EnsureSuccessStatusCode();

        await Task.Delay(TimeSpan.FromSeconds(2.5)); // TTL is 2s in tests
        (await _http.PostAsync("/api/v1/admin/expire-holds", null)).EnsureSuccessStatusCode();

        await using var db = _api.NewDb();
        Assert.Equal(SeatStatus.Available, (await db.Seats.SingleAsync(s => s.Id == seatId)).Status);

        var bob = await _http.PostAsJsonAsync($"/api/v1/seats/{seatId}/hold", new { userId = "bob" });
        Assert.Equal(HttpStatusCode.OK, bob.StatusCode);
    }

    private static async Task<HttpStatusCode[]> Burst(Func<int, Task<HttpResponseMessage>> send)
    {
        using var start = new SemaphoreSlim(0);
        var tasks = Enumerable.Range(0, Concurrency).Select(async i =>
        {
            await start.WaitAsync();
            using var res = await send(i);
            return res.StatusCode;
        }).ToArray();
        start.Release(Concurrency); // release all at once
        return await Task.WhenAll(tasks);
    }
}
