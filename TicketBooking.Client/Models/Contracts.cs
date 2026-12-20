using System.Text.Json;

namespace TicketBooking.Client.Models;

public sealed record EventDto(
    int Id,
    string Title,
    string Description,
    string Location,
    DateTimeOffset EventDate,
    int TotalTickets,
    int AvailableTickets,
    decimal TicketPrice
);

public sealed record CreateBookingRequest(
    int EventId,
    string UserId,
    int Quantity,
    int Priority = 1
);

public sealed record BookingDto(
    Guid Id,
    int EventId,
    string EventTitle,
    string UserId,
    int Quantity,
    decimal TotalPrice,
    string Status,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt
);

public sealed record BookingStatusMessage(
    Guid BookingId,
    string Status,
    string Message,
    DateTimeOffset UpdatedAt
);

public sealed record GraphqlRequest(
    string Query
);

public sealed record GraphqlResponse(
    JsonElement? Data,
    string[]? Errors
);

public sealed record ApiError(
    string Code,
    string Message
);
