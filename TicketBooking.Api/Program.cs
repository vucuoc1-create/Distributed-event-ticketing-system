using Microsoft.AspNetCore.SignalR;
using TicketBooking.Api.GraphQL;
using TicketBooking.Api.Hubs;
using TicketBooking.Api.Models;

var builder = WebApplication.CreateBuilder(args);

// Đăng ký dịch vụ SignalR (Chapter 03) và bộ thực thi GraphQL (Chapter 04)
builder.Services.AddSignalR();
builder.Services.AddSingleton<TicketGraphqlExecutor>();

var app = builder.Build();

// Dữ liệu mẫu lưu trữ trong bộ nhớ (In-Memory Data Store)
var events = new List<EventDto>
{
    new(
        Id: 1,
        Title: "Nhạc hội Mùa Xuân 2026",
        Description: "Đêm nhạc giao lưu sinh viên và nghệ sĩ trẻ",
        Location: "Trung tâm Hội nghị Quốc gia, Hà Nội",
        EventDate: DateTimeOffset.UtcNow.AddDays(15),
        TotalTickets: 500,
        AvailableTickets: 120,
        TicketPrice: 250000m
    ),
    new(
        Id: 2,
        Title: "Hội thảo Công nghệ Ứng dụng Phân tán & Cloud",
        Description: "Chuyên đề kiến trúc Microservices, SignalR, GraphQL, RabbitMQ và .NET 10",
        Location: "Hội trường A - Đại học Quốc Gia, TP. Hồ Chí Minh",
        EventDate: DateTimeOffset.UtcNow.AddDays(30),
        TotalTickets: 200,
        AvailableTickets: 45,
        TicketPrice: 150000m
    ),
    new(
        Id: 3,
        Title: "Giải đấu Thể thao Điện tử Sinh viên",
        Description: "Chung kết toàn quốc các đội tuyển đại học",
        Location: "Nhà thi đấu Quân khu 7, TP. Hồ Chí Minh",
        EventDate: DateTimeOffset.UtcNow.AddDays(7),
        TotalTickets: 300,
        AvailableTickets: 0,
        TicketPrice: 80000m
    )
};

var bookings = new List<BookingDto>();
var stateLock = new object();

// Endpoint kiểm tra sức khỏe và thông tin dịch vụ
app.MapGet("/", () => Results.Ok(new
{
    service = "TicketBooking.Api",
    status = "running",
    version = "1.0.0",
    chapter = "Chapter 04 - Client APIs: REST, SignalR & GraphQL",
    signalRHub = "/hubs/tickets",
    graphqlEndpoint = "/graphql",
    graphqlSchemaEndpoint = "/graphql/schema",
    timestamp = DateTimeOffset.UtcNow
}));

// -------------------------------------------------------------
// RESTful API Endpoints (Chapter 02 & Đề tài 03)
// -------------------------------------------------------------
app.MapGet("/events", GetAllEvents);
app.MapGet("/api/events", GetAllEvents);

app.MapGet("/events/{id:int}", GetEventById);
app.MapGet("/api/events/{id:int}", GetEventById);

app.MapPost("/bookings", (CreateBookingRequest request, IHubContext<TicketHub> hubContext) =>
    HandleCreateBooking(request, hubContext, "/bookings"));
app.MapPost("/api/bookings", (CreateBookingRequest request, IHubContext<TicketHub> hubContext) =>
    HandleCreateBooking(request, hubContext, "/api/bookings"));

app.MapGet("/bookings/{id:guid}", GetBookingById);
app.MapGet("/api/bookings/{id:guid}", GetBookingById);

app.MapGet("/users/{userId}/bookings", GetUserBookings);
app.MapGet("/api/users/{userId}/bookings", GetUserBookings);

// -------------------------------------------------------------
// SignalR Hub Endpoints (Chapter 03)
// -------------------------------------------------------------
app.MapHub<TicketHub>("/hubs/tickets");
app.MapHub<TicketHub>("/hubs/bookings");

