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
- **Ticket API (`TicketBooking.Api`):** Xây dựng bằng ASP.NET Core Minimal API trên nền **.NET 10**. Cung cấp đầy đủ các RESTful endpoint phục vụ tra cứu sự kiện và tiếp nhận đặt vé.
- **Client (`TicketBooking.Client`):** Ứng dụng Console giao tiếp với Ticket API qua giao thức HTTP, kiểm tra phản hồi thành công và xử lý lỗi có cấu trúc.
- *(Các thành phần RabbitMQ, Background Worker và Database sẽ được tích hợp tiếp theo tiến độ các tuần học tiếp theo).*

---

## 2. Danh sách API (Theo yêu cầu đề tài)

| Phương thức | Tuyến đường (Route) | Chức năng | Mã HTTP thành công |
|---|---|---|---|
| `GET` | `/` | Kiểm tra trạng thái hoạt động của API | `200 OK` |
| `GET` | `/events` | Tra cứu danh sách sự kiện và số vé còn lại | `200 OK` |
| `GET` | `/events/{id}` | Tra cứu chi tiết sự kiện theo ID | `200 OK` / `404 Not Found` |
| `POST` | `/bookings` | Gửi yêu cầu đặt vé (khởi tạo với trạng thái `Pending`) | `201 Created` / `400 Bad Request` |
| `GET` | `/bookings/{id}` | Tra cứu trạng thái yêu cầu đặt vé | `200 OK` / `404 Not Found` |
| `GET` | `/users/{userId}/bookings` | Tra cứu danh sách vé đã đặt của một người dùng | `200 OK` |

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
│   ├── Program.cs                  # Khởi tạo WebApplication & Minimal API routes
│   ├── appsettings.json            # Cấu hình môi trường & logging
│   ├── TicketBooking.Api.csproj
│   └── Models/
│       └── Contracts.cs            # DTOs: EventDto, CreateBookingRequest, BookingDto, ApiError
└── TicketBooking.Client/
    ├── Dockerfile                  # Container hóa Client (.NET 10)
    ├── Program.cs                  # Luồng gọi API và kịch bản kiểm thử lỗi
    ├── TicketBooking.Client.csproj
    └── Models/
        └── Contracts.cs            # Data Contracts phía Client
```

---

## 4. Hướng dẫn cài đặt, biên dịch và chạy

### Yêu cầu môi trường
- .NET 10 SDK
- (Tùy chọn) Docker & Docker Compose

### Cách 1: Chạy trực tiếp bằng .NET CLI

1. **Biên dịch mã nguồn:**
   ```bash
   dotnet build TicketBooking.Api/TicketBooking.Api.csproj
   dotnet build TicketBooking.Client/TicketBooking.Client.csproj
   ```

2. **Khởi chạy Ticket API:**
   Mở terminal thứ nhất:
   ```bash
   dotnet run --project TicketBooking.Api/TicketBooking.Api.csproj --urls http://localhost:5000
   ```

3. **Khởi chạy Console Client:**
   Mở terminal thứ hai:
   ```bash
   dotnet run --project TicketBooking.Client/TicketBooking.Client.csproj -- http://localhost:5000
   ```

### Cách 2: Khởi chạy bằng Docker Compose
```bash
docker compose up --build
```
Client sẽ tự động kết nối với API qua Docker Network `ticket-network` bằng service name `http://ticket-api:8080`.
