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
- **Chapter 01–04:** Khởi tạo hệ thống 2 tiến trình, chuẩn hóa RESTful API (`200`, `202`, `400`, `404`, `409`, `503`), SignalR thời gian thực (`/hubs/tickets`) và GraphQL (`POST /graphql`).
- **Chapter 05:** Tách ranh giới **API hướng máy khách** (`TicketBooking.Api`) và **API nội bộ** sử dụng **gRPC (HTTP/2 + Protocol Buffers)** tại `TicketBooking.GrpcService`.
- **Chapter 06:** Xử lý bất đồng bộ qua hàng đợi bền vững **RabbitMQ** (`ticketbooking.booking.jobs`) và **`TicketBooking.Worker`**.
- **Chapter 07:** Kiến trúc hướng sự kiện (**EDA / Pub-Sub**) qua Topic Exchange `ticketbooking.booking.events` với 3 subscriber độc lập: `TicketBooking.Api`, `TicketBooking.NotificationApi` (`/hubs/notifications`) và `TicketBooking.Analytics`.
- **Chapter 08 (Mới nhất):** Nâng cấp năng lực **Vận hành, Quan sát và Xử lý lỗi trong hệ thống phân tán**:
  - **Idempotency Key (`Idempotency-Key` header):** Bảo vệ điểm cuối không lũy đẳng `POST /bookings` trước các lần thử lại (*retry*) khi xảy ra lỗi *send-omission*: trả lại nguyên vẹn đơn cũ kèm header `X-Idempotency-Replayed: true`, hoặc trả `409 Conflict` nếu tái sử dụng khóa với payload khác.
  - **Timeout & Retry (Exponential Backoff + Jitter):**
    - `TicketBooking.Worker` (`BookingApiReadClient`) dùng `Microsoft.Extensions.Http.Resilience` (`.AddStandardResilienceHandler`) với `MaxRetryAttempts = 3`, `Exponential` backoff + `Jitter` và timeout từng lần thử.
    - `TicketBooking.Api` (`GrpcBookingValidationGateway`) áp dụng `deadline`, truyền `CancellationToken` và retry giới hạn (`exponential backoff + jitter`) khi gRPC trả `StatusCode.Unavailable`.
  - **Health Check (`/health`):** Tất cả dịch vụ web/gRPC cung cấp `/health`; `TicketBooking.Api`, `NotificationApi` và `Analytics` dùng `RabbitMqHealthCheck` trả JSON có cấu trúc gồm `status` (`Healthy` / `Degraded`), `pid`, và trạng thái kết nối RabbitMQ.
  - **Correlation ID (`X-Correlation-Id`) & Structured Logging:** Truyền và gắn `CorrelationId` xuyên suốt HTTP $\rightarrow$ gRPC Metadata $\rightarrow$ RabbitMQ (`BookingJobMessage` / `BookingLifecycleEvent`) $\rightarrow$ Worker $\rightarrow$ NotificationApi & Analytics.
  - **Graceful Shutdown (`StopAsync`):** Worker và các Subscriber hoàn tất tác vụ đang xử lý và ghi log thống kê trước khi thoát khi nhận `SIGTERM`.
  - **Containerization & Profile:** Tất cả `Dockerfile` dùng multi-stage build (`/p:UseAppHost=false`), `docker-compose.yml` cấu hình `ticket-client` theo profile `client` để vận hành hệ thống máy chủ liên tục và chạy thử client theo nhu cầu.

---

## 2. Danh sách dịch vụ & điểm cuối

