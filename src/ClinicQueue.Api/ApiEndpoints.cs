using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using ClinicQueue.Api.Contracts;
using ClinicQueue.Api.Data;
using ClinicQueue.Api.Models;
using ClinicQueue.Api.Services;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace ClinicQueue.Api;

public static class ApiEndpoints
{
    public static void MapClinicApi(this WebApplication app)
    {
        app.MapGet("/doctors", async (string? search, ClinicDbContext db, CancellationToken cancellationToken) =>
        {
            var doctors = db.Doctors.AsNoTracking();
            if (!string.IsNullOrWhiteSpace(search))
            {
                var term = search.Trim();
                doctors = doctors.Where(doctor =>
                    doctor.Name.Contains(term) || doctor.Specialty.Contains(term));
            }

            var result = await doctors
                .OrderBy(doctor => doctor.Name)
                .Select(doctor => new DoctorResponse(
                    doctor.Id,
                    doctor.Name,
                    doctor.Specialty,
                    doctor.Room,
                    doctor.Description))
                .ToListAsync(cancellationToken);

            return Results.Ok(result);
        });

        app.MapGet("/doctors/{doctorId:int}/slots", async (
            int doctorId,
            DateOnly? date,
            ClinicDbContext db,
            CancellationToken cancellationToken) =>
        {
            var day = (date ?? DateOnly.FromDateTime(DateTime.Today)).ToDateTime(TimeOnly.MinValue);
            var nextDay = day.AddDays(1);
            var slots = await db.AppointmentSlots
                .AsNoTracking()
                .Where(slot =>
                    slot.DoctorId == doctorId &&
                    slot.StartsAt >= day &&
                    slot.StartsAt < nextDay &&
                    slot.StartsAt > DateTime.Now)
                .OrderBy(slot => slot.StartsAt)
                .Select(slot => new SlotResponse(
                    slot.Id,
                    slot.StartsAt,
                    slot.Capacity,
                    slot.BookedCount,
                    slot.Capacity - slot.BookedCount))
                .ToListAsync(cancellationToken);

            return Results.Ok(slots);
        });

        app.MapPost("/appointments", CreateAppointmentAsync);
        app.MapDelete("/appointments/{appointmentId:guid}", CancelAppointmentAsync);
        app.MapGet("/appointments/{appointmentId:guid}", GetAppointmentAsync);
        app.MapGet("/queues/{doctorId:int}", GetQueueAsync);
        app.MapPost("/queues/{doctorId:int}/next", ServeNextAsync).RequireAuthorization("Staff");
        app.MapPost("/queues/{doctorId:int}/complete", CompleteCurrentAsync).RequireAuthorization("Staff");
        app.MapGet("/staff/queues/{doctorId:int}", GetStaffQueueAsync).RequireAuthorization("Staff");
        app.MapPost("/staff/login", StaffLoginAsync)
            .AllowAnonymous()
            .RequireRateLimiting("staff-login");
        app.MapGet("/staff/session", (HttpContext context) => Results.Ok(new
        {
            username = context.User.Identity?.Name
        })).RequireAuthorization("Staff");
        app.MapPost(
            "/staff/logout",
            (Func<HttpContext, Task<IResult>>)StaffLogoutAsync).RequireAuthorization("Staff");
        app.MapGet("/health/live", () => Results.Ok(new { status = "healthy" }));
        app.MapGet("/health", GetReadinessAsync);
        app.MapGet("/health/ready", GetReadinessAsync);
    }

