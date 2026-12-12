namespace TicketBooking.GrpcService.Options;

/// <summary>
/// Cấu hình quy tắc kiểm tra đặt vé và tính phí của dịch vụ gRPC.
/// </summary>
public sealed class ValidationRuleOptions
{
    public const string SectionName = "ValidationRules";

    public int MaxTicketsPerBooking { get; set; } = 10;
    public double ServiceFeeRate { get; set; } = 0.05;
}
