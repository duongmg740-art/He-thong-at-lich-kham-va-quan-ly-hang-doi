# Hệ thống đặt lịch khám và quản lý hàng đợi

Ứng dụng web cho phép bệnh nhân tìm bác sĩ, chọn khung giờ, đặt hoặc hủy lịch khám và theo dõi số thứ tự. API xử lý yêu cầu đặt lịch nhanh, còn việc cấp số được thực hiện bất đồng bộ qua RabbitMQ. Khi hàng đợi thay đổi, SignalR gửi cập nhật đến trình duyệt.

## Ảnh giao diện khi chạy thử

Ảnh được chụp từ ứng dụng đang chạy local. Ảnh thứ hai minh họa việc chọn bác sĩ và khung giờ còn trống; chưa gửi yêu cầu đặt lịch.

![Tổng quan giao diện đặt lịch và theo dõi hàng đợi](docs/screenshots/clinic-queue-desktop.png)

![Form đặt lịch với bác sĩ và khung giờ đã chọn](docs/screenshots/clinic-queue-booking.png)

## Repo này có gì?

- **API .NET 10:** tra cứu bác sĩ, khung giờ, lịch hẹn và hàng đợi.
- **SQLite + EF Core:** lưu bác sĩ, khung giờ, lịch hẹn, lượt đang phục vụ và các sự kiện chờ gửi.
- **RabbitMQ:** nhận yêu cầu cấp số và chuyển sự kiện thay đổi hàng đợi.
- **SignalR:** cập nhật số đang phục vụ và số bệnh nhân đang chờ theo thời gian thực.
- **Giao diện web tiếng Việt:** đặt lịch và xem tiến độ, được ASP.NET Core phục vụ từ `wwwroot`.
- **Kiểm thử tích hợp:** kiểm tra đặt lịch, sức chứa khung giờ và hủy lịch.

Đây là ứng dụng mẫu chạy trên một máy, không phải hệ thống y tế sẵn sàng triển khai thực tế. Hướng dẫn bên dưới giải thích cấu trúc, luồng xử lý, API và cách chạy.

## Công nghệ và lựa chọn kiến trúc

| Thành phần | Công nghệ | Vai trò |
|---|---|---|
| Backend | ASP.NET Core Minimal API, .NET 10 | HTTP API, phục vụ giao diện và chạy worker |
| Lưu trữ | EF Core, SQLite | Dữ liệu lịch khám và transactional outbox |
| Message broker | RabbitMQ | Tách luồng đặt lịch khỏi luồng cấp số |
| Cập nhật trực tiếp | SignalR | Gửi trạng thái hàng đợi đến các client đang theo dõi |
| Frontend | HTML, CSS, JavaScript | Giao diện đặt lịch và theo dõi hàng đợi |
| Test | xUnit, ASP.NET Core integration testing | Kiểm tra API với SQLite tạm |

### Vì sao dùng RabbitMQ và outbox?

Nếu cấp số ngay trong request HTTP, thời gian phản hồi sẽ phụ thuộc vào xử lý hàng đợi. Nếu chỉ xếp yêu cầu trong bộ nhớ, yêu cầu có thể mất khi ứng dụng khởi động lại. Repo này chọn ghi lịch hẹn và sự kiện cần xử lý vào SQLite trong cùng transaction; một publisher riêng đọc outbox rồi gửi message đến RabbitMQ.

Luồng này giúp API tiếp nhận lịch ngay cả khi RabbitMQ tạm thời không hoạt động. Khi broker sẵn sàng, publisher thử gửi lại các message chưa được xác nhận. Worker chỉ xác nhận message sau khi cập nhật cơ sở dữ liệu. Vì hệ thống có thể gửi lại message sau lỗi hoặc khởi động lại, các consumer cần xử lý message lặp an toàn.

Để giữ phạm vi demo gọn, API và ba hosted service hiện chạy trong cùng một tiến trình. RabbitMQ vẫn tách riêng các luồng bằng exchange, queue và routing key; có thể tách worker thành service riêng khi cần mở rộng.

## Cấu trúc thư mục

```text
.
├── ClinicQueue.slnx
├── compose.yaml
├── src/
│   └── ClinicQueue.Api/
│       ├── Contracts/    # Request, response và message contracts
│       ├── Data/         # EF Core DbContext và dữ liệu khởi tạo
│       ├── Models/       # Bác sĩ, khung giờ, lịch hẹn, hàng đợi, outbox
│       ├── Realtime/     # SignalR hub và quy tắc đặt tên group
│       ├── Services/     # Publisher, queue worker, notification worker
│       ├── wwwroot/      # Giao diện HTML, CSS, JavaScript
│       ├── ApiEndpoints.cs
│       └── Program.cs
└── tests/
    └── ClinicQueue.Api.Tests/
        ├── ClinicApiFactory.cs
        └── AppointmentApiTests.cs
```

