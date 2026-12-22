using Microsoft.Extensions.Options;
using RabbitMQ.Client;

namespace Booking.Api.Messaging;

// One shared connection, opened lazily and reopened on demand if it drops, so the API
// starts (and keeps accepting payments) while RabbitMQ is down. The outbox absorbs the gap.
// Client-side automatic recovery is off on purpose: the dispatcher reconnects on its next
// poll and the consumer re-attaches when its channel shuts down, so there is one recovery path.
public sealed class RabbitMqConnection : IAsyncDisposable
{
    private readonly IOptions<RabbitMqOptions> _options;
    private readonly ILogger<RabbitMqConnection> _log;

    public RabbitMqConnection(IOptions<RabbitMqOptions> options, ILogger<RabbitMqConnection> log)
    {
        _options = options;
        _log = log;
    }

    private readonly SemaphoreSlim _gate = new(1, 1);
    private IConnection? _connection;

    public async Task<IConnection> GetAsync(CancellationToken ct)
    {
        if (_connection is { IsOpen: true }) return _connection;

        await _gate.WaitAsync(ct);
        try
        {
            if (_connection is { IsOpen: true }) return _connection;
            if (_connection is not null) await _connection.DisposeAsync();

            var o = _options.Value;
            var factory = new ConnectionFactory
            {
                HostName = o.Host,
                Port = o.Port,
                UserName = o.Username,
                Password = o.Password,
                ClientProvidedName = "booking-api",
                AutomaticRecoveryEnabled = false
            };
            _connection = await factory.CreateConnectionAsync(ct);
            await DeclareTopologyAsync(_connection, o, ct);
            _log.LogInformation("Connected to RabbitMQ at {Host}:{Port}", o.Host, o.Port);
            return _connection;
        }
        finally
        {
            _gate.Release();
        }
    }

    private static async Task DeclareTopologyAsync(IConnection c, RabbitMqOptions o, CancellationToken ct)
    {
        await using var ch = await c.CreateChannelAsync(cancellationToken: ct);
        await ch.ExchangeDeclareAsync(o.Exchange, ExchangeType.Topic, durable: true, cancellationToken: ct);
        await ch.QueueDeclareAsync(o.EmailQueue, durable: true, exclusive: false, autoDelete: false, cancellationToken: ct);
        await ch.QueueBindAsync(o.EmailQueue, o.Exchange, BookingConfirmed.RoutingKey, cancellationToken: ct);
    }

    public async ValueTask DisposeAsync()
    {
        if (_connection is not null) await _connection.DisposeAsync();
        _gate.Dispose();
    }
}
