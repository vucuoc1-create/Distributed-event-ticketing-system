using System.Text.RegularExpressions;
using TicketBooking.Api.Models;

namespace TicketBooking.Api.GraphQL;

/// <summary>
/// Bộ thực thi truy vấn GraphQL cho hệ thống đặt vé sự kiện (Chapter 04).
/// Hỗ trợ:
/// - Lựa chọn trường linh hoạt (Field Selection) để tránh Over-fetching.
/// - Truy vấn lồng nhau (Nested Relations: events -> bookings) để tránh Under-fetching.
/// - Tham số lọc trực tiếp (Arguments: event(id: 1), bookings(userId: "...")).
/// - Kiểm tra hợp lệ theo lược đồ (Schema Validation) và phản hồi lỗi chuẩn GraphQL.
/// </summary>
public sealed class TicketGraphqlExecutor
{
    public const string SchemaSdl = """
        type Event {
          id: ID!
          title: String!
          description: String
          location: String
          eventDate: String!
          totalTickets: Int!
          availableTickets: Int!
          ticketPrice: Float!
          bookingCount: Int!
          bookings: [Booking!]!
        }

        type Booking {
          id: ID!
          eventId: Int!
          eventTitle: String!
          userId: String!
          quantity: Int!
          totalPrice: Float!
          status: String!
          createdAt: String!
          updatedAt: String!
        }

        type Query {
          events: [Event!]!
          event(id: ID!): Event
          bookings(userId: String): [Booking!]!
        }
        """;

    private static readonly HashSet<string> SupportedEventFields = new(StringComparer.Ordinal)
    {
        "id",
        "title",
        "description",
        "location",
        "eventDate",
        "totalTickets",
        "availableTickets",
        "ticketPrice",
        "bookingCount",
        "bookings"
    };

    private static readonly HashSet<string> SupportedBookingFields = new(StringComparer.Ordinal)
    {
        "id",
        "eventId",
        "eventTitle",
        "userId",
        "quantity",
        "totalPrice",
        "status",
        "createdAt",
        "updatedAt"
    };

    private static readonly Regex RootQueryRegex = new(
        @"^(?:query(?:\s+[A-Za-z_][A-Za-z0-9_]*)?\s*)?\{\s*(?<rootField>[A-Za-z_][A-Za-z0-9_]*)\s*(?:\(\s*(?<args>[^)]*)\s*\))?\s*\{(?<body>[\s\S]*)\}\s*\}$",
        RegexOptions.Compiled);

    public GraphqlResponse Execute(
        string? query,
        IReadOnlyList<EventDto> events,
        IReadOnlyList<BookingDto> bookings)
    {
        if (string.IsNullOrWhiteSpace(query))
        {
            return GraphqlResponse.FromError("Truy vấn GraphQL không được để trống.");
        }

        var normalized = NormalizeWhitespace(query);
        var rootMatch = RootQueryRegex.Match(normalized);
        if (!rootMatch.Success)
        {
            return GraphqlResponse.FromError(
                "Cú pháp truy vấn chưa hợp lệ. Ví dụ hợp lệ: query { events { id title availableTickets } }.");
        }

        var rootField = rootMatch.Groups["rootField"].Value;
        var argsText = rootMatch.Groups["args"].Value;
        var bodyText = rootMatch.Groups["body"].Value;

        return rootField switch
        {
            "events" => ExecuteEventsQuery(argsText, bodyText, events, bookings),
            "event" => ExecuteSingleEventQuery(argsText, bodyText, events, bookings),
            "bookings" => ExecuteBookingsQuery(argsText, bodyText, bookings),
            _ => GraphqlResponse.FromError(
                $"Truy vấn gốc '{rootField}' không được hỗ trợ trong lược đồ. Các truy vấn hợp lệ: events, event, bookings.")
        };
    }

    private static GraphqlResponse ExecuteEventsQuery(
        string argsText,
        string bodyText,
        IReadOnlyList<EventDto> events,
        IReadOnlyList<BookingDto> bookings)
    {
        if (!string.IsNullOrWhiteSpace(argsText))
        {
            return GraphqlResponse.FromError("Truy vấn 'events' không nhận tham số. Dùng 'event(id: <số>)' để lọc theo mã sự kiện.");
        }

        if (!TryParseSelectionSet(bodyText, out var fields, out var error))
        {
            return GraphqlResponse.FromError(error!);
        }

        if (fields.Count == 0)
        {
            return GraphqlResponse.FromError("Cần chỉ định ít nhất một trường trong truy vấn 'events'.");
        }

        var validationError = ValidateEventFields(fields);
        if (validationError is not null)
        {
            return GraphqlResponse.FromError(validationError);
        }

        var bookingsByEvent = bookings
            .GroupBy(b => b.EventId)
            .ToDictionary(g => g.Key, g => (IReadOnlyList<BookingDto>)g.ToList());

        var shapedEvents = events
            .Select(ev => ShapeEvent(ev, fields, bookingsByEvent))
            .ToArray();

        return GraphqlResponse.FromData(new Dictionary<string, object?>
        {
            ["events"] = shapedEvents
        });
    }

