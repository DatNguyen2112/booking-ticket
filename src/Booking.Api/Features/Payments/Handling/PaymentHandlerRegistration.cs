using Booking.Api.Data;
using Microsoft.Extensions.Options;

namespace Booking.Api.Features.Payments.Handling;

public static class PaymentHandlerRegistration
{
    // Outermost first:  SignatureVerification -> Idempotency -> PaymentCallbackProcessor
    public static IServiceCollection AddPaymentHandling(this IServiceCollection services) =>
        services.AddScoped<IPaymentCallbackHandler>(sp =>
        {
            var db = sp.GetRequiredService<BookingDbContext>();
            IPaymentCallbackHandler handler = new PaymentCallbackProcessor(
                db, sp.GetRequiredService<TimeProvider>(), sp.GetRequiredService<ILogger<PaymentCallbackProcessor>>());
            handler = new IdempotencyDecorator(handler, db);
            handler = new SignatureVerificationDecorator(handler, sp.GetRequiredService<IOptions<PaymentOptions>>());
            return handler;
        });
}
