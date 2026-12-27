using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.SignalR.Client;
using TicketBooking.Client.Models;

var apiBaseUrl = Environment.GetEnvironmentVariable("API_BASE_URL")
    ?? (args.Length > 0 ? args[0].TrimEnd('/') : "http://localhost:5000");

var notificationApiUrl = Environment.GetEnvironmentVariable("NOTIFICATION_API_URL")
    ?? (args.Length > 1 ? args[1].TrimEnd('/') : "http://localhost:5300");

var analyticsApiUrl = Environment.GetEnvironmentVariable("ANALYTICS_API_URL")
    ?? (args.Length > 2 ? args[2].TrimEnd('/') : "http://localhost:5400");

Console.WriteLine("==========================================================================================");
Console.WriteLine("  HỆ THỐNG ĐẶT VÉ SỰ KIỆN PHÂN TÁN - CONSOLE CLIENT (CHAPTER 07)                          ");
Console.WriteLine("  REST (CH.02) + GRAPHQL (CH.04) + GRPC (CH.05) + RABBITMQ WORKER (CH.06) + PUB/SUB (CH.07)");
Console.WriteLine("==========================================================================================");
Console.WriteLine($"Ticket API       : {apiBaseUrl}");
Console.WriteLine($"Notification API : {notificationApiUrl}");
Console.WriteLine($"Analytics API    : {analyticsApiUrl}\n");

using var http = new HttpClient { BaseAddress = new Uri(apiBaseUrl) };
using var notificationHttp = new HttpClient { BaseAddress = new Uri(notificationApiUrl) };
using var analyticsHttp = new HttpClient { BaseAddress = new Uri(analyticsApiUrl) };

// -------------------------------------------------------------
// [BƯỚC 1] Kết nối SignalR Hub tại dịch vụ NotificationApi (Chapter 07)
// -------------------------------------------------------------
Console.WriteLine("[BƯỚC 1] Khởi tạo kết nối SignalR Hub tới NotificationApi...");
var hubUrl = $"{notificationApiUrl}/hubs/notifications";

await using var hubConnection = new HubConnectionBuilder()
    .WithUrl(hubUrl)
    .WithAutomaticReconnect()
    .Build();

var finalNotificationTcs = new TaskCompletionSource<BookingNotificationDto>();

hubConnection.On<BookingNotificationDto>("BookingNotification", message =>
{
    Console.WriteLine($"\n  >>> [SIGNALR PUSH TỪ NOTIFICATION.API lúc {message.UpdatedAt.ToLocalTime():HH:mm:ss}]");
    Console.WriteLine($"      Mã Đơn: {message.BookingId}");
    Console.WriteLine($"      Trạng thái mới: [{message.Status.ToUpper()}]");
    Console.WriteLine($"      Nội dung: {message.Message}\n");

    if (message.Status is "Confirmed" or "Rejected")
    {
        finalNotificationTcs.TrySetResult(message);
    }
});

hubConnection.Reconnecting += error =>
{
    Console.WriteLine($"[SignalR Lifecycle] Đang thử kết nối lại: {error?.Message}");
    return Task.CompletedTask;
};

hubConnection.Reconnected += connectionId =>
{
    Console.WriteLine($"[SignalR Lifecycle] Đã kết nối lại thành công! ConnectionId={connectionId}");
    return Task.CompletedTask;
};

hubConnection.Closed += error =>
{
    Console.WriteLine($"[SignalR Lifecycle] Kết nối SignalR đã đóng: {error?.Message}");
    return Task.CompletedTask;
};

