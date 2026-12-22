using System.Text;
using Booking.Api.Data;
using Booking.Api.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using RabbitMQ.Client;

namespace Booking.Api.Messaging;

// Polls the outbox and publishes to RabbitMQ with publisher confirms.
// FOR UPDATE SKIP LOCKED lets several API instances dispatch in parallel without
// publishing the same row twice. A message is marked processed only after the broker
// confirms it, so delivery is at-least-once; consumers dedupe by message id.
public sealed class OutboxDispatcher : BackgroundService
{
    private readonly IServiceScopeFactory _scopes;
    private readonly RabbitMqConnection _rabbit;
    private readonly IOptions<OutboxOptions> _outboxOptions;
    private readonly IOptions<RabbitMqOptions> _rabbitOptions;
    private readonly TimeProvider _clock;
    private readonly ILogger<OutboxDispatcher> _log;

    public OutboxDispatcher(
        IServiceScopeFactory scopes,
        RabbitMqConnection rabbit,
        IOptions<OutboxOptions> outboxOptions,
        IOptions<RabbitMqOptions> rabbitOptions,
        TimeProvider clock,
        ILogger<OutboxDispatcher> log)
    {
        _scopes = scopes;
        _rabbit = rabbit;
        _outboxOptions = outboxOptions;
        _rabbitOptions = rabbitOptions;
        _clock = clock;
        _log = log;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var delay = TimeSpan.FromMilliseconds(_outboxOptions.Value.PollMilliseconds);
        while (!stoppingToken.IsCancellationRequested)
        {
            int published;
            try
            {
                published = await DispatchBatchAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                // Typically: broker unreachable. Rows stay unprocessed and are retried.
                _log.LogWarning("Outbox dispatch failed, will retry: {Error}", ex.Message);
                published = 0;
            }

            // Drain quickly while there is a backlog; otherwise wait for the next poll.
            if (published < _outboxOptions.Value.BatchSize)
            {
                // WhenAny completes without throwing when the delay is cancelled at shutdown.
                await Task.WhenAny(_clock.Delay(delay, stoppingToken));
            }
        }
    }

    public async Task<int> DispatchBatchAsync(CancellationToken ct)
    {
        await using var scope = _scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<BookingDbContext>();

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var batch = await db.OutboxMessages
            .FromSqlInterpolated($@"
                SELECT * FROM outbox_messages
                WHERE ""ProcessedAt"" IS NULL
                ORDER BY ""OccurredAt""
                LIMIT {_outboxOptions.Value.BatchSize}
                FOR UPDATE SKIP LOCKED")
            .ToListAsync(ct);
        if (batch.Count == 0) return 0;

        var connection = await _rabbit.GetAsync(ct);
        await using var channel = await connection.CreateChannelAsync(
            new CreateChannelOptions(publisherConfirmationsEnabled: true, publisherConfirmationTrackingEnabled: true),
            ct);

        var published = 0;
        foreach (var msg in batch)
        {
            try
            {
                var props = new BasicProperties
                {
                    MessageId = msg.Id.ToString(),
                    Type = msg.Type,
                    ContentType = "application/json",
                    DeliveryMode = DeliveryModes.Persistent,
                    Timestamp = new AmqpTimestamp(msg.OccurredAt.ToUnixTimeSeconds())
                };
                // With confirmations enabled this completes only after the broker has the message.
                await channel.BasicPublishAsync(
                    _rabbitOptions.Value.Exchange, RoutingKeyFor(msg.Type), mandatory: true,
                    basicProperties: props, body: Encoding.UTF8.GetBytes(msg.Payload), cancellationToken: ct);

                msg.ProcessedAt = _clock.GetUtcNow();
                published++;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                msg.Attempts++;
                msg.LastError = ex.Message.Length > 2000 ? ex.Message[..2000] : ex.Message;
                _log.LogWarning("Publishing outbox message {Id} failed: {Error}", msg.Id, ex.Message);
                break; // keep ordering; retry the rest next round
            }
        }

        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return published;
    }

    private static string RoutingKeyFor(string type) => type switch
    {
        nameof(BookingConfirmed) => BookingConfirmed.RoutingKey,
        _ => throw new InvalidOperationException($"No routing key for {type}")
    };
}