    private static GraphqlResponse ExecuteSingleEventQuery(
        string argsText,
        string bodyText,
        IReadOnlyList<EventDto> events,
        IReadOnlyList<BookingDto> bookings)
    {
        var args = ParseArguments(argsText);
        if (!args.TryGetValue("id", out var idRaw) || !int.TryParse(idRaw, out var eventId))
        {
            return GraphqlResponse.FromError("Truy vấn 'event' yêu cầu tham số số nguyên 'id', ví dụ: event(id: 1).");
        }

        if (!TryParseSelectionSet(bodyText, out var fields, out var error))
        {
            return GraphqlResponse.FromError(error!);
        }

        if (fields.Count == 0)
        {
            return GraphqlResponse.FromError("Cần chỉ định ít nhất một trường trong truy vấn 'event'.");
        }

        var validationError = ValidateEventFields(fields);
        if (validationError is not null)
        {
            return GraphqlResponse.FromError(validationError);
        }

        var targetEvent = events.FirstOrDefault(e => e.Id == eventId);
        if (targetEvent is null)
        {
            return GraphqlResponse.FromData(new Dictionary<string, object?>
            {
                ["event"] = null
            });
        }

        var bookingsByEvent = new Dictionary<int, IReadOnlyList<BookingDto>>
        {
            [eventId] = bookings.Where(b => b.EventId == eventId).ToList()
        };

        return GraphqlResponse.FromData(new Dictionary<string, object?>
        {
            ["event"] = ShapeEvent(targetEvent, fields, bookingsByEvent)
        });
    }

    private static GraphqlResponse ExecuteBookingsQuery(
        string argsText,
        string bodyText,
        IReadOnlyList<BookingDto> bookings)
    {
        var args = ParseArguments(argsText);
        string? userIdFilter = null;
        if (args.Count > 0)
        {
            if (!args.TryGetValue("userId", out userIdFilter) || args.Count > 1)
            {
                return GraphqlResponse.FromError("Truy vấn 'bookings' chỉ hỗ trợ tham số tùy chọn 'userId', ví dụ: bookings(userId: \"USER_SV001\").");
            }
        }

        if (!TryParseSelectionSet(bodyText, out var fields, out var error))
        {
            return GraphqlResponse.FromError(error!);
        }

        if (fields.Count == 0)
        {
            return GraphqlResponse.FromError("Cần chỉ định ít nhất một trường trong truy vấn 'bookings'.");
        }

        var validationError = ValidateBookingFields(fields, isNested: false);
        if (validationError is not null)
        {
            return GraphqlResponse.FromError(validationError);
        }

        IEnumerable<BookingDto> queryable = bookings;
        if (!string.IsNullOrWhiteSpace(userIdFilter))
        {
            queryable = queryable.Where(b => string.Equals(b.UserId, userIdFilter, StringComparison.OrdinalIgnoreCase));
        }

        var shapedBookings = queryable
            .Select(b => ShapeBooking(b, fields))
            .ToArray();

        return GraphqlResponse.FromData(new Dictionary<string, object?>
        {
            ["bookings"] = shapedBookings
        });
    }

    private static string? ValidateEventFields(IReadOnlyList<SelectedField> fields)
    {
        var unsupported = fields
            .Where(f => !SupportedEventFields.Contains(f.Name))
            .Select(f => f.Name)
            .ToArray();

        if (unsupported.Length > 0)
        {
            return $"Trường không được hỗ trợ trên kiểu 'Event': {string.Join(", ", unsupported)}. " +
                   $"Các trường hợp lệ: {string.Join(", ", SupportedEventFields)}.";
        }

        var bookingsField = fields.FirstOrDefault(f => f.Name == "bookings");
        if (bookingsField is not null)
        {
            if (bookingsField.SubFields is null || bookingsField.SubFields.Count == 0)
            {
                return "Trường quan hệ 'bookings' trên 'Event' phải chọn các trường con, ví dụ: bookings { id userId quantity status }.";
            }

            return ValidateBookingFields(bookingsField.SubFields, isNested: true);
        }

        var invalidNesting = fields
            .FirstOrDefault(f => f.Name != "bookings" && f.SubFields is not null);
        if (invalidNesting is not null)
        {
            return $"Trường vô hướng '{invalidNesting.Name}' trên 'Event' không hỗ trợ truy vấn lồng.";
        }

        return null;
    }

