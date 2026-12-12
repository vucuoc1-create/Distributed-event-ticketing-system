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
- **Chapter 03:** Tích hợp kênh truyền thông thời gian thực với **SignalR Hub** (`/hubs/tickets`). REST API đảm nhiệm tạo và đọc tài nguyên, còn SignalR đẩy thông báo cập nhật trạng thái bất đồng bộ (`Pending` -> `Processing` -> `Confirmed` / `Rejected`) theo nhóm (`Group`).
- **Chapter 04:** Bổ sung kiểu API truy vấn linh hoạt **GraphQL** (`POST /graphql`) chạy song song cùng REST và SignalR. Giải quyết *Over-fetching* (chọn đúng trường cho Mobile), *Under-fetching* (truy vấn lồng `event -> bookings` trong 1 request cho Dashboard), hỗ trợ tham số lọc (`event(id)`, `bookings(userId)`), và kiểm tra hợp lệ theo lược đồ SDL.
- **Chapter 05 (Mới nhất):** Tách ranh giới **API hướng máy khách** (REST/GraphQL/SignalR tại `TicketBooking.Api`) và **API nội bộ giữa các dịch vụ** sử dụng **gRPC (HTTP/2 + Protocol Buffers)** với dịch vụ mới `TicketBooking.GrpcService`:
  - Hợp đồng dùng chung `booking_validation.proto` (`GrpcServices="Server"` ở `TicketBooking.GrpcService`, `GrpcServices="Client"` ở `TicketBooking.Api`).
  - `POST /bookings` gọi `ValidateAndPriceBooking` qua gRPC để kiểm tra chính sách đặt vé (tối đa 10 vé/đơn, kiểm tra tồn kho) và tính chi phí (bao gồm phí dịch vụ 5%).
  - Luồng xử lý nền gọi `AuthorizeBookingConfirmation` qua gRPC trước khi trừ vé và chuyển đơn sang `Confirmed`.
  - Áp dụng **Deadline** cấu hình ngoài mã nguồn, truyền **CancellationToken** (`HttpContext.RequestAborted`), và xử lý lỗi **`RpcException`** có kiểm soát (trả `503`/`504` khi `TicketBooking.GrpcService` tạm ngừng mà vẫn giữ các endpoint đọc/GraphQL hoạt động và tự phục hồi khi dịch vụ gRPC chạy lại).

```
TicketBooking.Client ──(REST / GraphQL / SignalR)──> TicketBooking.Api ──(gRPC / HTTP2 / Protobuf)──> TicketBooking.GrpcService
```

---

## 2. Danh sách API, SignalR Hub, GraphQL & gRPC

### Tập điểm cuối RESTful API (`TicketBooking.Api`)
| Phương thức | Tuyến đường (Route) | Chức năng | Mã HTTP |
|---|---|---|---|
| `GET` | `/` | Thông tin dịch vụ, SignalR Hub, GraphQL & đích gRPC | `200 OK` |
| `GET` | `/events` | Tra cứu danh sách sự kiện và số vé còn lại | `200 OK` |
| `GET` | `/events/{id}` | Tra cứu chi tiết sự kiện theo ID | `200 OK` / `404 Not Found` |
| `POST` | `/bookings` | Gửi yêu cầu đặt vé (kiểm tra & tính phí qua gRPC nội bộ, tạo đơn `Pending`, kích hoạt luồng xác nhận nền) | `201 Created` / `400 Bad Request` / `503 Service Unavailable` |
| `GET` | `/bookings/{id}` | Tra cứu trạng thái yêu cầu đặt vé | `200 OK` / `404 Not Found` |
| `GET` | `/users/{userId}/bookings` | Tra cứu danh sách vé đã đặt của một người dùng | `200 OK` |

### Điểm cuối thời gian thực (SignalR Hub)
- **Tuyến đường:** `/hubs/tickets`
- **Phương thức Hub (Client gọi lên Server):** `WatchBooking(string bookingId)` $\rightarrow$ Gia nhập nhóm theo dõi `booking:{bookingId}`.
- **Sự kiện đẩy từ Server về Client:** `BookingStatusChanged` $\rightarrow$ Nhận `BookingStatusMessage` (`BookingId`, `Status`, `Message`, `UpdatedAt`).

