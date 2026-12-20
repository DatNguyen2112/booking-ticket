using Booking.Api.Data;
using Booking.Api.Features.Admin;
using Booking.Api.Features.Booking;
using Booking.Api.Features.Events;
using Booking.Api.Features.Holds;
using Booking.Api.Infrastructure;
using StackExchange.Redis;
using Microsoft.EntityFrameworkCore;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddOpenApi();
builder.Services.AddProblemDetails();
builder.Services.AddDbContext<BookingDbContext>(o =>
    o.UseNpgsql(builder.Configuration.GetConnectionString("Postgres")));

builder.Services.AddSingleton(TimeProvider.System);
builder.Services.Configure<HoldOptions>(builder.Configuration.GetSection(HoldOptions.Section));
builder.Services.AddSingleton<IConnectionMultiplexer>(_ =>
    ConnectionMultiplexer.Connect(builder.Configuration.GetConnectionString("Redis")!));
builder.Services.AddSingleton<SeatHoldStore>();
builder.Services.AddSingleton<HoldExpiryService>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<HoldExpiryService>());

var app = builder.Build();

app.UseExceptionHandler();

if (app.Environment.IsDevelopment())
    app.MapOpenApi();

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
if (app.Configuration.GetValue<bool>("Admin:Enabled"))
    app.MapAdmin();

app.Run();

public partial class Program;
