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
- **Chapter 03 (Mới nhất):** Tích hợp kênh truyền thông thời gian thực với **SignalR Hub** (`/hubs/tickets`). REST API đảm nhiệm tạo và đọc tài nguyên, trong khi SignalR đẩy thông báo cập nhật trạng thái bất đồng bộ (`Pending` -> `Processing` -> `Confirmed` / `Rejected`) và cập nhật số vé còn lại theo nhóm (`Group`).

---

## 2. Danh sách API & SignalR Hub (Theo yêu cầu đề tài)

### Tập điểm cuối RESTful API
| Phương thức | Tuyến đường (Route) | Chức năng | Mã HTTP thành công |
|---|---|---|---|
| `GET` | `/` | Kiểm tra trạng thái hoạt động của API và thông tin SignalR Hub | `200 OK` |
| `GET` | `/events` | Tra cứu danh sách sự kiện và số vé còn lại | `200 OK` |
| `GET` | `/events/{id}` | Tra cứu chi tiết sự kiện theo ID | `200 OK` / `404 Not Found` |
| `POST` | `/bookings` | Gửi yêu cầu đặt vé (khởi tạo trạng thái `Pending` và kích hoạt luồng xử lý nền) | `201 Created` / `400 Bad Request` |
| `GET` | `/bookings/{id}` | Tra cứu trạng thái yêu cầu đặt vé | `200 OK` / `404 Not Found` |
| `GET` | `/users/{userId}/bookings` | Tra cứu danh sách vé đã đặt của một người dùng | `200 OK` |

### Điểm cuối thời gian thực (SignalR Hub)
- **Tuyến đường:** `/hubs/tickets`
- **Phương thức Hub (Client gọi lên Server):** `WatchBooking(string bookingId)` $\rightarrow$ Gia nhập nhóm theo dõi `booking:{bookingId}`.
- **Sự kiện đẩy từ Server về Client:** `BookingStatusChanged` $\rightarrow$ Nhận đối tượng `BookingStatusMessage` (gồm `BookingId`, `Status`, `Message`, `UpdatedAt`).

---

## 3. Cấu trúc thư mục

```
src/
├── docker-compose.yml              # Khởi chạy toàn bộ hệ thống bằng Docker
├── TicketBookingSystem.sln         # Visual Studio Solution
├── .gitignore                      # Loại bỏ thư mục build/cache
├── README.md                       # Tài liệu hướng dẫn
├── TicketBooking.Api/
│   ├── Dockerfile                  # Container hóa Ticket API (.NET 10)
│   ├── Program.cs                  # Khởi tạo WebApplication, Minimal API routes & SignalR Hub
│   ├── appsettings.json            # Cấu hình môi trường & logging
│   ├── TicketBooking.Api.csproj
│   ├── Hubs/
│   │   └── TicketHub.cs            # SignalR Hub và quy ước nhóm theo dõi
│   └── Models/
│       └── Contracts.cs            # DTOs: EventDto, CreateBookingRequest, BookingDto, BookingStatusMessage, ApiError
└── TicketBooking.Client/
    ├── Dockerfile                  # Container hóa Client (.NET 10)
    ├── Program.cs                  # Luồng gọi REST API kết hợp lắng nghe SignalR
    ├── TicketBooking.Client.csproj
    └── Models/
        └── Contracts.cs            # Data Contracts phía Client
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

### Luồng hoạt động hiển thị ở Client:
1. Client thiết lập kết nối SignalR Hub tới `http://localhost:5000/hubs/tickets` với cơ chế `WithAutomaticReconnect()`.
2. Client gọi REST `GET /events` lấy danh sách sự kiện và số vé còn lại.
3. Client gửi REST `POST /bookings` tạo đơn vé (nhận phản hồi `201 Created`, trạng thái `Pending`).
4. Client gọi `WatchBooking` trên Hub để tham gia nhóm nhận thông báo của riêng đơn đặt vé đó.
5. Máy chủ xử lý bất đồng bộ ở nền và đẩy thông báo qua SignalR:
   - `Pending` $\rightarrow$ `Processing` (Đang kiểm tra và xử lý)
   - `Processing` $\rightarrow$ `Confirmed` (Xác nhận đặt vé thành công và trừ vé tồn kho)
6. Client đồng bộ lại trạng thái cuối cùng qua REST `GET /bookings/{id}` và kiểm tra số vé đã trừ tại `GET /events/{id}`.

### Cách 2: Khởi chạy bằng Docker Compose
```bash
docker compose up --build
```
Client sẽ tự động kết nối với API qua Docker Network `ticket-network` bằng service name `http://ticket-api:8080`.
