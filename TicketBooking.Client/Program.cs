using System.Net;
using System.Net.Http.Json;
using TicketBooking.Client.Models;

var apiBaseUrl = Environment.GetEnvironmentVariable("API_BASE_URL")
    ?? (args.Length > 0 ? args[0] : "http://localhost:5000");

Console.WriteLine("==================================================================");
Console.WriteLine("        HỆ THỐNG ĐẶT VÉ SỰ KIỆN PHÂN TÁN - CONSOLE CLIENT         ");
Console.WriteLine("==================================================================");
Console.WriteLine($"Kết nối tới Ticket API tại: {apiBaseUrl}\n");

using var http = new HttpClient
{
    BaseAddress = new Uri(apiBaseUrl)
};

try
{
    // 1. Kiểm tra trạng thái máy chủ API
    Console.WriteLine("[1] Kiểm tra kết nối dịch vụ (GET /)...");
    var healthResp = await http.GetAsync("/");
    if (!healthResp.IsSuccessStatusCode)
    {
        Console.WriteLine($" -> Không thể kết nối tới API. HTTP Status: {healthResp.StatusCode}");
        return;
    }
    var healthInfo = await healthResp.Content.ReadAsStringAsync();
    Console.WriteLine($" -> API hoạt động bình thường: {healthInfo}\n");

    // 2. Tra cứu danh sách sự kiện và số vé còn lại (Chức năng 1)
    Console.WriteLine("[2] Tra cứu danh sách sự kiện và số vé còn lại (GET /events)...");
    var events = await http.GetFromJsonAsync<List<EventDto>>("/events");
    if (events == null || events.Count == 0)
    {
        Console.WriteLine(" -> Chưa có sự kiện nào trong hệ thống.\n");
        return;
    }

    foreach (var ev in events)
    {
        Console.WriteLine($" -> [{ev.Id}] {ev.Title}");
        Console.WriteLine($"    Địa điểm: {ev.Location} | Ngày: {ev.EventDate:dd/MM/yyyy HH:mm}");
        Console.WriteLine($"    Giá vé: {ev.TicketPrice:N0} VND | Vé còn lại: {ev.AvailableTickets}/{ev.TotalTickets}");
    }
    Console.WriteLine();

    // 3. Tra cứu chi tiết sự kiện theo ID
    var targetEvent = events.First();
    Console.WriteLine($"[3] Xem chi tiết sự kiện ID = {targetEvent.Id} (GET /events/{targetEvent.Id})...");
    var eventDetail = await http.GetFromJsonAsync<EventDto>($"/events/{targetEvent.Id}");
    if (eventDetail != null)
    {
        Console.WriteLine($" -> Tên sự kiện: {eventDetail.Title}");
        Console.WriteLine($" -> Mô tả: {eventDetail.Description}");
        Console.WriteLine($" -> Giá vé: {eventDetail.TicketPrice:N0} VND | Vé còn lại: {eventDetail.AvailableTickets}\n");
    }

    // 4. Gửi yêu cầu đặt vé (Chức năng 2 & 3: POST /bookings)
    var currentUserId = "USER_SV001";
    var bookQuantity = 2;
    Console.WriteLine($"[4] Gửi yêu cầu đặt vé (POST /bookings)...");
    Console.WriteLine($" -> Người đặt: {currentUserId} | Mã sự kiện: {targetEvent.Id} | Số lượng: {bookQuantity}");

    var bookingRequest = new CreateBookingRequest(
        EventId: targetEvent.Id,
        UserId: currentUserId,
        Quantity: bookQuantity
    );

    var createResponse = await http.PostAsJsonAsync("/bookings", bookingRequest);
    BookingDto? createdBooking = null;

    if (createResponse.StatusCode == HttpStatusCode.Created)
    {
        createdBooking = await createResponse.Content.ReadFromJsonAsync<BookingDto>();
        Console.WriteLine(" -> Đặt vé thành công (201 Created)!");
        Console.WriteLine($"    Mã Booking ID: {createdBooking?.Id}");
        Console.WriteLine($"    Sự kiện: {createdBooking?.EventTitle}");
        Console.WriteLine($"    Tổng tiền: {createdBooking?.TotalPrice:N0} VND");
        Console.WriteLine($"    Trạng thái xử lý: [{createdBooking?.Status}] (Chờ xử lý bất đồng bộ)");
        Console.WriteLine($"    Header Location: {createResponse.Headers.Location}\n");
    }
    else
    {
        await PrintApiErrorAsync(createResponse);
        return;
    }

    // 5. Tra cứu trạng thái yêu cầu đặt vé theo mã booking (Chức năng 7: GET /bookings/{id})
    if (createdBooking != null)
    {
        Console.WriteLine($"[5] Tra cứu trạng thái yêu cầu đặt vé (GET /bookings/{createdBooking.Id})...");
        var bookingStatus = await http.GetFromJsonAsync<BookingDto>($"/bookings/{createdBooking.Id}");
        if (bookingStatus != null)
        {
            Console.WriteLine($" -> Mã Booking: {bookingStatus.Id} | Trạng thái hiện tại: [{bookingStatus.Status}]\n");
        }
    }

    // 6. Tra cứu danh sách vé của người dùng (Chức năng 8: GET /users/{userId}/bookings)
    Console.WriteLine($"[6] Tra cứu danh sách vé đã đặt của '{currentUserId}' (GET /users/{currentUserId}/bookings)...");
    var userBookings = await http.GetFromJsonAsync<List<BookingDto>>($"/users/{currentUserId}/bookings");
    if (userBookings != null)
    {
        Console.WriteLine($" -> Tổng số lượt đặt vé của '{currentUserId}': {userBookings.Count}");
        foreach (var b in userBookings)
        {
            Console.WriteLine($"    - Booking [{b.Id}]: {b.EventTitle} | SL: {b.Quantity} vé | Trạng thái: {b.Status}");
        }
        Console.WriteLine();
    }

    // 7. Kiểm thử các trường hợp dữ liệu không hợp lệ (Mã 400 và 404)
    Console.WriteLine("[7] Kiểm thử cơ chế phản hồi lỗi chuẩn RESTful...");

    // 7a. Sự kiện không tồn tại -> 404 Not Found
    Console.WriteLine(" -> Test 1: Đặt vé sự kiện không tồn tại (ID = 9999)...");
    var notFoundResp = await http.PostAsJsonAsync("/bookings", new CreateBookingRequest(9999, currentUserId, 1));
    await PrintApiErrorAsync(notFoundResp);

    // 7b. Số lượng không hợp lệ -> 400 Bad Request
    Console.WriteLine(" -> Test 2: Đặt vé số lượng không hợp lệ (Quantity = 0)...");
    var badReqResp = await http.PostAsJsonAsync("/bookings", new CreateBookingRequest(targetEvent.Id, currentUserId, 0));
    await PrintApiErrorAsync(badReqResp);

    // 7c. Số lượng vượt quá số vé còn lại -> 400 Bad Request
    Console.WriteLine(" -> Test 3: Đặt vé sự kiện đã hết vé (ID = 3)...");
    var soldOutResp = await http.PostAsJsonAsync("/bookings", new CreateBookingRequest(3, currentUserId, 5));
    await PrintApiErrorAsync(soldOutResp);

    Console.WriteLine("\n[HOÀN TẤT] Luồng giao tiếp Client - API hoàn thành đúng yêu cầu đề tài!");
}
catch (HttpRequestException ex)
{
    Console.WriteLine($"\n[LỖI KẾT NỐI MẠNG] Không thể kết nối tới {apiBaseUrl}: {ex.Message}");
    Console.WriteLine("Gợi ý: Hãy khởi chạy TicketBooking.Api trước khi chạy Client.");
}
catch (Exception ex)
{
    Console.WriteLine($"\n[LỖI]: {ex.Message}");
}

static async Task PrintApiErrorAsync(HttpResponseMessage response)
{
    Console.WriteLine($"    [HTTP Status]: {(int)response.StatusCode} {response.StatusCode}");
    try
    {
        var error = await response.Content.ReadFromJsonAsync<ApiError>();
        if (error != null)
        {
            Console.WriteLine($"    [Chi tiết lỗi]: Code='{error.Code}' | Message='{error.Message}'");
        }
    }
    catch
    {
        var raw = await response.Content.ReadAsStringAsync();
        Console.WriteLine($"    [Nội dung phản hồi]: {raw}");
    }
}