    private static string? ValidateBookingFields(IReadOnlyList<SelectedField> fields, bool isNested)
    {
        var unsupported = fields
            .Where(f => !SupportedBookingFields.Contains(f.Name))
            .Select(f => f.Name)
            .ToArray();

        if (unsupported.Length > 0)
        {
            var context = isNested ? "kiểu lồng 'Booking'" : "kiểu 'Booking'";
            return $"Trường không được hỗ trợ trên {context}: {string.Join(", ", unsupported)}. " +
                   $"Các trường hợp lệ: {string.Join(", ", SupportedBookingFields)}.";
        }

        var invalidNesting = fields.FirstOrDefault(f => f.SubFields is not null);
        if (invalidNesting is not null)
        {
            return $"Trường vô hướng '{invalidNesting.Name}' trên 'Booking' không hỗ trợ truy vấn lồng.";
        }

        return null;
    }

    private static Dictionary<string, object?> ShapeEvent(
        EventDto ev,
        IReadOnlyList<SelectedField> fields,
        IReadOnlyDictionary<int, IReadOnlyList<BookingDto>> bookingsByEvent)
    {
        var eventBookings = bookingsByEvent.TryGetValue(ev.Id, out var list)
            ? list
            : [];

        var shaped = new Dictionary<string, object?>();
        foreach (var field in fields)
        {
            shaped[field.Name] = field.Name switch
            {
                "id" => ev.Id,
                "title" => ev.Title,
                "description" => ev.Description,
                "location" => ev.Location,
                "eventDate" => ev.EventDate.ToString("O"),
                "totalTickets" => ev.TotalTickets,
                "availableTickets" => ev.AvailableTickets,
                "ticketPrice" => ev.TicketPrice,
                "bookingCount" => eventBookings.Count,
                "bookings" => eventBookings
                    .Select(b => ShapeBooking(b, field.SubFields!))
                    .ToArray(),
                _ => null
            };
        }

        return shaped;
    }

    private static Dictionary<string, object?> ShapeBooking(
        BookingDto booking,
        IReadOnlyList<SelectedField> fields)
    {
        var shaped = new Dictionary<string, object?>();
        foreach (var field in fields)
        {
            shaped[field.Name] = field.Name switch
            {
                "id" => booking.Id,
                "eventId" => booking.EventId,
                "eventTitle" => booking.EventTitle,
                "userId" => booking.UserId,
                "quantity" => booking.Quantity,
                "totalPrice" => booking.TotalPrice,
                "status" => booking.Status,
                "createdAt" => booking.CreatedAt.ToString("O"),
                "updatedAt" => booking.UpdatedAt.ToString("O"),
                _ => null
            };
        }

        return shaped;
    }

    private static string NormalizeWhitespace(string query)
    {
        // Thay dấu phẩy và nhiều khoảng trắng/xuống dòng bằng một dấu cách để hỗ trợ cả cú pháp có hoặc không có dấu phẩy
        var cleaned = query.Replace(',', ' ');
        return Regex.Replace(cleaned, @"\s+", " ").Trim();
    }

    private static Dictionary<string, string> ParseArguments(string argsText)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        if (string.IsNullOrWhiteSpace(argsText))
        {
            return result;
        }

        foreach (Match match in Regex.Matches(argsText, @"(?<key>[A-Za-z_][A-Za-z0-9_]*)\s*:\s*(?:""(?<strVal>[^""]*)""|(?<rawVal>[^\s,)]+))"))
        {
            var key = match.Groups["key"].Value;
            var value = match.Groups["strVal"].Success
                ? match.Groups["strVal"].Value
                : match.Groups["rawVal"].Value;
            result[key] = value;
        }

        return result;
    }

    private static bool TryParseSelectionSet(
        string body,
        out List<SelectedField> fields,
        out string? error)
    {
        fields = [];
        error = null;

        var seen = new HashSet<string>(StringComparer.Ordinal);
        int i = 0;
        int len = body.Length;

        while (i < len)
        {
            while (i < len && char.IsWhiteSpace(body[i])) i++;
            if (i >= len) break;

            int start = i;
            while (i < len && (char.IsLetterOrDigit(body[i]) || body[i] == '_')) i++;

            if (i == start)
            {
                error = $"Ký tự không hợp lệ gần '{body[i]}' trong danh sách trường GraphQL.";
                return false;
            }

            var fieldName = body[start..i];

            while (i < len && char.IsWhiteSpace(body[i])) i++;

            List<SelectedField>? subFields = null;
            if (i < len && body[i] == '{')
            {
                i++; // bỏ qua '{'
                int depth = 1;
                int subStart = i;
                while (i < len && depth > 0)
                {
                    if (body[i] == '{') depth++;
                    else if (body[i] == '}') depth--;
                    i++;
                }

                if (depth != 0)
                {
                    error = $"Thiếu dấu đóng ngoặc '}}' cho trường '{fieldName}'.";
                    return false;
                }

                var subBody = body[subStart..(i - 1)];
                if (!TryParseSelectionSet(subBody, out subFields, out error))
                {
                    return false;
                }
            }

            if (seen.Add(fieldName))
            {
                fields.Add(new SelectedField(fieldName, subFields));
            }
        }

        return true;
    }

    private sealed record SelectedField(string Name, List<SelectedField>? SubFields);
}

