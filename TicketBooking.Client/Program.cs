using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.SignalR.Client;
using TicketBooking.Client.Models;

var apiBaseUrl = Environment.GetEnvironmentVariable("API_BASE_URL")
    ?? (args.Length > 0 ? args[0].TrimEnd('/') : "http://localhost:5000");

Console.WriteLine("==================================================================");
Console.WriteLine("  HỆ THỐNG ĐẶT VÉ SỰ KIỆN PHÂN TÁN - CONSOLE CLIENT (CHAPTER 03)  ");
Console.WriteLine("  TÍCH HỢP RESTFUL API & GIAO TIẾP THỜI GIAN THỰC VỚI SIGNALR     ");
Console.WriteLine("==================================================================");
Console.WriteLine($"Kết nối tới Ticket API tại: {apiBaseUrl}\n");

using var http = new HttpClient
{
    BaseAddress = new Uri(apiBaseUrl)
};

// -------------------------------------------------------------
// [BUOC 1] Thiet lap ket noi SignalR (HubConnection)
// -------------------------------------------------------------
Console.WriteLine("[BUỚC 1] Khởi tạo kết nối SignalR Hub...");
var hubUrl = $"{apiBaseUrl}/hubs/tickets";

await using var hubConnection = new HubConnectionBuilder()
    .WithUrl(hubUrl)
    .WithAutomaticReconnect() // Tự động kết nối lại khi gián đoạn mạng (Mục 3.2.5)
    .Build();

// TaskCompletionSource để đồng bộ luồng chờ nhận thông báo xác nhận từ máy chủ
var finalNotificationTcs = new TaskCompletionSource<BookingStatusMessage>();

// Đăng ký lắng nghe sự kiện "BookingStatusChanged" từ máy chủ qua SignalR
hubConnection.On<BookingStatusMessage>("BookingStatusChanged", message =>
{
    Console.WriteLine($"\n  >>> [SIGNALR PUSH NHẬN ĐƯỢC lúc {message.UpdatedAt.ToLocalTime():HH:mm:ss}]");
    Console.WriteLine($"      Mã Đơn: {message.BookingId}");
    Console.WriteLine($"      Trạng thái mới: [{message.Status.ToUpper()}]");
    Console.WriteLine($"      Nội dung: {message.Message}\n");

    if (message.Status is "Confirmed" or "Rejected")
    {
        finalNotificationTcs.TrySetResult(message);
    }
});

// Đăng ký các sự kiện vòng đời kết nối SignalR (Mục 3.2.5)
hubConnection.Reconnecting += error =>
{
    Console.WriteLine($"[SignalR Lifecycle] Đang thử kết nối lại do gián đoạn: {error?.Message}");
    return Task.CompletedTask;
};

hubConnection.Reconnected += connectionId =>
{
    Console.WriteLine($"[SignalR Lifecycle] Đã kết nối lại thành công! ConnectionId mới: {connectionId}");
    return Task.CompletedTask;
};

hubConnection.Closed += error =>
{
    Console.WriteLine($"[SignalR Lifecycle] Kết nối SignalR đã đóng: {error?.Message}");
    return Task.CompletedTask;
};

