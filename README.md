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
- **Giao diện web tiếng Việt:** bệnh nhân đặt/tra cứu/hủy lịch; nhân viên đăng nhập để quản lý hàng đợi.
- **Xác thực:** cookie phiên cho nhân viên và mã truy cập riêng cho từng lịch hẹn của bệnh nhân.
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
- Cấu hình tên đăng nhập và mật khẩu nhân viên qua biến môi trường trước khi chạy.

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
$env:StaffAuth__Username = "staff"
$securePassword = Read-Host "Nhap mat khau nhan vien (toi thieu 12 ky tu)" -AsSecureString
$passwordPointer = [Runtime.InteropServices.Marshal]::SecureStringToBSTR($securePassword)
try {
 $env:StaffAuth__Password = [Runtime.InteropServices.Marshal]::PtrToStringBSTR($passwordPointer)
} finally {
 [Runtime.InteropServices.Marshal]::ZeroFreeBSTR($passwordPointer)
}
dotnet run --project src\ClinicQueue.Api\ClinicQueue.Api.csproj
```

Mở giao diện bệnh nhân tại `http://localhost:5190`, bảng điều khiển nhân viên tại `http://localhost:5190/staff.html`. Kiểm tra API và kết nối cơ sở dữ liệu tại `http://localhost:5190/health`.

Tài khoản nhân viên lấy từ `StaffAuth__Username` và `StaffAuth__Password`; mật khẩu phải dài ít nhất 12 ký tự. Không ghi mật khẩu vào source control. Môi trường triển khai cần cấp các giá trị này bằng secret manager và chạy qua HTTPS. Mã truy cập lịch dùng ASP.NET Core Data Protection; khi triển khai, cần giữ an toàn và duy trì key ring để các mã đã cấp tiếp tục hợp lệ sau khi ứng dụng khởi động lại.

Tắt RabbitMQ khi không dùng:

```powershell
docker compose -f compose.yaml down
```

Nếu RabbitMQ chưa chạy, API vẫn khởi động và lưu lịch cùng outbox vào SQLite. Lịch mới sẽ ở trạng thái `PendingNumber` cho đến khi worker xử lý được message. `/health/live` chỉ xác nhận tiến trình đang chạy; `/health/ready` và `/health` kiểm tra SQLite lẫn khả năng kết nối RabbitMQ. Khi broker lỗi, readiness trả `503`. Nếu lịch `PendingNumber` hoặc outbox message chưa gửi tồn tại quá 120 giây, phản hồi health trả `200` với `status: degraded` và danh sách `warnings` để cảnh báo mà không tự loại API khỏi hệ thống nhận request.

## API

Các endpoint dùng trực tiếp ở root, không có tiền tố `/api`.

| Method | Route | Mô tả |
|---|---|---|
| `GET` | `/doctors?search=` | Danh sách bác sĩ; tìm theo tên hoặc chuyên khoa |
| `GET` | `/doctors/{doctorId}/slots?date=yyyy-MM-dd` | Khung giờ tương lai của bác sĩ trong ngày |
| `POST` | `/appointments` | Tạo lịch, giữ chỗ và xếp yêu cầu cấp số |
| `GET` | `/appointments/{appointmentId}` | Tra cứu lịch (cần header `X-Appointment-Access-Token`) |
| `DELETE` | `/appointments/{appointmentId}` | Hủy lịch (cần header `X-Appointment-Access-Token`) |
| `GET` | `/queues/{doctorId}?date=yyyy-MM-dd` | Số đang phục vụ và danh sách số đang chờ |
| `POST` | `/staff/login` | Đăng nhập nhân viên; đặt cookie phiên, giới hạn 5 lần/phút/IP |
| `GET` | `/staff/session` | Kiểm tra phiên đăng nhập nhân viên |
| `POST` | `/staff/logout` | Đăng xuất nhân viên |
| `GET` | `/staff/queues/{doctorId}?date=yyyy-MM-dd` | Hàng đợi chi tiết, chỉ dành cho nhân viên đã đăng nhập |
| `POST` | `/queues/{doctorId}/next?date=yyyy-MM-dd` | Gọi lượt chờ kế tiếp; cần phiên nhân viên |
| `POST` | `/queues/{doctorId}/complete?date=yyyy-MM-dd` | Kết thúc lượt đang khám; cần phiên nhân viên |
| `GET` | `/health/live` | Liveness: kiểm tra tiến trình API |
| `GET` | `/health/ready` | Readiness: kiểm tra database, RabbitMQ và backlog |
| `GET` | `/health` | Bí danh readiness, giữ tương thích với đường dẫn cũ |

`date` là tùy chọn ở các endpoint hàng đợi/khung giờ; mặc định là ngày hiện tại theo giờ local của máy chạy API. Dữ liệu giờ khám mẫu bắt đầu từ ngày kế tiếp.

Các API công khai chỉ cho phép đặt lịch, xem bác sĩ/khung giờ và theo dõi thông tin hàng đợi đã được giới hạn. API xem chi tiết/hủy lịch yêu cầu mã truy cập riêng; API có thông tin bệnh nhân và thao tác vận hành yêu cầu phiên nhân viên.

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