    private static async Task<IResult> GetReadinessAsync(
        ClinicDbContext db,
        IRabbitMqHealthProbe rabbitMq,
        IConfiguration configuration,
        CancellationToken cancellationToken)
    {
        var databaseReady = await db.Database.CanConnectAsync(cancellationToken);
        if (!databaseReady)
        {
            return Results.Json(new
            {
                status = "unhealthy",
                database = "unavailable",
                rabbitMq = "not_checked",
                pendingNumberAppointments = (int?)null,
                oldestPendingNumberAt = (DateTime?)null,
                oldestPendingNumberAgeSeconds = (double?)null,
                unpublishedOutboxMessages = (int?)null,
                oldestUnpublishedOutboxAt = (DateTime?)null,
                oldestUnpublishedOutboxAgeSeconds = (double?)null,
                warnings = Array.Empty<string>()
            }, statusCode: StatusCodes.Status503ServiceUnavailable);
        }

        var now = DateTime.UtcNow;
        var pendingAppointments = db.Appointments
            .AsNoTracking()
            .Where(item => item.Status == AppointmentStatuses.PendingNumber);
        var pendingNumberCount = await pendingAppointments.CountAsync(cancellationToken);
        var oldestPendingNumberAt = pendingNumberCount == 0
            ? null
            : await pendingAppointments.Select(item => (DateTime?)item.CreatedAt)
                .MinAsync(cancellationToken);

        var unpublishedOutbox = db.OutboxMessages
            .AsNoTracking()
            .Where(item => item.PublishedAt == null);
        var unpublishedOutboxCount = await unpublishedOutbox.CountAsync(cancellationToken);
        var oldestUnpublishedOutboxAt = unpublishedOutboxCount == 0
            ? null
            : await unpublishedOutbox.Select(item => (DateTime?)item.CreatedAt)
                .MinAsync(cancellationToken);

        var warningAfterSeconds = Math.Max(
            1,
            configuration.GetValue("Health:PendingNumberWarningAfterSeconds", 120));
        var warnings = new List<string>();
        if (AgeInSeconds(oldestPendingNumberAt, now) is { } pendingAge &&
            pendingAge >= warningAfterSeconds)
        {
            warnings.Add(
                $"{pendingNumberCount} appointment(s) have remained PendingNumber for at least {warningAfterSeconds} seconds.");
        }

        if (AgeInSeconds(oldestUnpublishedOutboxAt, now) is { } outboxAge &&
            outboxAge >= warningAfterSeconds)
        {
            warnings.Add(
                $"{unpublishedOutboxCount} outbox message(s) have remained unpublished for at least {warningAfterSeconds} seconds.");
        }

        var brokerReady = await rabbitMq.IsAvailableAsync(cancellationToken);
        var status = !brokerReady
            ? "unhealthy"
            : warnings.Count > 0
                ? "degraded"
                : "healthy";

        var response = new
        {
            status,
            database = "connected",
            rabbitMq = brokerReady ? "connected" : "unavailable",
            pendingNumberAppointments = pendingNumberCount,
            oldestPendingNumberAt,
            oldestPendingNumberAgeSeconds = AgeInSeconds(oldestPendingNumberAt, now),
            unpublishedOutboxMessages = unpublishedOutboxCount,
            oldestUnpublishedOutboxAt,
            oldestUnpublishedOutboxAgeSeconds = AgeInSeconds(oldestUnpublishedOutboxAt, now),
            warnings
        };
        var statusCode = brokerReady
            ? StatusCodes.Status200OK
            : StatusCodes.Status503ServiceUnavailable;
        return Results.Json(response, statusCode: statusCode);
    }

    private static double? AgeInSeconds(DateTime? timestamp, DateTime now) =>
        timestamp is null ? null : Math.Max(0, (now - timestamp.Value).TotalSeconds);

    private static async Task<IResult> CreateAppointmentAsync(
        CreateAppointmentRequest request,
        ClinicDbContext db,
        AppointmentAccessTokenService accessTokens,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(request.PatientName) || request.PatientName.Trim().Length > 120)
        {
            return Results.BadRequest(new { message = "Họ tên phải có từ 1 đến 120 ký tự." });
        }

        if (request.Phone is null || request.Phone.Trim().Length > 30 ||
            !PhoneNumberValidator.TryNormalize(request.Phone, out var phone))
        {
            return Results.BadRequest(new { message = "Vui lòng nhập số điện thoại Việt Nam hợp lệ." });
        }

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var claimed = await db.AppointmentSlots
            .Where(slot =>
                slot.Id == request.SlotId &&
                slot.StartsAt > DateTime.Now &&
                slot.BookedCount < slot.Capacity)
            .ExecuteUpdateAsync(update => update
                .SetProperty(slot => slot.BookedCount, slot => slot.BookedCount + 1), cancellationToken);

        if (claimed == 0)
        {
            var slotExists = await db.AppointmentSlots.AnyAsync(slot => slot.Id == request.SlotId, cancellationToken);
            return slotExists
                ? Results.Conflict(new { message = "Khung giờ đã hết chỗ hoặc đã qua." })
                : Results.NotFound(new { message = "Không tìm thấy khung giờ." });
        }

        var slot = await db.AppointmentSlots
            .Include(item => item.Doctor)
            .FirstAsync(item => item.Id == request.SlotId, cancellationToken);
        var appointment = new Appointment
        {
            Id = Guid.NewGuid(),
            PatientName = request.PatientName.Trim(),
            Phone = phone,
            DoctorId = slot.DoctorId,
            Doctor = slot.Doctor,
            SlotId = slot.Id,
            Slot = slot,
            Status = AppointmentStatuses.PendingNumber,
            CreatedAt = DateTime.UtcNow
        };
        var accessToken = accessTokens.Create(appointment.Id);

