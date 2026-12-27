using System.Net;
using System.Net.Http.Json;

namespace TicketBooking.Worker.Services;

/// <summary>
/// HTTP client chỉ đọc truy vấn tồn kho sự kiện hiện tại từ TicketBooking.Api.
/// Worker không gọi API để cập nhật trạng thái mà phát sự kiện qua RabbitMQ Topic Exchange (Chapter 07).
/// </summary>
public sealed class BookingApiReadClient
{
    private readonly HttpClient _http;

    public BookingApiReadClient(HttpClient http)
    {
        _http = http;
    }

    public async Task<int?> GetAvailableTicketsAsync(
        int eventId,
        CancellationToken cancellationToken)
    {
        var response = await _http.GetAsync($"/events/{eventId}", cancellationToken);
        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            return null;
        }

        response.EnsureSuccessStatusCode();
        var summary = await response.Content.ReadFromJsonAsync<EventAvailabilitySnapshot>(cancellationToken);
        return summary?.AvailableTickets;
    }

    private sealed record EventAvailabilitySnapshot(int Id, int AvailableTickets);
}
