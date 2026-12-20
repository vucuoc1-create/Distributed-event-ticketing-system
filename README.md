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
- **Chapter 03:** Tích hợp kênh truyền thông thời gian thực với **SignalR Hub** (`/hubs/tickets`) đẩy cập nhật trạng thái (`Pending` -> `Processing` -> `Confirmed` / `Rejected`) theo nhóm (`Group`).
- **Chapter 04:** Bổ sung kiểu API truy vấn linh hoạt **GraphQL** (`POST /graphql`) chạy song song cùng REST và SignalR để giải quyết *Over-fetching* và *Under-fetching*.
- **Chapter 05:** Tách ranh giới **API hướng máy khách** (`TicketBooking.Api`) và **API nội bộ** sử dụng **gRPC (HTTP/2 + Protocol Buffers)** tại `TicketBooking.GrpcService`.
- **Chapter 06 (Mới nhất):** Xử lý bất đồng bộ với hàng đợi **RabbitMQ** và dịch vụ xử lý nền độc lập **`TicketBooking.Worker`**:
  - Tạo thư viện hợp đồng dùng chung `TicketBooking.Contracts` (`MessagingNames.BookingJobsQueue`, `BookingJobMessage`, các DTO đồng bộ nội bộ).
  - `POST /bookings` tại `TicketBooking.Api` xác thực & tính phí qua gRPC, tạo đơn ở trạng thái `Pending`, gửi `BookingJobMessage` (`Persistent = true`) vào hàng đợi bền vững `ticketbooking.booking.jobs` và trả về **`202 Accepted`** ngay lập tức (không chặn luồng HTTP).
  - `TicketBooking.Worker` lắng nghe hàng đợi bằng `AsyncEventingBasicConsumer` với **`autoAck: false`** và `BasicQos` (`prefetchCount = 1`) hỗ trợ nhiều worker cạnh tranh (*Competing Consumers*).
  - Worker gọi gRPC `AuthorizeBookingConfirmation`, đồng bộ kết quả về `TicketBooking.Api` để trừ tồn kho và đẩy thông báo SignalR, sau đó mới gọi **`BasicAckAsync`**. Nếu lỗi kết nối tạm thời tới API/gRPC, Worker gọi `BasicNackAsync(..., requeue: true)`; nếu thông điệp hỏng, gọi `BasicNackAsync(..., requeue: false)`.
  - Tách rời thời gian (*Temporal Decoupling*): khi Worker dừng, các đơn mới vẫn được xếp vào hàng đợi bền vững RabbitMQ và tự động xử lý khi Worker chạy lại.

```
TicketBooking.Client ──(REST / GraphQL / SignalR)──> TicketBooking.Api ──(gRPC)──> TicketBooking.GrpcService
                                                          │                                  ▲
                                                          │ (Publish Durable Queue)          │ (gRPC Authorize)
                                                          ▼                                  │
                                                      RabbitMQ  ──(Manual ACK)──> TicketBooking.Worker
```

---

## 2. Danh sách API, SignalR Hub, GraphQL, gRPC & RabbitMQ

### Tập điểm cuối RESTful API (`TicketBooking.Api`)
| Phương thức | Tuyến đường (Route) | Chức năng | Mã HTTP |
|---|---|---|---|
| `GET` | `/` | Thông tin dịch vụ, SignalR, GraphQL, gRPC & RabbitMQ | `200 OK` |
| `GET` | `/events` | Tra cứu danh sách sự kiện và số vé còn lại | `200 OK` |
| `GET` | `/events/{id}` | Tra cứu chi tiết sự kiện theo ID | `200 OK` / `404 Not Found` |
| `POST` | `/bookings` | Xác thực gRPC, tạo đơn `Pending` và đẩy công việc vào RabbitMQ | `202 Accepted` / `400 Bad Request` / `503 Service Unavailable` |
| `GET` | `/bookings/{id}` | Tra cứu trạng thái yêu cầu đặt vé | `200 OK` / `404 Not Found` |
| `GET` | `/users/{userId}/bookings` | Tra cứu danh sách vé đã đặt của một người dùng | `200 OK` |

### Điểm cuối thời gian thực (SignalR Hub)
- **Tuyến đường:** `/hubs/tickets` (`WatchBooking(string bookingId)` / sự kiện `BookingStatusChanged`).

### Điểm cuối GraphQL (`POST /graphql` & `GET /graphql/schema`)
- **Lược đồ (SDL):** `Event`, `Booking` và `Query` (`events`, `event(id: ID!)`, `bookings(userId: String)`).

