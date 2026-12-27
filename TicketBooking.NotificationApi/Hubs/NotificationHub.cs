using Microsoft.AspNetCore.SignalR;

namespace TicketBooking.NotificationApi.Hubs;

/// <summary>
/// SignalR Hub của dịch vụ thông báo độc lập (Chapter 07 - Section 7.3.2 & 7.3.3).
/// </summary>
public sealed class NotificationHub : Hub
{
    private readonly ILogger<NotificationHub> _logger;

    public NotificationHub(ILogger<NotificationHub> logger)
    {
        _logger = logger;
    }

    public async Task WatchBooking(string bookingId)
    {
        var groupName = NotificationGroups.ForBooking(bookingId);
        await Groups.AddToGroupAsync(Context.ConnectionId, groupName);
        _logger.LogInformation("Client {ConnectionId} đã tham gia nhóm thông báo: {GroupName}", Context.ConnectionId, groupName);
    }
}

public static class NotificationGroups
{
    public static string ForBooking(Guid bookingId) => ForBooking(bookingId.ToString());
    public static string ForBooking(string bookingId) => $"booking:{bookingId.ToLowerInvariant()}";
}