try
{
    // Bắt đầu mở kết nối SignalR
    await hubConnection.StartAsync();
    Console.WriteLine($" -> Đã kết nối thành công tới SignalR Hub: {hubUrl}\n");

    // -------------------------------------------------------------
    // [BUOC 2] Tra cứu danh sách sự kiện qua REST API (GET /events)
    // -------------------------------------------------------------
    Console.WriteLine("[BƯỚC 2] Tra cứu danh sách sự kiện và số vé còn lại qua REST (GET /events)...");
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

    // -------------------------------------------------------------
    // [BUOC 3] Gửi yêu cầu đặt vé qua REST API (POST /bookings)
    // -------------------------------------------------------------
    var targetEvent = events.First(e => e.AvailableTickets > 0);
    var currentUserId = "USER_SV001";
    var bookQuantity = 2;

    Console.WriteLine($"[BƯỚC 3] Gửi yêu cầu đặt vé cho sự kiện '{targetEvent.Title}' qua REST (POST /bookings)...");
    Console.WriteLine($" -> Người đặt: {currentUserId} | Số lượng vé: {bookQuantity}");

    var bookingRequest = new CreateBookingRequest(
        EventId: targetEvent.Id,
        UserId: currentUserId,
        Quantity: bookQuantity
    );

    var createResponse = await http.PostAsJsonAsync("/bookings", bookingRequest);
    if (createResponse.StatusCode != HttpStatusCode.Created)
    {
        await PrintApiErrorAsync(createResponse);
        return;
    }

    var createdBooking = await createResponse.Content.ReadFromJsonAsync<BookingDto>();
    if (createdBooking == null)
    {
        Console.WriteLine(" -> Không đọc được phản hồi đặt vé.");
        return;
    }

    Console.WriteLine(" -> Tiếp nhận yêu cầu đặt vé thành công (201 Created)!");
    Console.WriteLine($"    Mã Booking ID: {createdBooking.Id}");
    Console.WriteLine($"    Trạng thái ban đầu: [{createdBooking.Status}] (Chờ xử lý bất đồng bộ)");
    Console.WriteLine($"    Header Location: {createResponse.Headers.Location}\n");

    // -------------------------------------------------------------
    // [BUOC 4] Tham gia nhóm SignalR để theo dõi trạng thái thời gian thực
    // -------------------------------------------------------------
    Console.WriteLine($"[BƯỚC 4] Tham gia nhóm theo dõi đơn đặt vé trên Hub (WatchBooking)...");
    await hubConnection.InvokeAsync("WatchBooking", createdBooking.Id.ToString());
    Console.WriteLine($" -> Đã đăng ký theo dõi nhóm booking:{createdBooking.Id}");
    Console.WriteLine(" -> Đang lắng nghe các thông báo đẩy thời gian thực từ máy chủ...\n");

    // -------------------------------------------------------------
    // [BUOC 5] Chờ nhận thông báo đẩy qua SignalR (Processing -> Confirmed)
    // -------------------------------------------------------------
    var completedTask = await Task.WhenAny(
        finalNotificationTcs.Task,
        Task.Delay(TimeSpan.FromSeconds(15)) // Timeout 15 giây phòng ngừa
    );

    if (completedTask != finalNotificationTcs.Task)
    {
        Console.WriteLine(" [Cảnh báo]: Quá thời gian chờ thông báo cuối cùng từ SignalR.");
    }
    else
    {
        var finalResult = await finalNotificationTcs.Task;
        Console.WriteLine($"[BƯỚC 5] Đã nhận thông báo kết thúc luồng xử lý: [{finalResult.Status}]\n");
    }

    // -------------------------------------------------------------
    // [BUOC 6] Đọc lại trạng thái qua REST API để kiểm chứng tính nhất quán
    // -------------------------------------------------------------
    Console.WriteLine($"[BƯỚC 6] Đọc lại trạng thái từ REST API (GET /bookings/{createdBooking.Id})...");
    var latestBooking = await http.GetFromJsonAsync<BookingDto>($"/bookings/{createdBooking.Id}");
    Console.WriteLine($" -> Trạng thái trong CSDL (qua REST): [{latestBooking?.Status}]");
    Console.WriteLine($" -> Cập nhật lúc: {latestBooking?.UpdatedAt.ToLocalTime():dd/MM/yyyy HH:mm:ss}\n");

    // Kiểm tra số vé còn lại của sự kiện sau khi đặt thành công
    var updatedEvent = await http.GetFromJsonAsync<EventDto>($"/events/{targetEvent.Id}");
    Console.WriteLine($" -> Số vé còn lại của sự kiện [{updatedEvent?.Id}] sau cập nhật: {updatedEvent?.AvailableTickets}/{updatedEvent?.TotalTickets} (Đã trừ {bookQuantity} vé)\n");

    // -------------------------------------------------------------
    // [BUOC 7] Kiểm thử các trường hợp dữ liệu lỗi (400 và 404)
    // -------------------------------------------------------------
    Console.WriteLine("[BƯỚC 7] Kiểm thử cơ chế phản hồi lỗi chuẩn RESTful...");
    Console.WriteLine(" -> Test 1: Đặt vé sự kiện không tồn tại (ID = 9999)...");
    var notFoundResp = await http.PostAsJsonAsync("/bookings", new CreateBookingRequest(9999, currentUserId, 1));
    await PrintApiErrorAsync(notFoundResp);

    Console.WriteLine(" -> Test 2: Đặt vé với số lượng không hợp lệ (Quantity = 0)...");
    var badReqResp = await http.PostAsJsonAsync("/bookings", new CreateBookingRequest(targetEvent.Id, currentUserId, 0));
    await PrintApiErrorAsync(badReqResp);

    Console.WriteLine("\n[HOÀN TẤT] Luồng thực hành Chapter 03 (REST + SignalR) đã chạy thành công!");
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
