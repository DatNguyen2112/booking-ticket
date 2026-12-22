using Booking.Api.Data;
using Booking.Api.Features.Admin;
using Booking.Api.Features.Booking;
using Booking.Api.Features.Booking.Services;
using Booking.Api.Features.Events;
using Booking.Api.Features.Holds;
using Booking.Api.Features.Payments;
using Booking.Api.Features.Payments.Handling;
using Booking.Api.Infrastructure;
using Booking.Api.Messaging;
using StackExchange.Redis;
using Microsoft.EntityFrameworkCore;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(o => o.EnableAnnotations());
builder.Services.AddDbContext<BookingDbContext>(o =>
    o.UseNpgsql(builder.Configuration.GetConnectionString("Postgres")));

builder.Services.AddSingleton(TimeProvider.System);
builder.Services.Configure<HoldOptions>(builder.Configuration.GetSection(HoldOptions.Section));
builder.Services.AddSingleton<IConnectionMultiplexer>(_ =>
    ConnectionMultiplexer.Connect(builder.Configuration.GetConnectionString("Redis")!));
builder.Services.AddSingleton<SeatHoldStore>();
builder.Services.AddSingleton<ISeatHoldStore>(sp => sp.GetRequiredService<SeatHoldStore>());
builder.Services.AddBookingServices();
builder.Services.AddSingleton<HoldExpiryService>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<HoldExpiryService>());

builder.Services.AddOptions<PaymentOptions>()
    .Bind(builder.Configuration.GetSection(PaymentOptions.Section))
    .Validate(o => o.WebhookSecret.Length >= 16, "Payments:WebhookSecret must be at least 16 characters")
    .ValidateOnStart();
builder.Services.Configure<RabbitMqOptions>(builder.Configuration.GetSection(RabbitMqOptions.Section));
builder.Services.Configure<OutboxOptions>(builder.Configuration.GetSection(OutboxOptions.Section));
builder.Services.Configure<EmailOptions>(builder.Configuration.GetSection(EmailOptions.Section));
builder.Services.AddPaymentHandling();
builder.Services.AddSingleton<RabbitMqConnection>();
builder.Services.AddSingleton<OutboxDispatcher>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<OutboxDispatcher>());
builder.Services.AddSingleton<BookingConfirmedEmailConsumer>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<BookingConfirmedEmailConsumer>());

var app = builder.Build();

// .NET 7+ does this with AddProblemDetails().
app.UseExceptionHandler(error => error.Run(http =>
    Results.Problem(statusCode: StatusCodes.Status500InternalServerError).ExecuteAsync(http)));

if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI();
}

using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<BookingDbContext>();
    await db.Database.MigrateAsync();
    await SeedData.EnsureSeededAsync(db);
}

app.MapGet("/health", () => Results.Ok(new { status = "ok" }));
app.MapEvents();
app.MapNaiveBooking();
app.MapSafeBooking();
app.MapHolds();
app.MapPaymentCallbacks();
if (app.Configuration.GetValue<bool>("Admin:Enabled"))
    app.MapAdmin();

app.Run();

public partial class Program { }
