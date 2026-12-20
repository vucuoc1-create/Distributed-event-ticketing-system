using TicketBooking.Contracts.Messaging;

namespace TicketBooking.Worker.Options;

public sealed class RabbitMqWorkerOptions
{
    public const string SectionName = "RabbitMq";

    public string HostName { get; set; } = "localhost";
    public int Port { get; set; } = 5672;
    public string UserName { get; set; } = "guest";
    public string Password { get; set; } = "guest";
    public string VirtualHost { get; set; } = "/";
    public string QueueName { get; set; } = MessagingNames.BookingJobsQueue;
    public int NetworkRecoveryIntervalSeconds { get; set; } = 10;
    public int RetryConnectDelaySeconds { get; set; } = 5;
}

public sealed class WorkerServiceOptions
{
    public const string SectionName = "WorkerServices";

    public string ApiBaseUrl { get; set; } = "http://localhost:5000";
    public string GrpcValidationUrl { get; set; } = "http://localhost:5101";
    public int GrpcTimeoutSeconds { get; set; } = 5;
    public int ProcessingDelayMs { get; set; } = 2000;
    public ushort PrefetchCount { get; set; } = 1;
}