### Dịch vụ gRPC nội bộ (`TicketBooking.GrpcService`)
- **Hợp đồng:** `TicketBooking.GrpcService/Protos/booking_validation.proto`
- **Thủ tục:** `ValidateAndPriceBooking`, `AuthorizeBookingConfirmation`.

### Hàng đợi RabbitMQ (`TicketBooking.Contracts` & `TicketBooking.Worker`)
- **Queue bền vững (`durable: true`):** `ticketbooking.booking.jobs`
- **Thông điệp:** `BookingJobMessage` (`ContentType="application/json"`, `Persistent=true`, `MessageId=BookingId`).

---

## 3. Cấu trúc thư mục

```
src/
├── docker-compose.yml                              # Khởi chạy 5 container: rabbitmq, ticket-grpc, ticket-api, ticket-worker, ticket-client
├── TicketBookingSystem.sln                         # Visual Studio Solution
├── .gitignore
├── README.md
├── TicketBooking.Contracts/                        # Hợp đồng thông điệp RabbitMQ & DTO nội bộ (Chapter 06)
│   ├── TicketBooking.Contracts.csproj
│   ├── Internal/BookingInternalContracts.cs
│   └── Messaging/
│       ├── BookingJobMessage.cs
│       └── MessagingNames.cs
├── TicketBooking.GrpcService/                      # Dịch vụ gRPC nội bộ (Chapter 05)
├── TicketBooking.Api/                              # API hướng máy khách + RabbitMQ Producer (Chapter 01-06)
│   ├── Endpoints/
│   │   ├── BookingEndpoints.cs
│   │   ├── GraphqlEndpoints.cs
│   │   └── InternalBookingEndpoints.cs
│   ├── Options/
│   │   ├── GrpcClientOptions.cs
│   │   └── RabbitMqOptions.cs
│   └── Services/
│       ├── GrpcBookingValidationGateway.cs
│       ├── InMemoryBookingStore.cs
│       └── RabbitMqBookingPublisher.cs
├── TicketBooking.Worker/                           # Dịch vụ xử lý nền RabbitMQ Consumer (Chapter 06)
│   ├── Dockerfile
│   ├── Program.cs
│   ├── appsettings.json
│   ├── TicketBooking.Worker.csproj
│   ├── Options/WorkerOptions.cs
│   └── Services/
│       ├── BookingApiSyncClient.cs
│       └── BookingQueueConsumerWorker.cs
└── TicketBooking.Client/                           # Console Client
```

---

## 4. Hướng dẫn biên dịch và chạy thử

### Yêu cầu môi trường
- .NET 10 SDK (`dotnet --version` >= 10.0.x)
- Docker & Docker Compose (để chạy RabbitMQ hoặc toàn bộ hệ thống)

### Cách 1: Chạy bằng Docker Compose (Khuyến nghị)
```bash
docker compose up --build
```
- RabbitMQ Management UI: `http://localhost:15672` (tài khoản mặc định: `guest` / `guest`).
- Ticket API: `http://localhost:5000`.

### Cách 2: Chạy trực tiếp bằng .NET CLI (4 terminal + RabbitMQ Docker)

1. **Biên dịch toàn bộ solution:**
   ```bash
   dotnet build TicketBookingSystem.sln
   ```

2. **Khởi chạy RabbitMQ:**
   ```bash
   docker run --name ticket-rabbitmq --rm -p 5672:5672 -p 15672:15672 rabbitmq:3-management
   ```

3. **Khởi chạy dịch vụ gRPC nội bộ (Terminal 1):**
   ```bash
   dotnet run --project TicketBooking.GrpcService/TicketBooking.GrpcService.csproj --urls http://localhost:5101
   ```

4. **Khởi chạy Ticket API (Terminal 2):**
   ```bash
   dotnet run --project TicketBooking.Api/TicketBooking.Api.csproj --urls http://localhost:5000
   ```

5. **Khởi chạy Booking Worker (Terminal 3 - có thể chạy nhiều instance để kiểm thử Competing Consumers):**
   ```bash
   dotnet run --project TicketBooking.Worker/TicketBooking.Worker.csproj
   ```

6. **Khởi chạy Console Client (Terminal 4):**
   ```bash
   dotnet run --project TicketBooking.Client/TicketBooking.Client.csproj -- http://localhost:5000
   ```