// -------------------------------------------------------------
// GraphQL Endpoints (Chapter 04)
// Điểm cuối duy nhất POST /graphql phục vụ truy vấn linh hoạt theo trường
// -------------------------------------------------------------
app.MapGet("/graphql/schema", () => Results.Text(TicketGraphqlExecutor.SchemaSdl, "text/plain"));

app.MapPost("/graphql", (GraphqlRequest request, TicketGraphqlExecutor executor) =>
{
    List<EventDto> eventsSnapshot;
    List<BookingDto> bookingsSnapshot;

    lock (stateLock)
    {
        eventsSnapshot = events.ToList();
        bookingsSnapshot = bookings.ToList();
    }

    var response = executor.Execute(request.Query, eventsSnapshot, bookingsSnapshot);

    if (response.HasErrors)
    {
        app.Logger.LogWarning("GraphQL query failed: Errors={Errors}", string.Join(" | ", response.Errors!));
        return Results.BadRequest(response);
    }

    app.Logger.LogInformation("GraphQL query executed successfully.");
    return Results.Ok(response);
});

app.Run();

// -------------------------------------------------------------
// Các hàm xử lý nghiệp vụ REST API
// -------------------------------------------------------------
IResult GetAllEvents()
{
    lock (stateLock)
    {
        return Results.Ok(events.ToList());
    }
}

IResult GetEventById(int id)
{
    lock (stateLock)
    {
        var ev = events.FirstOrDefault(e => e.Id == id);
        return ev is null
            ? Results.NotFound(new ApiError("EVENT_NOT_FOUND", $"Không tìm thấy sự kiện với mã ID = {id}."))
            : Results.Ok(ev);
    }
}

IResult GetBookingById(Guid id)
{
    lock (stateLock)
    {
        var booking = bookings.FirstOrDefault(b => b.Id == id);
        return booking is null
            ? Results.NotFound(new ApiError("BOOKING_NOT_FOUND", $"Không tìm thấy yêu cầu đặt vé với mã {id}."))
            : Results.Ok(booking);
    }
}

IResult GetUserBookings(string userId)
{
    lock (stateLock)
    {
        var userBookings = bookings
            .Where(b => string.Equals(b.UserId, userId, StringComparison.OrdinalIgnoreCase))
            .ToList();
        return Results.Ok(userBookings);
    }
}

IResult HandleCreateBooking(CreateBookingRequest request, IHubContext<TicketHub> hubContext, string baseRoute)
{
    if (string.IsNullOrWhiteSpace(request.UserId))
    {
        return Results.BadRequest(new ApiError("INVALID_USER", "Mã người dùng (UserId) không được để trống."));
    }

    if (request.Quantity <= 0)
    {
        return Results.BadRequest(new ApiError("INVALID_QUANTITY", "Số lượng vé đặt phải lớn hơn 0."));
    }

    BookingDto booking;
    var now = DateTimeOffset.UtcNow;

    lock (stateLock)
    {
        var ev = events.FirstOrDefault(e => e.Id == request.EventId);
        if (ev is null)
        {
            return Results.NotFound(new ApiError("EVENT_NOT_FOUND", $"Không tìm thấy sự kiện với mã ID = {request.EventId}."));
        }

        if (request.Quantity > ev.AvailableTickets)
        {
            return Results.BadRequest(new ApiError(
                "INSUFFICIENT_TICKETS",
                $"Số vé còn lại không đủ (còn lại: {ev.AvailableTickets}, yêu cầu: {request.Quantity})."));
        }

        // Tạo yêu cầu đặt vé với trạng thái ban đầu là "Pending" (Chức năng 3)
        booking = new BookingDto(
            Id: Guid.NewGuid(),
            EventId: ev.Id,
            EventTitle: ev.Title,
            UserId: request.UserId.Trim(),
            Quantity: request.Quantity,
            TotalPrice: request.Quantity * ev.TicketPrice,
            Status: "Pending",
            CreatedAt: now,
            UpdatedAt: now
        );

        bookings.Add(booking);
    }

    app.Logger.LogInformation(
        "Đã tiếp nhận yêu cầu đặt vé: BookingId={BookingId}, EventId={EventId}, UserId={UserId}, Status=Pending",
        booking.Id, booking.EventId, booking.UserId);

    // Kích hoạt tác vụ nền mô phỏng xử lý bất đồng bộ và đẩy thông báo qua SignalR (Chapter 03)
    _ = SimulateBookingProcessingAsync(booking.Id, events, bookings, stateLock, hubContext, app.Logger);

    return Results.Created($"{baseRoute}/{booking.Id}", booking);
}

