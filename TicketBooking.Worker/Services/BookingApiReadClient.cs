using System.Net;
using System.Net.Http.Json;
using TicketBooking.Messaging.Observability;

namespace TicketBooking.Worker.Services;

/// <summary>
/// HTTP client chỉ đọc truy vấn tồn kho sự kiện hiện tại từ TicketBooking.Api.
/// Được cấu hình kèm Timeout và Retry (exponential backoff + jitter) ở DI (Chapter 08).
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
        string? correlationId,
        CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, $"/events/{eventId}");
        if (!string.IsNullOrWhiteSpace(correlationId))
        {
            request.Headers.TryAddWithoutValidation(CorrelationIdExtensions.HeaderName, correlationId);
        }

        using var response = await _http.SendAsync(request, cancellationToken);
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
