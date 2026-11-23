using Microsoft.AspNetCore.SignalR;

namespace TicketBooking.Api.Hubs;

/// <summary>
/// SignalR Hub đóng vai trò điểm kết nối thời gian thực giữa máy chủ và máy khách.
/// Máy khách có thể tham gia vào nhóm theo dõi đơn đặt vé cụ thể qua WatchBooking.
/// </summary>
public sealed class TicketHub : Hub
{
    private readonly ILogger<TicketHub> _logger;

    public TicketHub(ILogger<TicketHub> logger)
    {
        _logger = logger;
    }

    /// <summary>
    /// Đăng ký theo dõi trạng thái của một mã booking cụ thể theo mô hình nhóm (Group).
    /// Giúp cô lập thông báo chỉ gửi tới đúng máy khách quan tâm.
    /// </summary>
    public async Task WatchBooking(string bookingId)
    {
        var groupName = BookingGroups.ForBooking(bookingId);
        await Groups.AddToGroupAsync(Context.ConnectionId, groupName);

        _logger.LogInformation("Client {ConnectionId} da tham gia theo doi nhom: {GroupName}",
            Context.ConnectionId, groupName);
    }

    public override async Task OnConnectedAsync()
    {
        _logger.LogInformation("SignalR Client ket noi thanh cong: ConnectionId={ConnectionId}",
            Context.ConnectionId);
        await base.OnConnectedAsync();
    }

    public override async Task OnDisconnectedAsync(Exception? exception)
    {
        _logger.LogInformation("SignalR Client ngat ket noi: ConnectionId={ConnectionId}, Reason={Reason}",
            Context.ConnectionId, exception?.Message ?? "Client chủ động ngắt");
        await base.OnDisconnectedAsync(exception);
    }
}

/// <summary>
/// Quy ước đặt tên nhóm trong SignalR để phân vùng thông điệp theo nghiệp vụ
/// </summary>
public static class BookingGroups
{
    public static string ForBooking(Guid bookingId) => ForBooking(bookingId.ToString());
    public static string ForBooking(string bookingId) => $"booking:{bookingId.ToLowerInvariant()}";
}

