# Hệ thống đặt lịch khám và quản lý hàng đợi

MVP theo đề tài 09: bệnh nhân tra cứu bác sĩ, chọn khung giờ, đặt hoặc hủy lịch, nhận số thứ tự do worker xử lý bất đồng bộ và xem tiến độ hàng đợi qua SignalR.

## Phân tích hướng triển khai

| Hướng | Ưu điểm | Hạn chế | Đánh giá |
|---|---|---|---|
| Xử lý cấp số trực tiếp trong API | Ít thành phần, dễ bắt đầu | Request đặt lịch phụ thuộc worker/logic cấp số; khó chịu tải đột biến | Không chọn |
| Xếp hàng trong bộ nhớ | Làm mẫu nhanh | Mất yêu cầu khi ứng dụng khởi động lại, không chia sẻ giữa nhiều instance | Không chọn |
| RabbitMQ + outbox + worker + SignalR | Tách request khỏi xử lý cấp số, message bền vững, dễ mở rộng consumer | Cần vận hành broker; phải xử lý retry và message lặp | Chọn cho đề tài |

### Kiến trúc hiện thực

```text
Trình duyệt
  ├─ HTTP ─> ASP.NET Core API ─> SQLite
  │                              └─ Outbox (cùng transaction với lịch hẹn)
  └─ SignalR <─ Notification Worker <─ RabbitMQ: queue.updated

Outbox Publisher ─> RabbitMQ: appointment.number.requested
                         └─ Queue Number Worker ─> SQLite + outbox queue.updated
```

Ba hosted service chạy trong cùng ứng dụng để đơn giản hóa triển khai đồ án; các hàng đợi và routing key đã tách riêng để có thể tách worker thành service độc lập sau này. Outbox giữ yêu cầu trong cơ sở dữ liệu khi RabbitMQ tạm thời không sẵn sàng; publisher đánh dấu đã gửi sau publisher confirm. Consumer cấp số xử lý tuần tự, chỉ ack sau khi lưu giao dịch; lỗi tạm thời được đưa lại hàng đợi, message sai định dạng đi vào dead-letter queue. Việc phát event có ngữ nghĩa ít nhất một lần, vì vậy client/consumer nên chấp nhận thông báo lặp.

SQLite phù hợp cho bản chạy thử một máy; khi triển khai nhiều instance nên chuyển sang PostgreSQL/SQL Server và dùng migrations. Dữ liệu lịch khám mẫu được tạo khi khởi động lần đầu. Đây là đồ án mẫu, chưa có đăng nhập, phân quyền bác sĩ, xác thực danh tính bệnh nhân, hay cơ chế ẩn danh dữ liệu cá nhân; không dùng với dữ liệu bệnh nhân thật.

## Thành phần và dữ liệu

- **.NET 10 / Minimal API:** API đặt lịch và tra cứu.
- **EF Core + SQLite:** bác sĩ, khung giờ, lịch hẹn, trạng thái hàng đợi, outbox.
- **RabbitMQ:** yêu cầu cấp số `appointment.number.requested`; event `queue.updated`.
- **SignalR:** phát `QueueUpdated` đến nhóm theo bác sĩ/ngày và lịch hẹn.
- **Web tĩnh:** giao diện tiếng Việt responsive, được ASP.NET Core phục vụ từ `wwwroot`.

Các thực thể chính: `Doctor`, `AppointmentSlot`, `Appointment`, `DoctorQueue`, `OutboxMessage`. Số chỗ được giữ bằng câu lệnh cập nhật có điều kiện trong transaction, tránh nhận vượt quá sức chứa khi nhiều lượt đặt cùng lúc.

## API

| Method | Route | Mô tả |
|---|---|---|
| `GET` | `/doctors?search=` | Tìm bác sĩ/chuyên khoa |
| `GET` | `/doctors/{id}/slots?date=yyyy-MM-dd` | Khung giờ còn chỗ |
| `POST` | `/appointments` | Tạo lịch, ghi outbox, trả `202 Accepted` |
| `DELETE` | `/appointments/{id}` | Hủy lịch chưa khám |
| `GET` | `/appointments/{id}` | Tra cứu lịch hẹn |
| `GET` | `/queues/{doctorId}?date=yyyy-MM-dd` | Lượt đang phục vụ và danh sách số đang chờ |
| `POST` | `/queues/{doctorId}/next?date=yyyy-MM-dd` | Bác sĩ gọi lượt kế tiếp (API mở rộng) |
| `GET` | `/health` | Kiểm tra API và kết nối cơ sở dữ liệu |
| SignalR | `/hubs/queue` | `JoinDoctorQueue(doctorId, date)`, `WatchAppointment(appointmentId)` |

Payload đặt lịch:

```json
{
  "patientName": "Nguyễn Minh Châu",
  "phone": "0900000000",
  "slotId": 1
}
```

Trạng thái lịch hẹn: `PendingNumber` → `Waiting` → `Serving` → `Completed`; lịch có thể chuyển sang `Cancelled` trước khi lượt khám bắt đầu.

## Chạy trên Windows

Yêu cầu: .NET 10 SDK. Để cấp số và nhận cập nhật realtime, cần Docker Desktop hoặc một RabbitMQ tương thích trên `localhost:5672`. Trong phiên tạo dự án này .NET 10 đã có; Git và Docker chưa có trong PATH.

