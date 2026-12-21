using Booking.Api.Data;
using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Containers;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Testcontainers.PostgreSql;
using Testcontainers.RabbitMq;
using Testcontainers.Redis;

namespace Booking.Api.Tests;

// One set of containers (Postgres, Redis, RabbitMQ, Mailpit) for the whole test run.
public sealed class ApiFixture : WebApplicationFactory<Program>, IAsyncLifetime
{
    private readonly PostgreSqlContainer _pg = new PostgreSqlBuilder("postgres:17-alpine")
        .WithCommand("-c", "max_connections=300")
        .Build();

    private readonly RedisContainer _redis = new RedisBuilder("redis:7-alpine")
        .Build();

    private readonly RabbitMqContainer _rabbit = new RabbitMqBuilder("rabbitmq:4-management-alpine").Build();

    private readonly IContainer _mailpit = new ContainerBuilder("axllent/mailpit:latest")
        .WithPortBinding(1025, true)
        .WithPortBinding(8025, true)
        .WithWaitStrategy(Wait.ForUnixContainer().UntilHttpRequestIsSucceeded(r => r.ForPort(8025).ForPath("/api/v1/info")))
        .Build();

    public const string WebhookSecret = "test-webhook-secret-123456";

    public HttpClient Mailpit { get; private set; } = null!;

    public async Task InitializeAsync()
    {
        await Task.WhenAll(_pg.StartAsync(), _redis.StartAsync(), _rabbit.StartAsync(), _mailpit.StartAsync());
        Mailpit = new HttpClient { BaseAddress = new Uri($"http://{_mailpit.Hostname}:{_mailpit.GetMappedPublicPort(8025)}") };
        _ = Server; // boot the app: runs migrations and seeding
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Development");
        builder.UseSetting("ConnectionStrings:Postgres", _pg.GetConnectionString() + ";Maximum Pool Size=100");
        builder.UseSetting("ConnectionStrings:Redis", _redis.GetConnectionString() + ",abortConnect=false");
        builder.UseSetting("Holds:TtlSeconds", "2");
        builder.UseSetting("Holds:ExpirySweepSeconds", "3600"); // tests trigger sweeps themselves
        var amqp = new Uri(_rabbit.GetConnectionString());
        builder.UseSetting("RabbitMq:Host", amqp.Host);
        builder.UseSetting("RabbitMq:Port", amqp.Port.ToString());
        builder.UseSetting("RabbitMq:Username", "rabbitmq");
        builder.UseSetting("RabbitMq:Password", "rabbitmq");
        builder.UseSetting("Outbox:PollMilliseconds", "200");
        builder.UseSetting("Email:SmtpHost", _mailpit.Hostname);
        builder.UseSetting("Email:SmtpPort", _mailpit.GetMappedPublicPort(1025).ToString());
        builder.UseSetting("Payments:WebhookSecret", WebhookSecret);
    }

    public BookingDbContext NewDb() =>
        Services.CreateScope().ServiceProvider.GetRequiredService<BookingDbContext>();

    public new async Task DisposeAsync()
    {
        await base.DisposeAsync();
        Mailpit.Dispose();
        await Task.WhenAll(_pg.DisposeAsync().AsTask(), _redis.DisposeAsync().AsTask(),
            _rabbit.DisposeAsync().AsTask(), _mailpit.DisposeAsync().AsTask());
    }
}

[CollectionDefinition(Name)]
public sealed class ApiCollection : ICollectionFixture<ApiFixture>
{
    public const string Name = "api";
}