### Các thực thể dữ liệu

- `Doctor`: tên, chuyên khoa, phòng khám và mô tả.
- `AppointmentSlot`: bác sĩ, thời gian bắt đầu, sức chứa và số chỗ đã đặt.
- `Appointment`: thông tin đặt khám, khung giờ, số thứ tự và trạng thái.
- `DoctorQueue`: số thứ tự đang phục vụ của một bác sĩ trong một ngày.
- `OutboxMessage`: message cần gửi đến RabbitMQ và thời điểm đã gửi.

Khi khởi tạo lần đầu, ứng dụng tạo ba bác sĩ mẫu và các khung giờ trong bảy ngày tiếp theo. Mỗi ngày có các giờ 09:00, 11:00 và 14:00; mỗi khung giờ có sức chứa năm lượt. Schema được tạo bằng `EnsureCreated`; dự án hiện chưa có EF Core migrations.

## Luồng xử lý chính

1. Trình duyệt tải danh sách bác sĩ qua `GET /doctors`, sau đó lấy khung giờ qua `GET /doctors/{id}/slots`.
2. Khi đặt lịch, API kiểm tra dữ liệu và dùng câu lệnh cập nhật có điều kiện để giữ chỗ, tránh nhận quá sức chứa.
3. Trong cùng transaction, API lưu lịch hẹn ở trạng thái `PendingNumber` và message `appointment.number.requested` vào outbox; API trả `202 Accepted`.
4. Outbox publisher gửi message đã lưu đến RabbitMQ với publisher confirm.
5. Queue Number Worker lấy yêu cầu, cấp số kế tiếp theo bác sĩ/ngày, đổi trạng thái sang `Waiting` và ghi event `queue.updated` vào outbox.
6. Notification Worker nhận event và gửi `QueueUpdated` qua SignalR đến group của hàng đợi hoặc lịch hẹn.
7. Giao diện tải lại trạng thái từ API khi cần; nếu chưa kết nối được SignalR, trang đặt lịch có thể kiểm tra trạng thái yêu cầu định kỳ.

Trạng thái lịch hẹn:

```text
PendingNumber -> Waiting -> Serving -> Completed
       \             \
        +-------------+-> Cancelled
```

Chỉ lịch chưa bắt đầu khám mới được hủy. Lịch đang `Serving` hoặc đã `Completed` sẽ bị từ chối hủy.

## Chạy trên Windows

### Yêu cầu

- .NET 10 SDK.
- Docker Desktop để chạy RabbitMQ bằng Compose, hoặc một RabbitMQ tương thích trên `localhost:5672`.
- Internet cho font và SignalR JavaScript client được tải từ CDN trong giao diện.

Mở PowerShell tại thư mục repo. Khởi động broker:

```powershell
docker compose -f compose.yaml up -d
```

RabbitMQ Management UI: `http://localhost:15672`

- User: `clinicdev`
- Password: `clinicdev-password`

Đây là thông tin dành riêng cho môi trường phát triển local, không dùng trong triển khai thật.

Chạy ứng dụng:

```powershell
dotnet run --project src\ClinicQueue.Api\ClinicQueue.Api.csproj
```

Mở giao diện tại `http://localhost:5190`. Kiểm tra API và kết nối cơ sở dữ liệu tại `http://localhost:5190/health`.

Tắt RabbitMQ khi không dùng:

```powershell
docker compose -f compose.yaml down
```

Nếu RabbitMQ chưa chạy, API vẫn khởi động và lưu lịch cùng outbox vào SQLite. Lịch mới sẽ ở trạng thái `PendingNumber` cho đến khi worker xử lý được message. `/health` chỉ kiểm tra cơ sở dữ liệu, không kiểm tra RabbitMQ.

## API

Các endpoint dùng trực tiếp ở root, không có tiền tố `/api`.

