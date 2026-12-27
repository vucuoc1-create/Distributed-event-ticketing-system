# Đề tài 03: Hệ thống đặt vé sự kiện phân tán

Dự án thuộc học phần **Phát triển ứng dụng phân tán**.

---

## 1. Kiến trúc hệ thống

### Kiến trúc mục tiêu của Đề tài 03
```
Client -> Ticket API -> RabbitMQ -> Booking Worker -> Database
             |                                           |
             +----------------- Database <---------------+
```

### Hiện trạng triển khai (Theo tiến độ học phần):
- **Chapter 01:** Khởi tạo kiến trúc phân tán cơ bản với 2 tiến trình độc lập (`TicketBooking.Api` và `TicketBooking.Client`) giao tiếp qua HTTP.
- **Chapter 02:** Chuẩn hóa RESTful API theo tài nguyên, tách DTOs, kiểm tra hợp lệ tại biên và chuẩn hóa mã trạng thái HTTP (`200`, `201`, `400`, `404`).
- **Chapter 03:** Tích hợp kênh truyền thông thời gian thực với **SignalR Hub** (`/hubs/tickets`) đẩy cập nhật trạng thái theo nhóm (`Group`).
- **Chapter 04:** Bổ sung **GraphQL** (`POST /graphql`) chạy song song cùng REST và SignalR để giải quyết *Over-fetching* và *Under-fetching*.
- **Chapter 05:** Tách ranh giới **API hướng máy khách** (`TicketBooking.Api`) và **API nội bộ** sử dụng **gRPC (HTTP/2 + Protocol Buffers)** tại `TicketBooking.GrpcService`.
- **Chapter 06:** Xử lý bất đồng bộ với hàng đợi **RabbitMQ** (`ticketbooking.booking.jobs`) và dịch vụ xử lý nền **`TicketBooking.Worker`**.
- **Chapter 07 (Mới nhất):** Hoàn thiện luồng theo **Kiến trúc hướng sự kiện (EDA) và Pub/Sub** qua RabbitMQ **Topic Exchange (`ticketbooking.booking.events`)**:
  - Tách hạ tầng messaging dùng chung vào `TicketBooking.Messaging` (`RabbitMqConnectionProvider`, `RabbitMqTopicEventPublisher`, `RabbitMqTopicSubscriberBase` hỗ trợ tự kết nối lại, queue bền vững và khử trùng lặp idempotent theo `MessageEventId`).
  - Loại bỏ lời gọi HTTP trực tiếp từ Worker sang API để cập nhật trạng thái; thay bằng phát sự kiện vòng đời `BookingLifecycleEvent` (`booking.created`, `booking.processing`, `booking.confirmed`, `booking.rejected`) có `Version` và `MessageEventId`.
  - Worker chỉ gọi `BasicAckAsync` trên job **sau khi** đã publish sự kiện kết quả thành công lên Topic Exchange.
  - Ba Subscriber độc lập cùng lắng nghe Event Bus trên 3 queue bền vững riêng biệt:
    1. `TicketBooking.Api` (`ticketbooking.api.booking-events`): cập nhật trạng thái đơn và trừ tồn kho khi `BookingConfirmed`.
    2. `TicketBooking.NotificationApi` (`ticketbooking.notifications.booking-events`): lưu lịch sử thông báo và đóng vai trò cầu nối đẩy thông báo thời gian thực tới Client qua SignalR Hub (`/hubs/notifications`).
    3. `TicketBooking.Analytics` (`ticketbooking.analytics.booking-events`, pattern `booking.*`): thống kê số lượng đơn, vé xác nhận, doanh thu và nhật ký kiểm toán sự kiện.

```
TicketBooking.Client ──(REST / GraphQL)──────────> TicketBooking.Api ──(gRPC)──> TicketBooking.GrpcService
         ▲                                               │                                  ▲
         │ (SignalR /hubs/notifications)                 │ Job Queue + Event Bus            │ (gRPC Authorize)
         │                                               ▼                                  │
TicketBooking.NotificationApi <──(Topic: booking.*)── RabbitMQ  <──(Publish Events)── TicketBooking.Worker
                                                         │
                                                         └──(Topic: booking.*)──> TicketBooking.Analytics
```

