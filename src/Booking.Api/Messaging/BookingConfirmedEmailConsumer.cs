using System.Text;
using System.Text.Json;
using Booking.Api.Data;
using Booking.Api.Domain;
using MailKit.Net.Smtp;
using MailKit.Security;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using MimeKit;
using Npgsql;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;

namespace Booking.Api.Messaging;

// Consumes BookingConfirmed and sends the confirmation email.
// Runs in the API process to keep the demo small; in production it would be its own worker.
public sealed class BookingConfirmedEmailConsumer : BackgroundService
{
    private readonly IServiceScopeFactory _scopes;
    private readonly RabbitMqConnection _rabbit;
    private readonly IOptions<RabbitMqOptions> _rabbitOptions;
    private readonly IOptions<EmailOptions> _emailOptions;
    private readonly TimeProvider _clock;
    private readonly ILogger<BookingConfirmedEmailConsumer> _log;

    public BookingConfirmedEmailConsumer(
        IServiceScopeFactory scopes,
        RabbitMqConnection rabbit,
        IOptions<RabbitMqOptions> rabbitOptions,
        IOptions<EmailOptions> emailOptions,
        TimeProvider clock,
        ILogger<BookingConfirmedEmailConsumer> log)
    {
        _scopes = scopes;
        _rabbit = rabbit;
        _rabbitOptions = rabbitOptions;
        _emailOptions = emailOptions;
        _clock = clock;
        _log = log;
    }

    private const string ConsumerName = "email.booking-confirmed";

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!_emailOptions.Value.ConsumerEnabled) return;

        // Attach, wait until the channel shuts down (broker restart, network blip), then
        // attach again. Messages stay in the durable queue while we are away.
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var connection = await _rabbit.GetAsync(stoppingToken);
                await using var channel = await connection.CreateChannelAsync(cancellationToken: stoppingToken);
                await channel.BasicQosAsync(0, prefetchCount: 10, global: false, stoppingToken);

                var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                channel.ChannelShutdownAsync += (_, _) => { closed.TrySetResult(); return Task.CompletedTask; };

                var consumer = new AsyncEventingBasicConsumer(channel);
                consumer.ReceivedAsync += (_, ea) => HandleAsync(channel, ea, stoppingToken);
                await channel.BasicConsumeAsync(_rabbitOptions.Value.EmailQueue, autoAck: false, consumer, stoppingToken);
                _log.LogInformation("Email consumer attached to {Queue}", _rabbitOptions.Value.EmailQueue);

                await closed.Task.WaitAsync(stoppingToken);
                _log.LogWarning("Email consumer channel closed, re-attaching");
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                _log.LogWarning("Email consumer could not attach, retrying: {Error}", ex.Message);
            }

            // WhenAny completes without throwing when the delay is cancelled at shutdown.
            await Task.WhenAny(_clock.Delay(TimeSpan.FromSeconds(2), stoppingToken));
        }
    }

    private async Task HandleAsync(IChannel channel, BasicDeliverEventArgs ea, CancellationToken ct)
    {
        try
        {
            if (!Guid.TryParse(ea.BasicProperties.MessageId, out var messageId))
            {
                _log.LogError("Message without a valid MessageId, dropping");
                await channel.BasicNackAsync(ea.DeliveryTag, multiple: false, requeue: false, ct);
                return;
            }

            var msg = JsonSerializer.Deserialize<BookingConfirmed>(Encoding.UTF8.GetString(ea.Body.Span), Outbox.Json)!;
            var sent = await HandleOnceAsync(messageId, msg, ct);
            await channel.BasicAckAsync(ea.DeliveryTag, multiple: false, ct);
            if (!sent) _log.LogInformation("Duplicate message {Id} skipped", messageId);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _log.LogError(ex, "Handling message failed, requeueing");
            await channel.BasicNackAsync(ea.DeliveryTag, multiple: false, requeue: true, ct);
        }
    }

    // Returns false when this message id was already handled.
    public async Task<bool> HandleOnceAsync(Guid messageId, BookingConfirmed msg, CancellationToken ct)
    {
        await using var scope = _scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<BookingDbContext>();
        await using var tx = await db.Database.BeginTransactionAsync(ct);

        db.ProcessedMessages.Add(new ProcessedMessage
        {
            MessageId = messageId,
            Consumer = ConsumerName,
            ProcessedAt = _clock.GetUtcNow()
        });
        try
        {
            // The insert takes the inbox row's lock: a concurrent redelivery of the same
            // message blocks here and then fails with a unique violation.
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            return false;
        }

        // Send while the inbox row is uncommitted. If SMTP fails we roll back and the
        // message is retried. The only duplicate window left is a crash between a
        // successful send and the commit, which is the honest limit of at-least-once delivery.
        await SendEmailAsync(msg, ct);
        await tx.CommitAsync(ct);
        return true;
    }

    private async Task SendEmailAsync(BookingConfirmed m, CancellationToken ct)
    {
        var o = _emailOptions.Value;
        var email = new MimeMessage();
        email.From.Add(MailboxAddress.Parse(o.From));
        email.To.Add(new MailboxAddress(m.UserId, $"{m.UserId}@example.test"));
        email.Subject = $"Booking confirmed: {m.EventName}, seat {m.Seat}";
        email.Headers.Add("X-Booking-Id", m.BookingId.ToString());
        email.Body = new TextPart("plain")
        {
            Text = string.Join('\n',
                "Your booking is confirmed.",
                "",
                $"Event:   {m.EventName}",
                $"Seat:    {m.Seat}",
                $"Amount:  {m.Amount:0.00}",
                $"Booking: {m.BookingId}")
        };

        using var smtp = new SmtpClient();
        await smtp.ConnectAsync(o.SmtpHost, o.SmtpPort, SecureSocketOptions.None, ct);
        await smtp.SendAsync(email, ct);
        await smtp.DisconnectAsync(true, ct);
    }
}
