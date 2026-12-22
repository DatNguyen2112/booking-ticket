using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Booking.Api.Data;
using Booking.Api.Domain;
using Booking.Api.Features.Payments;
using Booking.Api.Infrastructure;
using Booking.Api.Messaging;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Booking.Api.Tests;

[Collection(ApiCollection.Name)]
public sealed class PaymentTests : IAsyncLifetime
{
    private readonly ApiFixture _api;
    private readonly HttpClient _http;

    public PaymentTests(ApiFixture api)
    {
        _api = api;
        _http = _api.CreateClient();
    }

    public async Task InitializeAsync()
    {
        (await _http.PostAsync("/api/v1/admin/reset", null)).EnsureSuccessStatusCode();
        await _api.Mailpit.DeleteAsync("/api/v1/messages");
    }

    public Task DisposeAsync() => Task.CompletedTask;

    [Fact]
    public async Task Successful_payment_confirms_booking_and_sends_one_email()
    {
        var bookingId = await BookAsync(SeedData.SeatId(2, 1));

        var res = await CallbackAsync($"pay-{bookingId}", Body(bookingId, 150m, "succeeded"));

        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        await using var db = _api.NewDb();
        Assert.Equal(BookingStatus.Confirmed, (await db.Bookings.SingleAsync(b => b.Id == bookingId)).Status);
        Assert.Equal(1, await WaitForEmailsAsync(expected: 1));
    }

    [Fact]
    public async Task Concurrent_identical_callbacks_record_one_payment_and_send_one_email()
    {
        var bookingId = await BookAsync(SeedData.SeatId(2, 2));
        var body = Body(bookingId, 150m, "succeeded");

        var responses = await Task.WhenAll(Enumerable.Range(0, 50)
            .Select(_ => CallbackAsync($"pay-{bookingId}", body)));

        Assert.All(responses, r => Assert.Equal(HttpStatusCode.OK, r.StatusCode));
        Assert.Equal(49, responses.Count(r => r.Headers.Contains(PaymentCallbackEndpoints.ReplayedHeader)));

        await using var db = _api.NewDb();
        Assert.Equal(1, await db.Payments.CountAsync(p => p.BookingId == bookingId));
        Assert.Equal(1, await db.OutboxMessages.CountAsync());
        Assert.Equal(1, await WaitForEmailsAsync(expected: 1));
    }

    [Fact]
    public async Task Same_key_with_different_body_is_rejected()
    {
        var bookingId = await BookAsync(SeedData.SeatId(2, 3));
        (await CallbackAsync("key-1", Body(bookingId, 150m, "succeeded", "pi_a"))).EnsureSuccessStatusCode();

        var res = await CallbackAsync("key-1", Body(bookingId, 150m, "succeeded", "pi_b"));

        Assert.Equal(HttpStatusCode.UnprocessableEntity, res.StatusCode);
    }

    [Fact]
    public async Task Invalid_signature_is_rejected()
    {
        var bookingId = await BookAsync(SeedData.SeatId(2, 4));
        var body = Body(bookingId, 150m, "succeeded");

        using var req = new HttpRequestMessage(HttpMethod.Post, "/api/v1/payments/callback")
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json")
        };
        req.Headers.Add(PaymentCallbackEndpoints.IdempotencyHeader, "k");
        req.Headers.Add(PaymentCallbackEndpoints.SignatureHeader, PaymentSignature.Compute("wrong-secret-0000000", Encoding.UTF8.GetBytes(body)));
        var res = await _http.SendAsync(req);

        Assert.Equal(HttpStatusCode.Unauthorized, res.StatusCode);
        await using var db = _api.NewDb();
        Assert.Equal(0, await db.Payments.CountAsync());
    }

    [Fact]
    public async Task Failed_payment_cancels_booking_and_frees_seat_without_email()
    {
        var seatId = SeedData.SeatId(2, 5);
        var bookingId = await BookAsync(seatId);

        (await CallbackAsync($"pay-{bookingId}", Body(bookingId, 150m, "failed"))).EnsureSuccessStatusCode();

        await using var db = _api.NewDb();
        Assert.Equal(BookingStatus.Cancelled, (await db.Bookings.SingleAsync(b => b.Id == bookingId)).Status);
        Assert.Equal(SeatStatus.Available, (await db.Seats.SingleAsync(s => s.Id == seatId)).Status);
        Assert.Equal(0, await db.OutboxMessages.CountAsync());
    }

    [Fact]
    public async Task Consumer_ignores_a_redelivered_message()
    {
        var consumer = _api.Services.GetRequiredService<BookingConfirmedEmailConsumer>();
        var messageId = UuidV7.NewGuid();
        var msg = new BookingConfirmed(Guid.NewGuid(), SeedData.SeatId(2, 6), "dup-user", "Demo Concert", "C6", 150m, DateTimeOffset.UtcNow);

        var first = await consumer.HandleOnceAsync(messageId, msg, CancellationToken.None);
        var second = await consumer.HandleOnceAsync(messageId, msg, CancellationToken.None);

        Assert.True(first);
        Assert.False(second);
        Assert.Equal(1, await WaitForEmailsAsync(expected: 1));
    }

    private async Task<Guid> BookAsync(Guid seatId)
    {
        var res = await _http.PostAsJsonAsync($"/api/v1/optimistic/seats/{seatId}/book", new { userId = "payer" });
        res.EnsureSuccessStatusCode();
        return (await res.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("bookingId").GetGuid();
    }

    private static string Body(Guid bookingId, decimal amount, string status, string reference = "pi_test") =>
        JsonSerializer.Serialize(new { bookingId, amount, status, providerReference = reference });

    private Task<HttpResponseMessage> CallbackAsync(string key, string body)
    {
        var req = new HttpRequestMessage(HttpMethod.Post, "/api/v1/payments/callback")
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json")
        };
        req.Headers.Add(PaymentCallbackEndpoints.IdempotencyHeader, key);
        req.Headers.Add(PaymentCallbackEndpoints.SignatureHeader,
            PaymentSignature.Compute(ApiFixture.WebhookSecret, Encoding.UTF8.GetBytes(body)));
        return _http.SendAsync(req);
    }

    // Waits for the expected number of emails, then waits a little longer to catch duplicates.
    private async Task<int> WaitForEmailsAsync(int expected)
    {
        var deadline = DateTime.UtcNow.AddSeconds(20);
        int total;
        do
        {
            total = (await _api.Mailpit.GetFromJsonAsync<JsonElement>("/api/v1/messages")).GetProperty("total").GetInt32();
            if (total >= expected) break;
            await Task.Delay(200);
        } while (DateTime.UtcNow < deadline);

        await Task.Delay(1500);
        return (await _api.Mailpit.GetFromJsonAsync<JsonElement>("/api/v1/messages")).GetProperty("total").GetInt32();
    }
}