        db.Appointments.Add(appointment);
        db.OutboxMessages.Add(new OutboxMessage
        {
            Id = Guid.NewGuid(),
            RoutingKey = RabbitMqTopology.NumberRequestRoutingKey,
            Payload = System.Text.Json.JsonSerializer.Serialize(
                new NumberRequestMessage(appointment.Id),
                new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web)),
            CreatedAt = DateTime.UtcNow
        });
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        return Results.Accepted($"/appointments/{appointment.Id}", new AppointmentCreatedResponse(
            ToResponse(appointment),
            accessToken));
    }

    private static async Task<IResult> GetAppointmentAsync(
        Guid appointmentId,
        HttpContext context,
        ClinicDbContext db,
        AppointmentAccessTokenService accessTokens,
        CancellationToken cancellationToken)
    {
        if (!accessTokens.IsValid(appointmentId, context.Request.Headers["X-Appointment-Access-Token"]))
        {
            return Results.Unauthorized();
        }

        var appointment = await db.Appointments
            .AsNoTracking()
            .Include(item => item.Doctor)
            .Include(item => item.Slot)
            .FirstOrDefaultAsync(item => item.Id == appointmentId, cancellationToken);

        return appointment is null
            ? Results.NotFound()
            : Results.Ok(ToResponse(appointment));
    }

    private static async Task<IResult> CancelAppointmentAsync(
        Guid appointmentId,
        HttpContext context,
        ClinicDbContext db,
        AppointmentAccessTokenService accessTokens,
        CancellationToken cancellationToken)
    {
        if (!accessTokens.IsValid(appointmentId, context.Request.Headers["X-Appointment-Access-Token"]))
        {
            return Results.Unauthorized();
        }

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var appointment = await db.Appointments
            .Include(item => item.Slot)
            .FirstOrDefaultAsync(item => item.Id == appointmentId, cancellationToken);

        if (appointment is null)
        {
            return Results.NotFound();
        }

        if (appointment.Status == AppointmentStatuses.Cancelled)
        {
            return Results.NoContent();
        }

        if (appointment.Status is AppointmentStatuses.Serving or AppointmentStatuses.Completed)
        {
            return Results.Conflict(new { message = "Không thể hủy lượt khám đã bắt đầu hoặc đã hoàn tất." });
        }

        appointment.Status = AppointmentStatuses.Cancelled;
        appointment.Slot.BookedCount--;
        await db.SaveChangesAsync(cancellationToken);
        if (appointment.QueueNumber is not null)
        {
            db.OutboxMessages.Add(await CreateQueueUpdateAsync(appointment, db, cancellationToken));
            await db.SaveChangesAsync(cancellationToken);
        }

        await transaction.CommitAsync(cancellationToken);
        return Results.NoContent();
    }

    private static async Task<IResult> GetQueueAsync(
        int doctorId,
        DateOnly? date,
        ClinicDbContext db,
        CancellationToken cancellationToken)
    {
        var doctor = await db.Doctors.AsNoTracking().FirstOrDefaultAsync(item => item.Id == doctorId, cancellationToken);
        if (doctor is null)
        {
            return Results.NotFound(new { message = "Không tìm thấy bác sĩ." });
        }

        var queueDate = (date ?? DateOnly.FromDateTime(DateTime.Today)).ToDateTime(TimeOnly.MinValue);
        var current = await db.DoctorQueues
            .AsNoTracking()
            .FirstOrDefaultAsync(queue => queue.DoctorId == doctorId && queue.QueueDate == queueDate, cancellationToken);
        var waiting = await db.Appointments
            .AsNoTracking()
            .Include(appointment => appointment.Slot)
            .Where(appointment =>
                appointment.DoctorId == doctorId &&
                appointment.Slot.StartsAt >= queueDate &&
                appointment.Slot.StartsAt < queueDate.AddDays(1) &&
                appointment.Status == AppointmentStatuses.Waiting)
            .OrderBy(appointment => appointment.QueueNumber)
            .Select(appointment => new QueueItemResponse(
                appointment.QueueNumber,
                appointment.Slot.StartsAt,
                appointment.Status))
            .ToListAsync(cancellationToken);

        return Results.Ok(new QueueResponse(
            doctorId,
            doctor.Name,
            queueDate,
            current?.CurrentServingNumber ?? 0,
            waiting.Count,
            waiting));
    }

    private static async Task<IResult> ServeNextAsync(
        int doctorId,
        DateOnly? date,
        ClinicDbContext db,
        CancellationToken cancellationToken)
    {
        var queueDate = (date ?? DateOnly.FromDateTime(DateTime.Today)).ToDateTime(TimeOnly.MinValue);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);

        var doctor = await db.Doctors.FirstOrDefaultAsync(item => item.Id == doctorId, cancellationToken);
        if (doctor is null)
        {
            return Results.NotFound(new { message = "Không tìm thấy bác sĩ." });
        }

        var queue = await db.DoctorQueues.FirstOrDefaultAsync(
            item => item.DoctorId == doctorId && item.QueueDate == queueDate,
            cancellationToken);
        if (queue is null)
        {
            queue = new DoctorQueue { DoctorId = doctorId, QueueDate = queueDate };
            db.DoctorQueues.Add(queue);
        }

        var previous = await db.Appointments
            .Include(item => item.Slot)
            .FirstOrDefaultAsync(item =>
                item.DoctorId == doctorId &&
                item.Slot.StartsAt >= queueDate &&
                item.Slot.StartsAt < queueDate.AddDays(1) &&
                item.Status == AppointmentStatuses.Serving, cancellationToken);
        var next = await db.Appointments
            .Include(item => item.Slot)
            .Include(item => item.Doctor)
            .Where(item =>
                item.DoctorId == doctorId &&
                item.Slot.StartsAt >= queueDate &&
                item.Slot.StartsAt < queueDate.AddDays(1) &&
                item.Status == AppointmentStatuses.Waiting &&
                item.QueueNumber > queue.CurrentServingNumber)
            .OrderBy(item => item.QueueNumber)
            .FirstOrDefaultAsync(cancellationToken);

        if (next is null)
        {
            return Results.Conflict(new { message = "Hiện không có bệnh nhân đang chờ." });
        }

        if (previous is not null)
        {
            previous.Status = AppointmentStatuses.Completed;
        }

        next.Status = AppointmentStatuses.Serving;
        queue.CurrentServingNumber = next.QueueNumber!.Value;
        await db.SaveChangesAsync(cancellationToken);

        if (previous is not null)
        {
            db.OutboxMessages.Add(await CreateQueueUpdateAsync(previous, db, cancellationToken));
        }

        db.OutboxMessages.Add(await CreateQueueUpdateAsync(next, db, cancellationToken));
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return Results.Ok(ToResponse(next));
    }

    private static async Task<IResult> CompleteCurrentAsync(
        int doctorId,
        DateOnly? date,
        ClinicDbContext db,
        CancellationToken cancellationToken)
    {
        var queueDate = (date ?? DateOnly.FromDateTime(DateTime.Today)).ToDateTime(TimeOnly.MinValue);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);

        var current = await db.Appointments
            .Include(item => item.Doctor)
            .Include(item => item.Slot)
            .FirstOrDefaultAsync(item =>
                item.DoctorId == doctorId &&
                item.Slot.StartsAt >= queueDate &&
                item.Slot.StartsAt < queueDate.AddDays(1) &&
                item.Status == AppointmentStatuses.Serving, cancellationToken);

        if (current is null)
        {
            var doctorExists = await db.Doctors.AnyAsync(item => item.Id == doctorId, cancellationToken);
            return doctorExists
                ? Results.Conflict(new { message = "Hiện không có lượt khám đang phục vụ." })
                : Results.NotFound(new { message = "Không tìm thấy bác sĩ." });
        }

        current.Status = AppointmentStatuses.Completed;
        await db.SaveChangesAsync(cancellationToken);
        db.OutboxMessages.Add(await CreateQueueUpdateAsync(current, db, cancellationToken));
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        return Results.Ok(ToResponse(current));
    }

    private static async Task<IResult> GetStaffQueueAsync(
        int doctorId,
        DateOnly? date,
        ClinicDbContext db,
        CancellationToken cancellationToken)
    {
        var doctor = await db.Doctors.AsNoTracking()
            .FirstOrDefaultAsync(item => item.Id == doctorId, cancellationToken);
        if (doctor is null)
        {
            return Results.NotFound(new { message = "Không tìm thấy bác sĩ." });
        }

        var queueDate = (date ?? DateOnly.FromDateTime(DateTime.Today)).ToDateTime(TimeOnly.MinValue);
        var currentNumber = await db.DoctorQueues.AsNoTracking()
            .Where(item => item.DoctorId == doctorId && item.QueueDate == queueDate)
            .Select(item => item.CurrentServingNumber)
            .FirstOrDefaultAsync(cancellationToken);
        var appointments = await db.Appointments.AsNoTracking()
            .Include(item => item.Slot)
            .Where(item =>
                item.DoctorId == doctorId &&
                item.Slot.StartsAt >= queueDate &&
                item.Slot.StartsAt < queueDate.AddDays(1) &&
                (item.Status == AppointmentStatuses.Serving || item.Status == AppointmentStatuses.Waiting))
            .OrderBy(item => item.QueueNumber)
            .Select(item => new StaffQueueAppointmentResponse(
                item.Id,
                item.QueueNumber,
                item.PatientName,
                item.Phone,
                item.Slot.StartsAt,
                item.Status))
            .ToListAsync(cancellationToken);

        var serving = appointments.FirstOrDefault(item => item.Status == AppointmentStatuses.Serving);
        var waiting = appointments.Where(item => item.Status == AppointmentStatuses.Waiting).ToList();
        return Results.Ok(new StaffQueueResponse(
            doctorId,
            doctor.Name,
            queueDate,
            currentNumber,
            serving,
            waiting));
    }

    private static async Task<OutboxMessage> CreateQueueUpdateAsync(
        Appointment appointment,
        ClinicDbContext db,
        CancellationToken cancellationToken)
    {
        var queueDate = appointment.Slot.StartsAt.Date;
        var queue = await db.DoctorQueues
            .AsNoTracking()
            .FirstOrDefaultAsync(item =>
                item.DoctorId == appointment.DoctorId && item.QueueDate == queueDate, cancellationToken);
        var waitingCount = await db.Appointments.CountAsync(item =>
            item.DoctorId == appointment.DoctorId &&
            item.Slot.StartsAt >= queueDate &&
            item.Slot.StartsAt < queueDate.AddDays(1) &&
            item.Status == AppointmentStatuses.Waiting, cancellationToken);

        return QueueEventFactory.Create(new QueueUpdatedMessage(
            appointment.Id,
            appointment.DoctorId,
            queueDate,
            appointment.QueueNumber,
            queue?.CurrentServingNumber ?? 0,
            waitingCount,
            appointment.Status));
    }

    private static async Task<IResult> StaffLoginAsync(
        StaffLoginRequest request,
        HttpContext context,
        IOptions<StaffAuthOptions> staffAuth)
    {
        var credentials = staffAuth.Value;
        var usernameMatches = FixedTimeEquals(request.Username, credentials.Username);
        var passwordMatches = FixedTimeEquals(request.Password, credentials.Password);
        if (!(usernameMatches & passwordMatches))
        {
            return Results.Unauthorized();
        }

        var claims = new[]
        {
            new Claim(ClaimTypes.NameIdentifier, credentials.Username),
            new Claim(ClaimTypes.Name, credentials.Username),
            new Claim(ClaimTypes.Role, "Staff")
        };
        var principal = new ClaimsPrincipal(
            new ClaimsIdentity(claims, CookieAuthenticationDefaults.AuthenticationScheme));
        await context.SignInAsync(
            CookieAuthenticationDefaults.AuthenticationScheme,
            principal,
            new AuthenticationProperties
            {
                IsPersistent = false,
                AllowRefresh = true,
                ExpiresUtc = DateTimeOffset.UtcNow.AddHours(8)
            });

        return Results.NoContent();
    }

    private static async Task<IResult> StaffLogoutAsync(HttpContext context)
    {
        await context.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
        return Results.NoContent();
    }

    private static bool FixedTimeEquals(string? supplied, string expected)
    {
        var suppliedHash = SHA256.HashData(Encoding.UTF8.GetBytes(supplied ?? string.Empty));
        var expectedHash = SHA256.HashData(Encoding.UTF8.GetBytes(expected));
        return CryptographicOperations.FixedTimeEquals(suppliedHash, expectedHash);
    }

    private static AppointmentResponse ToResponse(Appointment appointment) => new(
        appointment.Id,
        appointment.PatientName,
        appointment.Phone,
        appointment.DoctorId,
        appointment.Doctor.Name,
        appointment.Doctor.Specialty,
        appointment.Doctor.Room,
        appointment.Slot.StartsAt,
        appointment.QueueNumber,
        appointment.Status,
        appointment.CreatedAt);
}
