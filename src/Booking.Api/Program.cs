using Booking.Api.Data;
using Booking.Api.Features.Admin;
using Booking.Api.Features.Booking;
using Booking.Api.Features.Events;
using Microsoft.EntityFrameworkCore;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddOpenApi();
builder.Services.AddProblemDetails();
builder.Services.AddDbContext<BookingDbContext>(o =>
    o.UseNpgsql(builder.Configuration.GetConnectionString("Postgres")));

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
if (app.Configuration.GetValue<bool>("Admin:Enabled"))
    app.MapAdmin();

app.Run();

public partial class Program;