try
{
    await WaitForServiceReadyAsync(http, "TicketBooking.Api");
    await WaitForServiceReadyAsync(notificationHttp, "TicketBooking.NotificationApi");

    await hubConnection.StartAsync();
    Console.WriteLine($" -> Đã kết nối thành công tới Notification Hub: {hubUrl}\n");

    // -------------------------------------------------------------
    // [BƯỚC 2] Tra cứu danh sách sự kiện qua REST API (GET /events)
    // -------------------------------------------------------------
    Console.WriteLine("[BƯỚC 2] Tra cứu danh sách sự kiện qua REST (GET /events)...");
    var events = await http.GetFromJsonAsync<List<EventDto>>("/events");
    if (events is null || events.Count == 0)
    {
        Console.WriteLine(" -> Chưa có sự kiện nào trong hệ thống.\n");
        return;
    }

    foreach (var ev in events)
    {
        Console.WriteLine($" -> [{ev.Id}] {ev.Title} | Vé còn lại: {ev.AvailableTickets}/{ev.TotalTickets} | Giá: {ev.TicketPrice:N0} VND");
    }
    Console.WriteLine();

    // -------------------------------------------------------------
    // [BƯỚC 3] Tạo đơn đặt vé qua REST API (POST /bookings -> 202 Accepted)
    // -------------------------------------------------------------
    var targetEvent = events.First(e => e.AvailableTickets > 0);
    const string currentUserId = "USER_SV001";
    const int bookQuantity = 2;
    const int bookingPriority = 2;

    Console.WriteLine($"[BƯỚC 3] Gửi yêu cầu đặt vé cho '{targetEvent.Title}' qua REST (POST /bookings, Priority={bookingPriority})...");
    var createResponse = await http.PostAsJsonAsync(
        "/bookings",
        new CreateBookingRequest(targetEvent.Id, currentUserId, bookQuantity, bookingPriority));

    if (createResponse.StatusCode is not (HttpStatusCode.Accepted or HttpStatusCode.Created))
    {
        await PrintApiErrorAsync(createResponse);
        return;
    }

    var createdBooking = await createResponse.Content.ReadFromJsonAsync<BookingDto>();
    if (createdBooking is null)
    {
        Console.WriteLine(" -> Không đọc được phản hồi đặt vé.");
        return;
    }

    Console.WriteLine($" -> HTTP {(int)createResponse.StatusCode} {createResponse.StatusCode} | Location: {createResponse.Headers.Location}");
    Console.WriteLine($" -> Đã tạo đơn [{createdBooking.Id}] | Trạng thái: [{createdBooking.Status}] | Tổng tiền (gRPC tính gồm phí 5%): {createdBooking.TotalPrice:N0} VND\n");

    // -------------------------------------------------------------
    // [BƯỚC 4] Theo dõi thông báo sự kiện qua SignalR tại NotificationApi
    // -------------------------------------------------------------
    Console.WriteLine("[BƯỚC 4] Đăng ký WatchBooking và chờ sự kiện từ Worker -> Event Bus -> NotificationApi -> SignalR...");
    await hubConnection.InvokeAsync("WatchBooking", createdBooking.Id.ToString());

    var completedTask = await Task.WhenAny(
        finalNotificationTcs.Task,
        Task.Delay(TimeSpan.FromSeconds(15)));

    if (completedTask != finalNotificationTcs.Task)
    {
        Console.WriteLine(" [Cảnh báo]: Quá thời gian chờ thông báo cuối cùng từ SignalR.");
    }
    else
    {
        var finalResult = await finalNotificationTcs.Task;
        Console.WriteLine($" -> Kết thúc xử lý hướng sự kiện với trạng thái: [{finalResult.Status}]\n");
    }

    // -------------------------------------------------------------
    // [BƯỚC 5] Đồng bộ trạng thái qua REST API (GET /bookings/{id})
    // -------------------------------------------------------------
    Console.WriteLine($"[BƯỚC 5] Kiểm chứng trạng thái đồng bộ trên TicketBooking.Api (GET /bookings/{createdBooking.Id})...");
    var latestBooking = await http.GetFromJsonAsync<BookingDto>($"/bookings/{createdBooking.Id}");
    Console.WriteLine($" -> Trạng thái trên TicketBooking.Api: [{latestBooking?.Status}]\n");

    // -------------------------------------------------------------
    // [BƯỚC 6] Truy vấn dữ liệu linh hoạt bằng GraphQL (Chapter 04)
    // -------------------------------------------------------------
    Console.WriteLine("============================================================================");
    Console.WriteLine("  [BƯỚC 6] TRUY VẤN DỮ LIỆU LINH HOẠT VỚI GRAPHQL (POST /graphql)          ");
    Console.WriteLine("============================================================================");

    var compactEventsQuery = """
        query {
          events {
            id
            title
            availableTickets
          }
        }
        """;
    await SendGraphqlQueryAsync(
        http,
        "6.1. Truy vấn rút gọn cho màn hình Mobile (tránh Over-fetching)",
        compactEventsQuery);

    var organizerDashboardQuery = $$"""
        query {
          event(id: {{targetEvent.Id}}) {
            id
            title
            availableTickets
            bookingCount
            bookings {
              id
              userId
              quantity
              totalPrice
              status
            }
          }
        }
        """;
    await SendGraphqlQueryAsync(
        http,
        "6.2. Truy vấn lồng nhau cho Dashboard (1 request lấy Event + Bookings - tránh Under-fetching)",
        organizerDashboardQuery);

    var userBookingsQuery = $$"""
        query {
          bookings(userId: "{{currentUserId}}") {
            id
            eventTitle
            quantity
            status
          }
        }
        """;
    await SendGraphqlQueryAsync(
        http,
        $"6.3. Truy vấn lịch sử đặt vé của '{currentUserId}' theo tham số userId",
        userBookingsQuery);

    var invalidFieldQuery = """
        query {
          events {
            id
            secretInternalField
          }
        }
        """;
    await SendGraphqlQueryAsync(
        http,
        "6.4. Truy vấn lỗi (yêu cầu trường không có trong Schema GraphQL)",
        invalidFieldQuery);

    // -------------------------------------------------------------
    // [BƯỚC 7] Kiểm thử cơ chế phản hồi lỗi chuẩn RESTful + gRPC
    // -------------------------------------------------------------
    Console.WriteLine("\n[BƯỚC 7] Kiểm thử cơ chế phản hồi lỗi chuẩn RESTful & gRPC...");
    Console.WriteLine(" -> Test 1: Đặt vé sự kiện không tồn tại (ID = 9999)...");
    var notFoundResp = await http.PostAsJsonAsync("/bookings", new CreateBookingRequest(9999, currentUserId, 1));
    await PrintApiErrorAsync(notFoundResp);

    Console.WriteLine(" -> Test 2: Đặt vé với số lượng không hợp lệ (Quantity = 0)...");
    var badReqResp = await http.PostAsJsonAsync("/bookings", new CreateBookingRequest(targetEvent.Id, currentUserId, 0));
    await PrintApiErrorAsync(badReqResp);

    Console.WriteLine(" -> Test 3: Đặt vé vượt giới hạn chính sách gRPC (Quantity = 15, tối đa 10 vé/đơn)...");
    var policyRejectedResp = await http.PostAsJsonAsync("/bookings", new CreateBookingRequest(targetEvent.Id, currentUserId, 15));
    await PrintApiErrorAsync(policyRejectedResp);

    // -------------------------------------------------------------
    // [BƯỚC 8] Kiểm chứng các dịch vụ Subscriber độc lập (NotificationApi & Analytics)
    // -------------------------------------------------------------
    Console.WriteLine("\n============================================================================");
    Console.WriteLine("  [BƯỚC 8] KIỂM CHỨNG CÁC SUBSCRIBER ĐỘC LẬP TRÊN EVENT BUS (CHAPTER 07)   ");
    Console.WriteLine("============================================================================");

    var notifications = await notificationHttp.GetFromJsonAsync<List<BookingNotificationDto>>(
        $"/api/bookings/{createdBooking.Id}/notifications");
    Console.WriteLine($" -> NotificationApi đã ghi nhận {notifications?.Count ?? 0} thông báo cho đơn {createdBooking.Id}.");

    try
    {
        var summary = await analyticsHttp.GetFromJsonAsync<AnalyticsSummaryDto>("/analytics/summary");
        if (summary is not null)
        {
            Console.WriteLine($" -> AnalyticsApi: Tổng sự kiện={summary.TotalEventsReceived}, Created={summary.BookingCreatedCount}, Processing={summary.BookingProcessingCount}, Confirmed={summary.BookingConfirmedCount}, Vé đã xác nhận={summary.ConfirmedTicketsTotal}, Doanh thu={summary.ConfirmedRevenueTotal:N0} VND.");
        }
    }
    catch (HttpRequestException ex)
    {
        Console.WriteLine($" -> AnalyticsApi chưa phản hồi: {ex.Message}");
    }

    Console.WriteLine("\n[HOÀN TẤT] Toàn bộ luồng hướng sự kiện & Pub/Sub (Chapter 07) đã chạy thành công!");
}
catch (HttpRequestException ex)
{
    Console.WriteLine($"\n[LỖI KẾT NỐI MẠNG] Không thể kết nối dịch vụ: {ex.Message}");
    Console.WriteLine("Gợi ý: Hãy khởi chạy RabbitMQ, GrpcService, Api, Worker, NotificationApi và Analytics trước khi chạy Client.");
}
catch (Exception ex)
{
    Console.WriteLine($"\n[LỖI]: {ex.Message}");
}

