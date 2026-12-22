using System.Text;
using Booking.Api.Domain;
using Booking.Api.Features.Booking.Services;
using Booking.Api.Features.Payments;
using Booking.Api.Features.Payments.Handling;
using Booking.Api.Infrastructure;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Booking.Api.Tests.Unit;

// Each decorator is tested alone against a fake inner component: no database, no Redis.
// That isolation is the practical payoff of the Decorator pattern.
public sealed class DecoratorTests
{
    private static readonly Guid Seat = Guid.NewGuid();

    private sealed class FakeHolds : ISeatHoldStore
    {
        private readonly string? _owner;
        public FakeHolds(string? owner) => _owner = owner;
        public List<(Guid, string)> Released { get; } = new();
        public Task<string?> GetOwnerAsync(Guid seatId) => Task.FromResult(_owner);
        public Task<bool> ReleaseAsync(Guid seatId, string userId) { Released.Add((seatId, userId)); return Task.FromResult(true); }
    }

    private sealed class RecordingBooking : IBookingService
    {
        private readonly BookingOutcome _result;
        private readonly List<string>? _calls;

        public RecordingBooking(BookingOutcome result, List<string>? calls = null)
        {
            _result = result;
            _calls = calls;
        }

        public BookSeatCommand? Received { get; private set; }
        public Task<BookingOutcome> BookAsync(BookSeatCommand cmd, CancellationToken ct)
        {
            _calls?.Add("core");
            Received = cmd;
            return Task.FromResult(_result);
        }
    }

    private static BookingOutcome Booked() => BookingOutcome.Booked(new SeatBooking { SeatId = Seat, UserId = "alice" });

    [Fact]
    public async Task HoldAware_rejects_when_someone_else_holds_the_seat_without_calling_inner()
    {
        var inner = new RecordingBooking(Booked());
        var sut = new HoldAwareBookingDecorator(inner, new FakeHolds(owner: "bob"));

        var outcome = await sut.BookAsync(new BookSeatCommand(Seat, "alice"), default);

        Assert.Equal(BookingOutcomeKind.SeatHeld, outcome.Kind);
        Assert.Null(inner.Received);
    }

    [Fact]
    public async Task HoldAware_marks_own_hold_verified_and_releases_it_after_booking()
    {
        var holds = new FakeHolds(owner: "alice");
        var inner = new RecordingBooking(Booked());
        var sut = new HoldAwareBookingDecorator(inner, holds);

        var outcome = await sut.BookAsync(new BookSeatCommand(Seat, "alice"), default);

        Assert.Equal(BookingOutcomeKind.Booked, outcome.Kind);
        Assert.True(inner.Received!.HoldVerified);
        Assert.Equal(new[] { (Seat, "alice") }, holds.Released);
    }

    [Fact]
    public async Task HoldAware_keeps_the_hold_when_booking_fails()
    {
        var holds = new FakeHolds(owner: "alice");
        var sut = new HoldAwareBookingDecorator(new RecordingBooking(BookingOutcome.SeatNotAvailable), holds);

        await sut.BookAsync(new BookSeatCommand(Seat, "alice"), default);

        Assert.Empty(holds.Released);
    }

    [Fact]
    public async Task Decorators_pass_through_the_inner_outcome_unchanged()
    {
        var calls = new List<string>();
        IBookingService stack = new RecordingBooking(BookingOutcome.SeatNotAvailable, calls);
        stack = new HoldAwareBookingDecorator(stack, new FakeHolds(owner: null));
        stack = new LoggingBookingDecorator(stack, "test", NullLogger<LoggingBookingDecorator>.Instance);

        var outcome = await stack.BookAsync(new BookSeatCommand(Seat, "alice"), default);

        Assert.Same(BookingOutcome.SeatNotAvailable, outcome);
        Assert.Equal(new[] { "core" }, calls);
    }

    private sealed class RecordingPayments : IPaymentCallbackHandler
    {
        public int Calls { get; private set; }
        public Task<PaymentCallbackOutcome> HandleAsync(PaymentCallbackRequest request, CancellationToken ct)
        {
            Calls++;
            return Task.FromResult(PaymentCallbackOutcome.Of(PaymentOutcomeKind.BookingNotFound));
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Signature_decorator_only_calls_inner_for_a_valid_signature(bool valid)
    {
        const string secret = "unit-test-secret-1234";
        var body = Encoding.UTF8.GetBytes(@"{""bookingId"":""00000000-0000-0000-0000-000000000001""}");
        var sig = valid ? PaymentSignature.Compute(secret, body) : PaymentSignature.Compute("another-secret-12345", body);
        var inner = new RecordingPayments();
        var sut = new SignatureVerificationDecorator(inner, Options.Create(new PaymentOptions { WebhookSecret = secret }));

        var outcome = await sut.HandleAsync(new PaymentCallbackRequest("k", body, sig), default);

        Assert.Equal(valid ? 1 : 0, inner.Calls);
        Assert.Equal(valid ? PaymentOutcomeKind.BookingNotFound : PaymentOutcomeKind.InvalidSignature, outcome.Kind);
    }
}