### Điểm cuối GraphQL (`POST /graphql` & `GET /graphql/schema`)
- **Lược đồ (SDL):** Định nghĩa `Event`, `Booking` và `Query` (`events`, `event(id: ID!)`, `bookings(userId: String)`).

### Dịch vụ gRPC nội bộ (`TicketBooking.GrpcService` — HTTP/2)
- **Hợp đồng:** `TicketBooking.GrpcService/Protos/booking_validation.proto` (`ticketbooking.validation.BookingValidationService`)
- **Thủ tục RPC:**
  - `ValidateAndPriceBooking (ValidateBookingRequest) returns (ValidateBookingReply)`
  - `AuthorizeBookingConfirmation (AuthorizeConfirmationRequest) returns (AuthorizeConfirmationReply)`

---

## 3. Cấu trúc thư mục

```
src/
├── docker-compose.yml                              # Khởi chạy 3 container: ticket-grpc, ticket-api, ticket-client
├── TicketBookingSystem.sln                         # Visual Studio Solution
├── .gitignore
├── README.md
├── TicketBooking.GrpcService/                      # Dịch vụ gRPC nội bộ (Chapter 05)
│   ├── Dockerfile
│   ├── Program.cs
│   ├── appsettings.json                            # Cấu hình Kestrel HTTP/2 & ValidationRules
│   ├── TicketBooking.GrpcService.csproj
│   ├── Options/ValidationRuleOptions.cs
│   ├── Protos/booking_validation.proto             # Hợp đồng Protocol Buffers dùng chung
│   └── Services/BookingValidationGrpcService.cs    # Hiện thực BookingValidationServiceBase
├── TicketBooking.Api/                              # API hướng máy khách (REST + SignalR + GraphQL + gRPC Client)
│   ├── Dockerfile
│   ├── Program.cs
│   ├── appsettings.json                            # Cấu hình GrpcServices (URL & timeout)
│   ├── TicketBooking.Api.csproj
│   ├── Endpoints/
│   │   ├── BookingEndpoints.cs
│   │   └── GraphqlEndpoints.cs
│   ├── GraphQL/TicketGraphqlExecutor.cs
│   ├── Hubs/TicketHub.cs
│   ├── Models/Contracts.cs
│   ├── Options/GrpcClientOptions.cs
│   └── Services/
│       ├── BookingProcessingService.cs
│       ├── GrpcBookingValidationGateway.cs
│       └── InMemoryBookingStore.cs
└── TicketBooking.Client/                           # Console Client
    ├── Dockerfile
    ├── Program.cs
    ├── TicketBooking.Client.csproj
    └── Models/Contracts.cs
```

---

## 4. Hướng dẫn biên dịch và chạy thử

### Yêu cầu môi trường
- .NET 10 SDK (`dotnet --version` >= 10.0.x)
- (Tùy chọn) Docker & Docker Compose

### Cách 1: Chạy trực tiếp bằng .NET CLI

1. **Biên dịch toàn bộ solution:**
   ```bash
   dotnet build TicketBookingSystem.sln
   ```

2. **Khởi chạy dịch vụ gRPC nội bộ (Terminal 1):**
   ```bash
   dotnet run --project TicketBooking.GrpcService/TicketBooking.GrpcService.csproj --urls http://localhost:5101
   ```

3. **Khởi chạy Ticket API (Terminal 2):**
   ```bash
   dotnet run --project TicketBooking.Api/TicketBooking.Api.csproj --urls http://localhost:5000
   ```

4. **Khởi chạy Console Client (Terminal 3):**
   ```bash
   dotnet run --project TicketBooking.Client/TicketBooking.Client.csproj -- http://localhost:5000
   ```

### Cách 2: Khởi chạy bằng Docker Compose
```bash
docker compose up --build
```
Các container giao tiếp qua Docker Network `ticket-network` bằng service name:
- `ticket-client` $\rightarrow$ `http://ticket-api:8080` (qua biến môi trường `API_BASE_URL`)
- `ticket-api` $\rightarrow$ `http://ticket-grpc:8080` (qua biến môi trường `GrpcServices__BookingValidationUrl`)
