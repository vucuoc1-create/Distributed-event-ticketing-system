using System.Collections.Concurrent;
using TicketBooking.Api.Models;

var builder = WebApplication.CreateBuilder(args);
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
        Description: "Chuyên đề kiến trúc Microservices, RabbitMQ và .NET 10",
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

var bookings = new ConcurrentBag<BookingDto>();

// Health check endpoint
app.MapGet("/", () => Results.Ok(new
{
    service = "TicketBooking.Api",
    status = "running",
    version = "1.0.0",
    timestamp = DateTimeOffset.UtcNow
}));

// 1. GET /events: Tra cứu danh sách sự kiện và số vé còn lại
app.MapGet("/events", () => Results.Ok(events));
app.MapGet("/api/events", () => Results.Ok(events));

// 2. GET /events/{id}: Tra cứu chi tiết sự kiện
app.MapGet("/events/{id:int}", (int id) =>
{
    var ev = events.FirstOrDefault(e => e.Id == id);
    return ev is null
        ? Results.NotFound(new ApiError("EVENT_NOT_FOUND", $"Không tìm thấy sự kiện với mã ID = {id}."))
        : Results.Ok(ev);
});
app.MapGet("/api/events/{id:int}", (int id) =>
{
    var ev = events.FirstOrDefault(e => e.Id == id);
    return ev is null
        ? Results.NotFound(new ApiError("EVENT_NOT_FOUND", $"Không tìm thấy sự kiện với mã ID = {id}."))
        : Results.Ok(ev);
});

// 3. POST /bookings: Gửi yêu cầu đặt vé (Khởi tạo trạng thái Pending)
app.MapPost("/bookings", (CreateBookingRequest request) =>
{
    if (string.IsNullOrWhiteSpace(request.UserId))
    {
        return Results.BadRequest(new ApiError("INVALID_USER", "Mã người dùng (UserId) không được để trống."));
    }

    if (request.Quantity <= 0)
    {
        return Results.BadRequest(new ApiError("INVALID_QUANTITY", "Số lượng vé đặt phải lớn hơn 0."));
    }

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

    var booking = new BookingDto(
        Id: Guid.NewGuid(),
        EventId: ev.Id,
        EventTitle: ev.Title,
        UserId: request.UserId.Trim(),
        Quantity: request.Quantity,
        TotalPrice: request.Quantity * ev.TicketPrice,
        Status: "Pending",
        CreatedAt: DateTimeOffset.UtcNow
    );

    bookings.Add(booking);

    app.Logger.LogInformation(
        "Tạo yêu cầu đặt vé: BookingId={BookingId}, EventId={EventId}, UserId={UserId}, Quantity={Quantity}, Status={Status}",
        booking.Id, booking.EventId, booking.UserId, booking.Quantity, booking.Status);

    return Results.Created($"/bookings/{booking.Id}", booking);
});
app.MapPost("/api/bookings", (CreateBookingRequest request) =>
{
    if (string.IsNullOrWhiteSpace(request.UserId))
    {
        return Results.BadRequest(new ApiError("INVALID_USER", "Mã người dùng (UserId) không được để trống."));
    }

    if (request.Quantity <= 0)
    {
        return Results.BadRequest(new ApiError("INVALID_QUANTITY", "Số lượng vé đặt phải lớn hơn 0."));
    }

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

    var booking = new BookingDto(
        Id: Guid.NewGuid(),
        EventId: ev.Id,
        EventTitle: ev.Title,
        UserId: request.UserId.Trim(),
        Quantity: request.Quantity,
        TotalPrice: request.Quantity * ev.TicketPrice,
        Status: "Pending",
        CreatedAt: DateTimeOffset.UtcNow
    );

    bookings.Add(booking);

    return Results.Created($"/api/bookings/{booking.Id}", booking);
});

// 4. GET /bookings/{id}: Tra cứu trạng thái yêu cầu đặt vé
app.MapGet("/bookings/{id:guid}", (Guid id) =>
{
    var booking = bookings.FirstOrDefault(b => b.Id == id);
    return booking is null
        ? Results.NotFound(new ApiError("BOOKING_NOT_FOUND", $"Không tìm thấy yêu cầu đặt vé với mã {id}."))
        : Results.Ok(booking);
});
app.MapGet("/api/bookings/{id:guid}", (Guid id) =>
{
    var booking = bookings.FirstOrDefault(b => b.Id == id);
    return booking is null
        ? Results.NotFound(new ApiError("BOOKING_NOT_FOUND", $"Không tìm thấy yêu cầu đặt vé với mã {id}."))
        : Results.Ok(booking);
});

// 5. GET /users/{userId}/bookings: Tra cứu danh sách vé của một người dùng
app.MapGet("/users/{userId}/bookings", (string userId) =>
{
    var userBookings = bookings.Where(b => string.Equals(b.UserId, userId, StringComparison.OrdinalIgnoreCase)).ToList();
    return Results.Ok(userBookings);
});
app.MapGet("/api/users/{userId}/bookings", (string userId) =>
{
    var userBookings = bookings.Where(b => string.Equals(b.UserId, userId, StringComparison.OrdinalIgnoreCase)).ToList();
    return Results.Ok(userBookings);
});

app.Run();