static async Task WaitForServiceReadyAsync(HttpClient http, string serviceName)
{
    for (var attempt = 1; attempt <= 15; attempt++)
    {
        try
        {
            using var resp = await http.GetAsync("/");
            if (resp.IsSuccessStatusCode)
            {
                return;
            }
        }
        catch (HttpRequestException) when (attempt < 15)
        {
            // Chờ dịch vụ khởi động trong Docker Compose
        }

        await Task.Delay(TimeSpan.FromSeconds(1));
    }

    Console.WriteLine($"[Cảnh báo] {serviceName} chưa sẵn sàng sau 15 giây chờ.");
}

static async Task SendGraphqlQueryAsync(HttpClient http, string title, string query)
{
    Console.WriteLine();
    Console.WriteLine(title);
    Console.WriteLine(new string('-', title.Length));
    Console.WriteLine(query.Trim());

    var response = await http.PostAsJsonAsync("/graphql", new GraphqlRequest(query));
    var body = await response.Content.ReadFromJsonAsync<GraphqlResponse>();

    if (!response.IsSuccessStatusCode)
    {
        Console.WriteLine($" -> [GraphQL Error {(int)response.StatusCode} {response.StatusCode}]: {string.Join("; ", body?.Errors ?? [])}");
        return;
    }

    var formattedJson = JsonSerializer.Serialize(
        body?.Data,
        new JsonSerializerOptions { WriteIndented = true });
    Console.WriteLine(" -> [GraphQL Data Response]:");
    Console.WriteLine(formattedJson);
}

static async Task PrintApiErrorAsync(HttpResponseMessage response)
{
    Console.WriteLine($"    [HTTP Status]: {(int)response.StatusCode} {response.StatusCode}");
    try
    {
        var error = await response.Content.ReadFromJsonAsync<ApiError>();
        if (error is not null)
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