| Dịch vụ | Cổng cục bộ | Vai trò & điểm cuối chính |
|---|---|---|
| `TicketBooking.Api` | `5000` | REST (`/events`, `/bookings`, `/users/{id}/bookings`), GraphQL (`/graphql`), SignalR (`/hubs/tickets`), `/health` |
| `TicketBooking.GrpcService` | `5101` | Dịch vụ gRPC nội bộ (`ValidateAndPriceBooking`, `AuthorizeBookingConfirmation`), `/health` |
| `TicketBooking.NotificationApi` | `5300` | Subscriber thông báo (`/api/bookings/{id}/notifications`), SignalR (`/hubs/notifications`), `/health` |
| `TicketBooking.Analytics` | `5400` | Subscriber thống kê (`/analytics/summary`, `/analytics/events`), `/health` |
| `TicketBooking.Worker` | - | Consumer hàng đợi (`ticketbooking.booking.jobs`) với `AddStandardResilienceHandler`, gRPC, Pub/Sub & Graceful Shutdown |
| `RabbitMQ` | `5672` / `15672` | Broker hàng đợi + Topic Exchange Event Bus (`rabbitmq-diagnostics -q ping`) |

---

## 3. Hướng dẫn biên dịch, vận hành và mô phỏng lỗi (Chapter 08)

### Bước 1: Kiểm tra biên dịch .NET
```bash
dotnet build TicketBookingSystem.sln
```

### Bước 2: Đóng gói và khởi chạy hệ thống máy chủ bằng Docker Compose
```bash
docker compose build
docker compose up -d
docker compose ps
```

### Bước 3: Chạy Console Client theo profile `client`
```bash
docker compose run --rm ticket-client
```
*(Hoặc khởi chạy toàn bộ cả server lẫn client cùng lúc: `docker compose --profile client up --build`.)*

### Bước 4: Quan sát sức khỏe và nhật ký hệ thống
```bash
# Xem nhật ký đồng bộ theo thời gian thực xuyên suốt các container
docker compose logs -f ticket-api ticket-worker ticket-notification ticket-analytics

# Kiểm tra endpoint health check
curl http://localhost:5000/health
curl http://localhost:5300/health
curl http://localhost:5400/health
```

### Bước 5: Mô phỏng lỗi một phần (Partial Failure) theo Bài thực hành Chapter 08
1. **Dừng `ticket-worker`:**
   ```bash
   docker compose stop ticket-worker
   docker compose run --rm ticket-client
   ```
   `TicketBooking.Api` vẫn nhận đơn `POST /bookings` (`202 Accepted`, trạng thái `Pending`) và xếp vào hàng đợi RabbitMQ; client sẽ chờ quá thời gian nhận thông báo từ SignalR. Khi chạy lại worker:
   ```bash
   docker compose start ticket-worker
   docker compose logs -f ticket-worker ticket-notification
   ```
   Worker tự động tiêu thụ tiếp các job tồn đọng trong RabbitMQ.

2. **Dừng `rabbitmq`:**
   ```bash
   docker compose stop rabbitmq
   curl http://localhost:5000/health
   ```
   `/health` chuyển sang `Degraded`, `GET /events` và `POST /graphql` vẫn hoạt động bình thường, còn `POST /bookings` trả `503 Service Unavailable` mà không tạo đơn mồ côi. Khi `docker compose start rabbitmq`, toàn bộ dịch vụ tự kết nối lại và phục hồi.

3. **Dọn dẹp sau khi thử nghiệm:**
   ```bash
   docker compose down
   ```

### Chạy trực tiếp không qua Docker Compose (4+ terminal .NET CLI)
```bash
docker run --name ticket-rabbitmq --rm -p 5672:5672 -p 15672:15672 rabbitmq:3-management
dotnet run --project TicketBooking.GrpcService/TicketBooking.GrpcService.csproj --urls http://localhost:5101
dotnet run --project TicketBooking.Api/TicketBooking.Api.csproj --urls http://localhost:5000
dotnet run --project TicketBooking.Worker/TicketBooking.Worker.csproj
dotnet run --project TicketBooking.NotificationApi/TicketBooking.NotificationApi.csproj --urls http://localhost:5300
dotnet run --project TicketBooking.Analytics/TicketBooking.Analytics.csproj --urls http://localhost:5400
dotnet run --project TicketBooking.Client/TicketBooking.Client.csproj -- http://localhost:5000 http://localhost:5300 http://localhost:5400
```
