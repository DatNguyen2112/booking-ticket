using Booking.Api.Data;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Testcontainers.PostgreSql;
using Testcontainers.Redis;

namespace Booking.Api.Tests;

// One Postgres + one Redis container for the whole test run.
public sealed class ApiFixture : WebApplicationFactory<Program>, IAsyncLifetime
{
    private readonly PostgreSqlContainer _pg = new PostgreSqlBuilder("postgres:17-alpine")
        .WithCommand("-c", "max_connections=300")
        .Build();

    private readonly RedisContainer _redis = new RedisBuilder("redis:7-alpine")
        .Build();

    public async Task InitializeAsync()
    {
        await Task.WhenAll(_pg.StartAsync(), _redis.StartAsync());
        _ = Server; // boot the app: runs migrations and seeding
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Development");
        builder.UseSetting("ConnectionStrings:Postgres", _pg.GetConnectionString() + ";Maximum Pool Size=100");
        builder.UseSetting("ConnectionStrings:Redis", _redis.GetConnectionString() + ",abortConnect=false");
        builder.UseSetting("Holds:TtlSeconds", "2");
        builder.UseSetting("Holds:ExpirySweepSeconds", "3600"); // tests trigger sweeps themselves
    }

    public BookingDbContext NewDb() =>
        Services.CreateScope().ServiceProvider.GetRequiredService<BookingDbContext>();

    public new async Task DisposeAsync()
    {
        await base.DisposeAsync();
        await Task.WhenAll(_pg.DisposeAsync().AsTask(), _redis.DisposeAsync().AsTask());
    }
}

[CollectionDefinition(Name)]
public sealed class ApiCollection : ICollectionFixture<ApiFixture>
{
    public const string Name = "api";
}