Tạo lịch thành công trả `202 Accepted` với đối tượng `appointment` và `accessToken`. Giao diện hiển thị cả mã lịch và mã truy cập; hãy giữ riêng tư mã truy cập vì nó cho phép xem/hủy lịch. Ban đầu `appointment.status` thường là `PendingNumber`, sau đó worker chuyển sang `Waiting` khi RabbitMQ hoạt động. Dữ liệu không hợp lệ trả `400`, không tìm thấy khung giờ trả `404`, khung giờ hết chỗ hoặc đã qua trả `409`.

Nhân viên đăng nhập tại `/staff.html`. Bảng này hiển thị tên và số điện thoại của bệnh nhân đang chờ, đồng thời có thao tác gọi lượt và kết thúc lượt khám. Các API vận hành trả `401 Unauthorized` nếu chưa đăng nhập.

## Realtime với SignalR

Hub nằm tại `/hubs/queue` và cung cấp các phương thức:

- `JoinDoctorQueue(doctorId, date)`: theo dõi hàng đợi của bác sĩ trong ngày.
- `WatchAppointment(appointmentId, accessToken)`: nhận cập nhật riêng của lịch khi cung cấp đúng mã truy cập.

Client nhận event `QueueUpdated`. Thông tin gửi đến group bác sĩ gồm số thứ tự, số đang phục vụ, số đang chờ và trạng thái; thông tin gửi riêng đến group lịch hẹn kèm mã lịch. Giao diện dùng SignalR để cập nhật, đồng thời đọc lại lịch từ API để tránh bỏ lỡ event đến trước khi client tham gia group.

## Kiểm thử

Chạy toàn bộ kiểm thử từ thư mục repo:

```powershell
dotnet test ClinicQueue.slnx
```

Các kiểm thử hiện có bao gồm:

- Đặt lịch làm giảm một chỗ; hủy lịch trả lại chỗ.
- Từ chối yêu cầu thiếu tên bệnh nhân.
- Chấp nhận số Việt Nam 10 chữ số, đầu số `+84` và định dạng có dấu phân cách; từ chối số sai định dạng.
- Từ chối lượt đặt vượt quá sức chứa với `409 Conflict`.
- Kiểm tra đặt chỗ đồng thời không vượt quá sức chứa khung giờ.
- Cấp số idempotent, ghi notification vào outbox và kiểm tra chuyển lượt kế tiếp/kết thúc lượt cuối.
- Kết thúc lượt đang khám và từ chối khi không có lượt hiện hành.
- Bảo vệ API nhân viên bằng phiên đăng nhập và giới hạn truy cập lịch bằng mã riêng.
- Kiểm tra liveness/readiness, tình trạng RabbitMQ và cảnh báo backlog `PendingNumber`/outbox.

Các test mặc định dùng SQLite tạm, không cần RabbitMQ. Một test tích hợp tùy chọn khởi chạy hosted worker thật để xác nhận cấp số qua broker; chạy test đó khi RabbitMQ đang hoạt động:

```powershell
$env:RABBITMQ_TEST_HOST = "localhost"
dotnet test ClinicQueue.slnx --filter "FullyQualifiedName~RabbitMq_worker"
```

Có thể đặt `RABBITMQ_TEST_USERNAME` và `RABBITMQ_TEST_PASSWORD` nếu broker dùng credential khác giá trị local mặc định. Test RabbitMQ tự bỏ qua nếu không đặt `RABBITMQ_TEST_HOST`; các test còn lại vẫn chạy bình thường. Kiểm thử SignalR hiện bao gồm xác thực quyền tham gia group lịch hẹn; nên chạy thêm smoke test realtime trên broker local trước khi triển khai.

## Giới hạn và lưu ý triển khai

- Đây là bản demo có một tài khoản nhân viên cấu hình khi chạy; chưa có quản lý nhiều tài khoản, phân quyền theo bác sĩ hoặc xác minh bệnh nhân bằng SMS/email. Cần đánh giá thêm trước khi dùng dữ liệu thật.
- Tên và số điện thoại được lưu trong SQLite. Bảo vệ key ring Data Protection và tài khoản nhân viên; dùng HTTPS và secret manager khi triển khai.
- SQLite và `EnsureCreated` phù hợp cho chạy thử một máy. Triển khai nhiều instance cần database dùng chung, migrations, kiểm soát cạnh tranh cấp số và backup.
- Outbox/RabbitMQ hỗ trợ gửi lại message; consumer và client cần chấp nhận event lặp.
- Cấu hình RabbitMQ trong `appsettings.json` và `compose.yaml` chỉ dành cho local. Cần chuyển credential sang secret/environment config khi triển khai.
- Compose hiện không khai báo volume cho RabbitMQ; khi xóa container, dữ liệu broker có thể mất. SQLite database được `.gitignore` loại khỏi Git.
- Thời gian khung khám dùng múi giờ local của máy chạy API.
