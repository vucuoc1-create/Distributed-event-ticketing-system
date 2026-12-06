# Đề tài 03: Hệ thống đặt vé sự kiện phân tán

Dự án thuộc học phần **Phát triển ứng dụng phân tán**.

---

## 1. Kiến trúc hệ thống
Hệ thống tuân thủ kiến trúc phân tán quy định trong đề tài:
```
Client -> Ticket API -> RabbitMQ -> Booking Worker -> Database
             |                                           |
             +----------------- Database <---------------+
```

### Hiện trạng triển khai (Theo tiến độ học phần):
- **Chapter 01:** Khởi tạo kiến trúc phân tán cơ bản với 2 tiến trình độc lập (`TicketBooking.Api` và `TicketBooking.Client`) giao tiếp qua HTTP.
- **Chapter 02:** Chuẩn hóa RESTful API theo tài nguyên, tách DTOs, kiểm tra hợp lệ tại biên và chuẩn hóa mã trạng thái HTTP (`200`, `201`, `400`, `404`).
- **Chapter 03:** Tích hợp kênh truyền thông thời gian thực với **SignalR Hub** (`/hubs/tickets`). REST API đảm nhiệm tạo và đọc tài nguyên, còn SignalR đẩy thông báo cập nhật trạng thái bất đồng bộ (`Pending` -> `Processing` -> `Confirmed` / `Rejected`) theo nhóm (`Group`).
- **Chapter 04 (Mới nhất):** Bổ sung kiểu API truy vấn linh hoạt **GraphQL** (`POST /graphql`) chạy song song cùng REST và SignalR. Giải quyết các bài toán *Over-fetching* (chọn đúng trường cần thiết cho màn hình Mobile), *Under-fetching* (truy vấn lồng `event -> bookings` trong 1 request cho Dashboard), hỗ trợ tham số lọc (`event(id)`, `bookings(userId)`), và kiểm tra hợp lệ theo lược đồ SDL.

---

## 2. Danh sách API, SignalR Hub & GraphQL

### Tập điểm cuối RESTful API
| Phương thức | Tuyến đường (Route) | Chức năng | Mã HTTP thành công |
|---|---|---|---|
| `GET` | `/` | Kiểm tra trạng thái hoạt động, thông tin SignalR Hub & GraphQL | `200 OK` |
| `GET` | `/events` | Tra cứu danh sách sự kiện và số vé còn lại | `200 OK` |
| `GET` | `/events/{id}` | Tra cứu chi tiết sự kiện theo ID | `200 OK` / `404 Not Found` |
| `POST` | `/bookings` | Gửi yêu cầu đặt vé (khởi tạo trạng thái `Pending` và kích hoạt luồng xử lý nền) | `201 Created` / `400 Bad Request` |
| `GET` | `/bookings/{id}` | Tra cứu trạng thái yêu cầu đặt vé | `200 OK` / `404 Not Found` |
| `GET` | `/users/{userId}/bookings` | Tra cứu danh sách vé đã đặt của một người dùng | `200 OK` |

### Điểm cuối thời gian thực (SignalR Hub)
- **Tuyến đường:** `/hubs/tickets`
- **Phương thức Hub (Client gọi lên Server):** `WatchBooking(string bookingId)` $\rightarrow$ Gia nhập nhóm theo dõi `booking:{bookingId}`.
- **Sự kiện đẩy từ Server về Client:** `BookingStatusChanged` $\rightarrow$ Nhận đối tượng `BookingStatusMessage` (`BookingId`, `Status`, `Message`, `UpdatedAt`).

### Điểm cuối GraphQL (`POST /graphql` & `GET /graphql/schema`)
- **Lược đồ (SDL):** Định nghĩa các kiểu `Event`, `Booking` và `Query` (`events`, `event(id: ID!)`, `bookings(userId: String)`).
- **Truy vấn mẫu rút gọn (tránh Over-fetching):**
  ```graphql
  query {
    events {
      id
      title
      availableTickets
    }
  }
  ```
- **Truy vấn mẫu lồng nhau (tránh Under-fetching):**
  ```graphql
  query {
    event(id: 1) {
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
  ```

---

## 3. Cấu trúc thư mục

```
src/
├── docker-compose.yml                  # Khởi chạy toàn bộ hệ thống bằng Docker
├── TicketBookingSystem.sln             # Visual Studio Solution
├── .gitignore                          # Loại bỏ thư mục build/cache
├── README.md                           # Tài liệu hướng dẫn
├── TicketBooking.Api/
│   ├── Dockerfile                      # Container hóa Ticket API (.NET 10)
│   ├── Program.cs                      # WebApplication, Minimal API, SignalR Hub & GraphQL endpoint
│   ├── appsettings.json                # Cấu hình môi trường & logging
│   ├── TicketBooking.Api.csproj
│   ├── GraphQL/
│   │   └── TicketGraphqlExecutor.cs    # Lược đồ SDL, parser, validator & resolver GraphQL
│   ├── Hubs/
│   │   └── TicketHub.cs                # SignalR Hub và quy ước nhóm theo dõi
│   └── Models/
│       └── Contracts.cs                # DTOs & GraphQL Contracts
└── TicketBooking.Client/
    ├── Dockerfile                      # Container hóa Client (.NET 10)
    ├── Program.cs                      # Luồng REST + SignalR + GraphQL Client
    ├── TicketBooking.Client.csproj
    └── Models/
        └── Contracts.cs                # Data Contracts phía Client
```

---

## 4. Hướng dẫn biên dịch và chạy thử

### Yêu cầu môi trường
- .NET 10 SDK (`dotnet --version` >= 10.0.x)
- (Tùy chọn) Docker & Docker Compose

### Cách 1: Chạy trực tiếp bằng .NET CLI

1. **Biên dịch toàn bộ mã nguồn:**
   ```bash
   dotnet build TicketBooking.Api/TicketBooking.Api.csproj
   dotnet build TicketBooking.Client/TicketBooking.Client.csproj
   ```

2. **Khởi chạy Ticket API:**
   Mở cửa sổ terminal thứ nhất:
   ```bash
   dotnet run --project TicketBooking.Api/TicketBooking.Api.csproj --urls http://localhost:5000
   ```

3. **Khởi chạy Console Client:**
   Mở cửa sổ terminal thứ hai:
   ```bash
   dotnet run --project TicketBooking.Client/TicketBooking.Client.csproj -- http://localhost:5000
   ```

### Cách 2: Khởi chạy bằng Docker Compose
```bash
docker compose up --build
```
Client sẽ tự động kết nối với API qua Docker Network `ticket-network` bằng service name `http://ticket-api:8080`.