---

## 2. Danh sách dịch vụ & điểm cuối

| Dịch vụ | Cổng cục bộ | Vai trò |
|---|---|---|
| `TicketBooking.Api` | `5000` | RESTful API (`/events`, `/bookings`, `/users/{id}/bookings`), GraphQL (`/graphql`), RabbitMQ Producer & Projection Subscriber |
| `TicketBooking.GrpcService` | `5101` | Dịch vụ gRPC nội bộ (`ValidateAndPriceBooking`, `AuthorizeBookingConfirmation`) |
| `TicketBooking.NotificationApi` | `5300` | Subscriber độc lập nhận sự kiện, lưu thông báo (`/api/bookings/{id}/notifications`) & SignalR Hub (`/hubs/notifications`) |
| `TicketBooking.Analytics` | `5400` | Subscriber độc lập thống kê sự kiện (`/analytics/summary`, `/analytics/events`) |
| `TicketBooking.Worker` | - | Consumer hàng đợi công việc (`ticketbooking.booking.jobs`), gọi gRPC và phát sự kiện kết quả |
| `RabbitMQ` | `5672` / `15672` | Broker hàng đợi công việc + Topic Exchange Event Bus |

---

## 3. Cấu trúc thư mục

```
src/
├── docker-compose.yml                              # 7 container: rabbitmq, ticket-grpc, ticket-api, ticket-worker, ticket-notification, ticket-analytics, ticket-client
├── TicketBookingSystem.sln                         # Visual Studio Solution (8 projects)
├── .gitignore
├── README.md
├── TicketBooking.Contracts/                        # Hợp đồng DTO & MessagingNames dùng chung
├── TicketBooking.Messaging/                        # Hạ tầng RabbitMQ Publisher & Idempotent Topic Subscriber dùng chung
├── TicketBooking.GrpcService/                      # Dịch vụ gRPC nội bộ (Chapter 05)
├── TicketBooking.Api/                              # API hướng máy khách + Producer + Projection Subscriber
├── TicketBooking.Worker/                           # Worker xử lý job & phát sự kiện vòng đời
├── TicketBooking.NotificationApi/                  # Dịch vụ thông báo Pub/Sub -> SignalR (Chapter 07)
├── TicketBooking.Analytics/                        # Dịch vụ thống kê & kiểm toán sự kiện (Chapter 07)
└── TicketBooking.Client/                           # Console Client
```

---

## 4. Hướng dẫn biên dịch và chạy thử

### Cách 1: Chạy bằng Docker Compose (Khuyến nghị)
```bash
docker compose up --build
```
- RabbitMQ Management UI: `http://localhost:15672` (`guest` / `guest`)
- Ticket API: `http://localhost:5000`
- Notification API: `http://localhost:5300`
- Analytics API: `http://localhost:5400`

### Cách 2: Chạy trực tiếp bằng .NET CLI

1. **Biên dịch toàn bộ solution:**
   ```bash
   dotnet build TicketBookingSystem.sln
   ```

2. **Khởi chạy RabbitMQ:**
   ```bash
   docker run --name ticket-rabbitmq --rm -p 5672:5672 -p 15672:15672 rabbitmq:3-management
   ```

3. **Khởi chạy 5 dịch vụ backend (mỗi lệnh một terminal):**
   ```bash
   dotnet run --project TicketBooking.GrpcService/TicketBooking.GrpcService.csproj --urls http://localhost:5101
   dotnet run --project TicketBooking.Api/TicketBooking.Api.csproj --urls http://localhost:5000
   dotnet run --project TicketBooking.Worker/TicketBooking.Worker.csproj
   dotnet run --project TicketBooking.NotificationApi/TicketBooking.NotificationApi.csproj --urls http://localhost:5300
   dotnet run --project TicketBooking.Analytics/TicketBooking.Analytics.csproj --urls http://localhost:5400
   ```

4. **Khởi chạy Console Client:**
   ```bash
   dotnet run --project TicketBooking.Client/TicketBooking.Client.csproj -- http://localhost:5000 http://localhost:5300 http://localhost:5400
   ```
