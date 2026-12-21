namespace Booking.Api.Messaging;

public sealed class RabbitMqOptions
{
    public const string Section = "RabbitMq";
    public string Host { get; set; } = "localhost";
    public int Port { get; set; } = 5672;
    public string Username { get; set; } = "guest";
    public string Password { get; set; } = "guest";
    public string Exchange { get; set; } = "booking.events";
    public string EmailQueue { get; set; } = "email.booking-confirmed";
}

public sealed class OutboxOptions
{
    public const string Section = "Outbox";
    public int PollMilliseconds { get; set; } = 1000;
    public int BatchSize { get; set; } = 50;
}

public sealed class EmailOptions
{
    public const string Section = "Email";
    public bool ConsumerEnabled { get; set; } = true;
    public string SmtpHost { get; set; } = "localhost";
    public int SmtpPort { get; set; } = 1025;
    public string From { get; set; } = "tickets@booking.local";
}