1. Tại thư mục dự án, khởi động RabbitMQ:

   ```powershell
   docker compose -f compose.yaml up -d
   ```

   RabbitMQ Management UI: `http://localhost:15672` (thông tin đăng nhập **chỉ dành cho phát triển local**: `clinicdev` / `clinicdev-password`).

2. Chạy ứng dụng:

   ```powershell
   dotnet run --project src\ClinicQueue.Api\ClinicQueue.Api.csproj
   ```

3. Mở `http://localhost:5190`. OpenAPI health check: `http://localhost:5190/health`.

Nếu RabbitMQ chưa chạy, API vẫn khởi động và lưu yêu cầu trong outbox; lịch mới sẽ ở trạng thái `PendingNumber` cho tới khi broker/worker hoạt động. Mã kết nối thử lại và ghi lỗi vào log. Script SignalR client và font giao diện tải từ CDN nên giao diện realtime cần Internet; API vẫn hoạt động không phụ thuộc các tài nguyên này.

Chạy kiểm thử tích hợp (dùng SQLite tạm và không cần RabbitMQ):

```powershell
dotnet test ClinicQueue.slnx
```

## Kiểm tra nhanh API

```powershell
Invoke-RestMethod http://localhost:5190/doctors
Invoke-RestMethod 'http://localhost:5190/doctors/1/slots?date=2026-12-01'
Invoke-RestMethod http://localhost:5190/health
```

Tạo lịch với `slotId` lấy từ API khung giờ:

```powershell
$body = @{
  patientName = "Nguyễn Minh Châu"
  phone = "0900000000"
  slotId = 1
} | ConvertTo-Json
Invoke-RestMethod -Method Post -Uri http://localhost:5190/appointments `
  -ContentType "application/json" -Body $body
```

## Mốc commit theo yêu cầu

Danh sách dưới đây là **kế hoạch chia nhỏ nội dung commit**, không phải bằng chứng rằng các commit đã được tạo vào những ngày này. Do hiện tại đã là **30/11/2026**, không thể trung thực ghi lại hoạt động cho 17–29/11 bằng cách sửa ngày commit. Các mốc trong quá khứ chỉ có thể dùng làm nhật ký/kế hoạch; commit thực tế phải mang thời gian tạo thật.

| Mốc dự kiến | Nội dung commit |
|---|---|
| 17/11 | `chore: scaffold .NET 10 clinic API` |
| 17/11 | `feat: define doctor and appointment entities` |
| 18/11 | `feat: model clinic data with EF Core` |
| 18/11 | `feat: seed doctors and appointment slots` |
| 19/11 | `feat: add doctor directory endpoint` |
| 20/11 | `feat: expose available appointment slots` |
| 20/11 | `feat: validate appointment booking requests` |
| 21/11 | `feat: reserve appointment capacity atomically` |
| 22/11 | `feat: add appointment lookup and cancellation` |
| 23/11 | `docs: document API and local setup` |
| 24/11 | `chore: add local RabbitMQ service` |
| 24/11 | `feat: persist booking events in an outbox` |
| 25/11 | `feat: publish outbox messages to RabbitMQ` |
| 26/11 | `feat: assign queue numbers asynchronously` |
| 26/11 | `feat: make queue processing retryable` |
| 27/11 | `feat: expose live queue status` |
| 28/11 | `feat: add next-patient workflow` |
| 29/11 | `feat: broadcast queue updates with SignalR` |
| 30/11 | `feat: add Vietnamese booking interface` |
| 01/12 | `docs: finalize run and GitHub instructions` |

Mốc 17–23/11 có 10 nội dung, mốc 24–30/11 có 9 nội dung, và 01/12 có một mốc hoàn thiện. Đây là phân rã công việc để tham khảo, **không nên tạo commit lùi ngày để biến nó thành lịch sử giả**. Những commit được tạo từ bây giờ sẽ nằm trong tuần hiện tại theo thời gian thật; nếu tiêu chí chấm điểm yêu cầu 9 commit trong từng tuần đã qua, hãy trao đổi với giảng viên thay vì làm sai lệch lịch sử.

## Đưa dự án lên GitHub

1. Cài **Git for Windows** nếu `git --version` chưa chạy được, rồi mở PowerShell tại thư mục dự án.
2. Tạo một repository GitHub **trống** (không khởi tạo README, license hay `.gitignore` ở GitHub).
3. Khởi tạo và tạo commit đầu tiên với mã hiện tại:

   ```powershell
   git init -b main
   git add .
   git status
   git commit -m "feat: implement clinic booking and queue MVP"
   ```

4. Thay `<username>` và `<repository>` bằng tài khoản/repository của bạn:

   ```powershell
   git remote add origin https://github.com/<username>/<repository>.git
   git push -u origin main
   ```

5. Đăng nhập GitHub khi Git Credential Manager yêu cầu. Không đưa token/password vào URL hoặc commit. Kiểm tra trên GitHub rằng `clinic-queue.db`, `bin/`, `obj/` không được đẩy lên.

Vì Git chưa được cài trên máy trong phiên này nên chưa thể khởi tạo repository/commit hoặc push thay bạn. Sau khi cài Git, có thể phát triển tiếp bằng các commit **mới, có ngày thật** theo từng phần trong bảng phía trên.
