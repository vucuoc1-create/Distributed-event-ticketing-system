namespace TicketBooking.Api.Options;

/// <summary>
/// Cấu hình kết nối tới các dịch vụ gRPC nội bộ (tách khỏi mã nguồn theo yêu cầu môi trường).
/// </summary>
public sealed class GrpcClientOptions
{
    public const string SectionName = "GrpcServices";

    public string BookingValidationUrl { get; set; } = "http://localhost:5101";
    public int RequestTimeoutSeconds { get; set; } = 5;
    public int MaxRetryAttempts { get; set; } = 2;
    public int InitialBackoffMs { get; set; } = 200;
}
