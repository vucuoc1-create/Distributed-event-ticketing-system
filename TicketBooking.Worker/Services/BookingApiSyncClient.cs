using System.Net;
using System.Net.Http.Json;
using TicketBooking.Contracts.Internal;

namespace TicketBooking.Worker.Services;

/// <summary>
/// HTTP client nội bộ đồng bộ trạng thái xử lý từ Worker về TicketBooking.Api.
/// </summary>
public sealed class BookingApiSyncClient
{
    private readonly HttpClient _http;

    public BookingApiSyncClient(HttpClient http)
    {
        _http = http;
    }

    public async Task<bool> MarkProcessingAsync(
        Guid bookingId,
        string message,
        CancellationToken cancellationToken)
    {
        var response = await _http.PostAsJsonAsync(
            $"/internal/bookings/{bookingId}/processing",
            new UpdateBookingProcessingRequest(message),
            cancellationToken);

        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            return false;
        }

        response.EnsureSuccessStatusCode();
        return true;
    }

    public async Task<BookingProcessingContextResponse?> GetProcessingContextAsync(
        Guid bookingId,
        CancellationToken cancellationToken)
    {
        var response = await _http.GetAsync($"/internal/bookings/{bookingId}/context", cancellationToken);
        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            return null;
        }

        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<BookingProcessingContextResponse>(cancellationToken);
    }

    public async Task<bool> CompleteBookingAsync(
        Guid bookingId,
        bool isConfirmed,
        string message,
        CancellationToken cancellationToken)
    {
        var response = await _http.PostAsJsonAsync(
            $"/internal/bookings/{bookingId}/complete",
            new CompleteBookingRequest(isConfirmed, message),
            cancellationToken);

        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            return false;
        }

        response.EnsureSuccessStatusCode();
        return true;
    }
}
