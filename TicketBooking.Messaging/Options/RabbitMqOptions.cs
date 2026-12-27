using TicketBooking.Contracts.Messaging;

namespace TicketBooking.Messaging.Options;

/// <summary>
/// Cấu hình kết nối RabbitMQ dùng chung (tách khỏi mã nguồn qua appsettings / biến môi trường).
/// </summary>
public sealed class RabbitMqOptions
{
    public const string SectionName = "RabbitMq";

    public string HostName { get; set; } = "localhost";
    public int Port { get; set; } = 5672;
    public string UserName { get; set; } = "guest";
    public string Password { get; set; } = "guest";
    public string VirtualHost { get; set; } = "/";
    public string QueueName { get; set; } = MessagingNames.BookingJobsQueue;
    public string EventsExchange { get; set; } = MessagingNames.BookingEventsExchange;
    public int NetworkRecoveryIntervalSeconds { get; set; } = 10;
    public int RetryConnectDelaySeconds { get; set; } = 5;
}