// -------------------------------------------------------------
// Tác vụ nền mô phỏng xử lý bất đồng bộ (Chapter 03 & Đề tài 03)
// Quá trình: Pending -> Processing -> Confirmed / Rejected
// -------------------------------------------------------------
static async Task SimulateBookingProcessingAsync(
    Guid bookingId,
    List<EventDto> events,
    List<BookingDto> bookings,
    object stateLock,
    IHubContext<TicketHub> hubContext,
    ILogger logger)
{
    // Bước 1: Mô phỏng thời gian đưa vào hàng đợi và bắt đầu kiểm tra vé (1.5 giây)
    await Task.Delay(TimeSpan.FromSeconds(1.5));
    await UpdateBookingStatusAsync(
        bookingId,
        newStatus: "Processing",
        message: "Hệ thống đang tiến hành kiểm tra số lượng vé và xử lý thanh toán...",
        bookings, stateLock, hubContext, logger);

    // Bước 2: Mô phỏng xử lý kiểm tra vé và ghi nhận kết quả (2.5 giây)
    await Task.Delay(TimeSpan.FromSeconds(2.5));

    string finalStatus = "Rejected";
    string finalMessage = "Đặt vé không thành công do vé đã được đặt hết.";

    lock (stateLock)
    {
        var bIndex = bookings.FindIndex(b => b.Id == bookingId);
        if (bIndex >= 0)
        {
            var targetBooking = bookings[bIndex];
            var evIndex = events.FindIndex(e => e.Id == targetBooking.EventId);
            if (evIndex >= 0)
            {
                var ev = events[evIndex];
                if (ev.AvailableTickets >= targetBooking.Quantity)
                {
                    // Trừ số vé còn lại của sự kiện khi đặt vé thành công (Chức năng 6)
                    events[evIndex] = ev with
                    {
                        AvailableTickets = ev.AvailableTickets - targetBooking.Quantity
                    };
                    finalStatus = "Confirmed";
                    finalMessage = $"Đặt vé thành công! Đã xác nhận {targetBooking.Quantity} vé cho sự kiện '{ev.Title}'.";
                }
            }
        }
    }

    await UpdateBookingStatusAsync(
        bookingId,
        newStatus: finalStatus,
        message: finalMessage,
        bookings, stateLock, hubContext, logger);
}

// -------------------------------------------------------------
// Cập nhật trạng thái và đẩy thông điệp SignalR tới đúng Group
// -------------------------------------------------------------
static async Task UpdateBookingStatusAsync(
    Guid bookingId,
    string newStatus,
    string message,
    List<BookingDto> bookings,
    object stateLock,
    IHubContext<TicketHub> hubContext,
    ILogger logger)
{
    BookingDto? updatedBooking = null;
    var now = DateTimeOffset.UtcNow;

    lock (stateLock)
    {
        var index = bookings.FindIndex(b => b.Id == bookingId);
        if (index >= 0)
        {
            updatedBooking = bookings[index] with
            {
                Status = newStatus,
                UpdatedAt = now
            };
            bookings[index] = updatedBooking;
        }
    }

    if (updatedBooking is null) return;

    logger.LogInformation(
        "Cập nhật trạng thái Booking {BookingId}: Status={Status}, Message={Message}",
        bookingId, newStatus, message);

    var statusMessage = new BookingStatusMessage(
        BookingId: updatedBooking.Id,
        Status: updatedBooking.Status,
        Message: message,
        UpdatedAt: updatedBooking.UpdatedAt
    );

    // Đẩy thông báo thời gian thực chỉ tới Client đang theo dõi bookingId này qua SignalR Group
    var groupName = BookingGroups.ForBooking(bookingId);
    await hubContext.Clients.Group(groupName).SendAsync("BookingStatusChanged", statusMessage);
}