| Method | Route | Mô tả |
|---|---|---|
| `GET` | `/doctors?search=` | Danh sách bác sĩ; tìm theo tên hoặc chuyên khoa |
| `GET` | `/doctors/{doctorId}/slots?date=yyyy-MM-dd` | Khung giờ tương lai của bác sĩ trong ngày |
| `POST` | `/appointments` | Tạo lịch, giữ chỗ và xếp yêu cầu cấp số |
| `GET` | `/appointments/{appointmentId}` | Tra cứu một lịch hẹn |
| `DELETE` | `/appointments/{appointmentId}` | Hủy lịch chưa bắt đầu khám |
| `GET` | `/queues/{doctorId}?date=yyyy-MM-dd` | Số đang phục vụ và danh sách số đang chờ |
| `POST` | `/queues/{doctorId}/next?date=yyyy-MM-dd` | Gọi lượt chờ kế tiếp |
| `GET` | `/health` | Kiểm tra kết nối cơ sở dữ liệu |

`date` là tùy chọn ở các endpoint hàng đợi/khung giờ; mặc định là ngày hiện tại theo giờ local của máy chạy API. Dữ liệu giờ khám mẫu bắt đầu từ ngày kế tiếp.

### Đặt lịch

Lấy `slotId` từ endpoint khung giờ, sau đó gửi:

```json
{
  "patientName": "Nguyen Minh Chau",
  "phone": "0900000000",
  "slotId": 1
}
```

Ví dụ PowerShell:

```powershell
$date = (Get-Date).AddDays(1).ToString("yyyy-MM-dd")
$slots = Invoke-RestMethod "http://localhost:5190/doctors/1/slots?date=$date"
$slot = $slots | Select-Object -First 1

$body = @{
  patientName = "Nguyen Minh Chau"
  phone = "0900000000"
  slotId = $slot.id
} | ConvertTo-Json

$appointment = Invoke-RestMethod -Method Post `
  -Uri "http://localhost:5190/appointments" `
  -ContentType "application/json" `
  -Body $body

$appointment
```

Tạo lịch thành công trả `202 Accepted`; ban đầu `status` thường là `PendingNumber`, sau đó worker chuyển sang `Waiting` khi RabbitMQ hoạt động. Dữ liệu không hợp lệ trả `400`, không tìm thấy khung giờ trả `404`, khung giờ hết chỗ hoặc đã qua trả `409`.

## Realtime với SignalR

Hub nằm tại `/hubs/queue` và cung cấp các phương thức:

- `JoinDoctorQueue(doctorId, date)`: theo dõi hàng đợi của bác sĩ trong ngày.
- `WatchAppointment(appointmentId)`: nhận cập nhật của một lịch hẹn.

Client nhận event `QueueUpdated`. Thông tin gửi đến group bác sĩ gồm số thứ tự, số đang phục vụ, số đang chờ và trạng thái; thông tin gửi riêng đến group lịch hẹn kèm mã lịch. Giao diện dùng SignalR để cập nhật, đồng thời đọc lại lịch từ API để tránh bỏ lỡ event đến trước khi client tham gia group.

## Kiểm thử

Chạy toàn bộ kiểm thử từ thư mục repo:

```powershell
dotnet test ClinicQueue.slnx
```

Các kiểm thử hiện có bao gồm:

- Đặt lịch làm giảm một chỗ; hủy lịch trả lại chỗ.
- Từ chối yêu cầu thiếu tên bệnh nhân.
- Từ chối lượt đặt vượt quá sức chứa với `409 Conflict`.

Test dùng SQLite tạm, không cần RabbitMQ. RabbitMQ worker và luồng SignalR end-to-end cần được kiểm tra thêm khi broker đang chạy.

## Giới hạn và lưu ý triển khai

- Đây là bản demo chưa có đăng nhập, phân quyền bác sĩ hoặc xác minh bệnh nhân. Không dùng dữ liệu bệnh nhân thật.
- Tên và số điện thoại được lưu trong SQLite; endpoint tra cứu lịch chưa có cơ chế xác thực quyền truy cập.
- SQLite và `EnsureCreated` phù hợp cho chạy thử một máy. Triển khai nhiều instance cần database dùng chung, migrations, kiểm soát cạnh tranh cấp số và backup.
- Outbox/RabbitMQ hỗ trợ gửi lại message; consumer và client cần chấp nhận event lặp.
- Cấu hình RabbitMQ trong `appsettings.json` và `compose.yaml` chỉ dành cho local. Cần chuyển credential sang secret/environment config khi triển khai.
- Compose hiện không khai báo volume cho RabbitMQ; khi xóa container, dữ liệu broker có thể mất. SQLite database được `.gitignore` loại khỏi Git.
- Thời gian khung khám dùng múi giờ local của máy chạy API.
