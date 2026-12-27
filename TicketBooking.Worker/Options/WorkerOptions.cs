namespace TicketBooking.Worker.Options;

public sealed class WorkerServiceOptions
{
    public const string SectionName = "WorkerServices";

    public string ApiBaseUrl { get; set; } = "http://localhost:5000";
    public string GrpcValidationUrl { get; set; } = "http://localhost:5101";
    public int GrpcTimeoutSeconds { get; set; } = 5;
    public int ProcessingDelayMs { get; set; } = 2000;
    public ushort PrefetchCount { get; set; } = 1;
}
