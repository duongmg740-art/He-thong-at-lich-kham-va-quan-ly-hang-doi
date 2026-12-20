using System.Net;
using System.Net.Http.Json;
using ClinicQueue.Api.Contracts;
using ClinicQueue.Api.Data;
using ClinicQueue.Api.Models;
using ClinicQueue.Api.Realtime;
using ClinicQueue.Api.Services;
using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using System.Text.Json;

namespace ClinicQueue.Api.Tests;

public sealed class AppointmentApiTests
{
    [Fact]
    public async Task Booking_reserves_one_place_and_cancellation_restores_it()
    {
        using var factory = new ClinicApiFactory();
        using var client = factory.CreateClient();
        var date = DateOnly.FromDateTime(DateTime.Today.AddDays(1));
        var slots = await client.GetFromJsonAsync<List<SlotResponse>>(
            $"/doctors/1/slots?date={date:yyyy-MM-dd}");
        Assert.NotNull(slots);
        var slot = slots[0];
        var originalAvailableCount = slot.AvailableCount;

        var response = await client.PostAsJsonAsync("/appointments", new CreateAppointmentRequest(
            "Nguyễn Minh Châu",
            "0900000000",
            slot.Id));

        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        var created = await response.Content.ReadFromJsonAsync<AppointmentCreatedResponse>();
        Assert.NotNull(created);
        var appointment = created.Appointment;
        Assert.Equal(AppointmentStatuses.PendingNumber, appointment.Status);

        var lookup = await client.GetAsync($"/appointments/{appointment.Id}");
        Assert.Equal(HttpStatusCode.Unauthorized, lookup.StatusCode);

        lookup = await GetAppointmentAsync(client, appointment.Id, "invalid-access-token");
        Assert.Equal(HttpStatusCode.Unauthorized, lookup.StatusCode);

        lookup = await GetAppointmentAsync(client, appointment.Id, created.AccessToken);
        Assert.Equal(HttpStatusCode.OK, lookup.StatusCode);

        var bookedSlots = await client.GetFromJsonAsync<List<SlotResponse>>(
            $"/doctors/1/slots?date={date:yyyy-MM-dd}");
        Assert.NotNull(bookedSlots);
        Assert.Equal(originalAvailableCount - 1, bookedSlots[0].AvailableCount);

        var unauthorizedCancellation = await client.DeleteAsync($"/appointments/{appointment.Id}");
        Assert.Equal(HttpStatusCode.Unauthorized, unauthorizedCancellation.StatusCode);

        var invalidCancellation = await DeleteAppointmentAsync(
            client,
            appointment.Id,
            "invalid-access-token");
        Assert.Equal(HttpStatusCode.Unauthorized, invalidCancellation.StatusCode);

        var cancellation = await DeleteAppointmentAsync(client, appointment.Id, created.AccessToken);
        Assert.Equal(HttpStatusCode.NoContent, cancellation.StatusCode);

        var availableSlots = await client.GetFromJsonAsync<List<SlotResponse>>(
            $"/doctors/1/slots?date={date:yyyy-MM-dd}");
        Assert.NotNull(availableSlots);
        Assert.Equal(originalAvailableCount, availableSlots[0].AvailableCount);
    }

    [Fact]
    public async Task Booking_rejects_empty_patient_name()
    {
        using var factory = new ClinicApiFactory();
        using var client = factory.CreateClient();

        var response = await client.PostAsJsonAsync("/appointments", new
        {
            patientName = "",
            phone = "0900000000",
            slotId = 1
        });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Theory]
    [InlineData("1234567890")]
    [InlineData("091234567")]
    [InlineData("09123456789")]
    [InlineData("09000/00000")]
    public async Task Booking_rejects_invalid_vietnamese_phone_numbers(string phone)
    {
        using var factory = new ClinicApiFactory();
        using var client = factory.CreateClient();

        var response = await client.PostAsJsonAsync("/appointments", new
        {
            patientName = "Bệnh nhân",
            phone,
            slotId = 1
        });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Booking_normalizes_vietnamese_international_phone_number()
    {
        using var factory = new ClinicApiFactory();
        using var client = factory.CreateClient();
        var date = DateOnly.FromDateTime(DateTime.Today.AddDays(1));
        var slots = await client.GetFromJsonAsync<List<SlotResponse>>(
            $"/doctors/1/slots?date={date:yyyy-MM-dd}");
        Assert.NotNull(slots);

        var response = await client.PostAsJsonAsync("/appointments", new CreateAppointmentRequest(
            "Bệnh nhân",
            " +84 (912) 345-678 ",
            slots[0].Id));

        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        var created = await response.Content.ReadFromJsonAsync<AppointmentCreatedResponse>();
        Assert.NotNull(created);
        Assert.Equal("0912345678", created.Appointment.Phone);
    }

    [Fact]
    public async Task Booking_rejects_capacity_overflow()
    {
        using var factory = new ClinicApiFactory();
        using var client = factory.CreateClient();
        var date = DateOnly.FromDateTime(DateTime.Today.AddDays(1));
        var slots = await client.GetFromJsonAsync<List<SlotResponse>>(
            $"/doctors/1/slots?date={date:yyyy-MM-dd}");
        Assert.NotNull(slots);
        var slot = slots[0];

        var appointments = new List<AppointmentCreatedResponse>();
        for (var index = 0; index < slot.Capacity; index++)
        {
            var response = await client.PostAsJsonAsync("/appointments", new CreateAppointmentRequest(
                $"Bệnh nhân {index}",
                "0900000000",
                slot.Id));
            Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
            var appointment = await response.Content.ReadFromJsonAsync<AppointmentCreatedResponse>();
            Assert.NotNull(appointment);
            appointments.Add(appointment);
        }

        var overflow = await client.PostAsJsonAsync("/appointments", new CreateAppointmentRequest(
            "Vượt sức chứa",
            "0900000000",
            slot.Id));

        Assert.Equal(HttpStatusCode.Conflict, overflow.StatusCode);
        foreach (var appointment in appointments)
        {
            await DeleteAppointmentAsync(client, appointment.Appointment.Id, appointment.AccessToken);
        }
    }

    [Fact]
    public async Task Concurrent_bookings_do_not_exceed_slot_capacity()
    {
        using var factory = new ClinicApiFactory();
        using var client = factory.CreateClient();
        var date = DateOnly.FromDateTime(DateTime.Today.AddDays(1));
        var slots = await client.GetFromJsonAsync<List<SlotResponse>>(
            $"/doctors/1/slots?date={date:yyyy-MM-dd}");
        Assert.NotNull(slots);
        var slot = slots[0];

        var responses = await Task.WhenAll(Enumerable.Range(0, slot.Capacity + 5)
            .Select(index => client.PostAsJsonAsync("/appointments", new CreateAppointmentRequest(
                $"Bệnh nhân {index}",
                "0900000000",
                slot.Id))));

        Assert.Equal(slot.Capacity, responses.Count(response => response.StatusCode == HttpStatusCode.Accepted));
        Assert.Equal(5, responses.Count(response => response.StatusCode == HttpStatusCode.Conflict));
        Assert.DoesNotContain(responses, response => response.StatusCode >= HttpStatusCode.InternalServerError);
        var remainingSlots = await client.GetFromJsonAsync<List<SlotResponse>>(
            $"/doctors/1/slots?date={date:yyyy-MM-dd}");
        Assert.NotNull(remainingSlots);
        Assert.Equal(0, remainingSlots[0].AvailableCount);
    }

    [Fact]
    public async Task Completing_current_visit_marks_it_completed_without_a_next_patient()
    {
        using var factory = new ClinicApiFactory();
        using var client = factory.CreateClient();
        var date = DateOnly.FromDateTime(DateTime.Today.AddDays(1));
        var slots = await client.GetFromJsonAsync<List<SlotResponse>>(
            $"/doctors/1/slots?date={date:yyyy-MM-dd}");
        Assert.NotNull(slots);

        var booking = await client.PostAsJsonAsync("/appointments", new CreateAppointmentRequest(
            "Bệnh nhân đang khám",
            "0900000000",
            slots[0].Id));
        var created = await booking.Content.ReadFromJsonAsync<AppointmentCreatedResponse>();
        Assert.NotNull(created);
        var appointment = created.Appointment;

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ClinicDbContext>();
            var entity = await db.Appointments.SingleAsync(item => item.Id == appointment.Id);
            entity.Status = AppointmentStatuses.Serving;
            entity.QueueNumber = 1;
            db.DoctorQueues.Add(new DoctorQueue
            {
                DoctorId = 1,
                QueueDate = date.ToDateTime(TimeOnly.MinValue),
                CurrentServingNumber = 1
            });
            await db.SaveChangesAsync();
        }

        await LoginAsStaffAsync(client);
        var response = await client.PostAsync(
            $"/queues/1/complete?date={date:yyyy-MM-dd}",
            content: null);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var completed = await response.Content.ReadFromJsonAsync<AppointmentResponse>();
        Assert.NotNull(completed);
        Assert.Equal(appointment.Id, completed.Id);
        Assert.Equal(AppointmentStatuses.Completed, completed.Status);
    }

    [Fact]
    public async Task Completing_visit_conflicts_when_no_visit_is_being_served()
    {
        using var factory = new ClinicApiFactory();
        using var client = factory.CreateClient();
        var date = DateOnly.FromDateTime(DateTime.Today);
        await LoginAsStaffAsync(client);

        var response = await client.PostAsync(
            $"/queues/1/complete?date={date:yyyy-MM-dd}",
            content: null);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
    }

    [Fact]
    public async Task Queue_number_assignment_is_idempotent_and_records_notification_outbox()
    {
        using var factory = new ClinicApiFactory();
        using var client = factory.CreateClient();
        var date = DateOnly.FromDateTime(DateTime.Today.AddDays(1));
        var slots = await client.GetFromJsonAsync<List<SlotResponse>>(
            $"/doctors/1/slots?date={date:yyyy-MM-dd}");
        Assert.NotNull(slots);
        var response = await client.PostAsJsonAsync("/appointments", new CreateAppointmentRequest(
            "Bệnh nhân cấp số",
            "0900000000",
            slots[0].Id));
        var created = await response.Content.ReadFromJsonAsync<AppointmentCreatedResponse>();
        Assert.NotNull(created);

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var assignment = scope.ServiceProvider.GetRequiredService<QueueNumberAssignmentService>();
            await assignment.AssignAsync(created.Appointment.Id, CancellationToken.None);
        }
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var assignment = scope.ServiceProvider.GetRequiredService<QueueNumberAssignmentService>();
            await assignment.AssignAsync(created.Appointment.Id, CancellationToken.None);
        }
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ClinicDbContext>();
            var appointment = await db.Appointments.SingleAsync(
                item => item.Id == created.Appointment.Id);
            Assert.Equal(AppointmentStatuses.Waiting, appointment.Status);
            Assert.Equal(1, appointment.QueueNumber);

            var notifications = await db.OutboxMessages
                .Where(message => message.RoutingKey == RabbitMqTopology.QueueUpdateRoutingKey)
                .ToListAsync();
            var notification = Assert.Single(notifications);
            using var payload = JsonDocument.Parse(notification.Payload);
            Assert.Equal(
                created.Appointment.Id,
                payload.RootElement.GetProperty("appointmentId").GetGuid());
            Assert.Equal(
                AppointmentStatuses.Waiting,
                payload.RootElement.GetProperty("status").GetString());
        }
    }

    [Fact]
    public async Task Calling_next_completes_previous_visit_and_starts_the_next()
    {
        using var factory = new ClinicApiFactory();
        using var client = factory.CreateClient();
        var date = DateOnly.FromDateTime(DateTime.Today.AddDays(1));
        var slots = await client.GetFromJsonAsync<List<SlotResponse>>(
            $"/doctors/1/slots?date={date:yyyy-MM-dd}");
        Assert.NotNull(slots);
        var previous = await CreateAppointmentAsync(client, slots[0].Id, "Bệnh nhân trước");
        var next = await CreateAppointmentAsync(client, slots[0].Id, "Bệnh nhân tiếp theo");

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ClinicDbContext>();
            var previousEntity = await db.Appointments.SingleAsync(item => item.Id == previous.Id);
            previousEntity.Status = AppointmentStatuses.Serving;
            previousEntity.QueueNumber = 1;
            var nextEntity = await db.Appointments.SingleAsync(item => item.Id == next.Id);
            nextEntity.Status = AppointmentStatuses.Waiting;
            nextEntity.QueueNumber = 2;
            db.DoctorQueues.Add(new DoctorQueue
            {
                DoctorId = 1,
                QueueDate = date.ToDateTime(TimeOnly.MinValue),
                CurrentServingNumber = 1
            });
            await db.SaveChangesAsync();
        }

        await LoginAsStaffAsync(client);
        var response = await client.PostAsync(
            $"/queues/1/next?date={date:yyyy-MM-dd}",
            content: null);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var served = await response.Content.ReadFromJsonAsync<AppointmentResponse>();
        Assert.NotNull(served);
        Assert.Equal(next.Id, served.Id);
        Assert.Equal(AppointmentStatuses.Serving, served.Status);
        await using var verifyScope = factory.Services.CreateAsyncScope();
        var verifyDb = verifyScope.ServiceProvider.GetRequiredService<ClinicDbContext>();
        Assert.Equal(
            AppointmentStatuses.Completed,
            (await verifyDb.Appointments.SingleAsync(item => item.Id == previous.Id)).Status);
    }

    [Fact]
    public async Task Staff_queue_lists_patient_details_for_waiting_visits()
    {
        using var factory = new ClinicApiFactory();
        using var client = factory.CreateClient();
        var date = DateOnly.FromDateTime(DateTime.Today.AddDays(1));
        var slots = await client.GetFromJsonAsync<List<SlotResponse>>(
            $"/doctors/1/slots?date={date:yyyy-MM-dd}");
        Assert.NotNull(slots);
        var booking = await client.PostAsJsonAsync("/appointments", new CreateAppointmentRequest(
            "Bệnh nhân chờ khám",
            "0900000000",
            slots[0].Id));
        var created = await booking.Content.ReadFromJsonAsync<AppointmentCreatedResponse>();
        Assert.NotNull(created);
        var appointment = created.Appointment;

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ClinicDbContext>();
            var entity = await db.Appointments.SingleAsync(item => item.Id == appointment.Id);
            entity.Status = AppointmentStatuses.Waiting;
            entity.QueueNumber = 1;
            await db.SaveChangesAsync();
        }

        var unauthorized = await client.GetAsync($"/staff/queues/1?date={date:yyyy-MM-dd}");
        Assert.Equal(HttpStatusCode.Unauthorized, unauthorized.StatusCode);
        await LoginAsStaffAsync(client);
        var queue = await client.GetFromJsonAsync<StaffQueueResponse>(
            $"/staff/queues/1?date={date:yyyy-MM-dd}");

        Assert.NotNull(queue);
        var waiting = Assert.Single(queue.Waiting);
        Assert.Equal(appointment.Id, waiting.AppointmentId);
        Assert.Equal("Bệnh nhân chờ khám", waiting.PatientName);
        Assert.Equal("0900000000", waiting.Phone);
    }

    [Fact]
    public async Task Staff_operations_require_a_valid_login_and_cookie_session()
    {
        using var factory = new ClinicApiFactory();
        using var client = factory.CreateClient();

        var unauthorized = await client.GetAsync("/staff/queues/1");
        Assert.Equal(HttpStatusCode.Unauthorized, unauthorized.StatusCode);
        var unauthorizedCall = await client.PostAsync("/queues/1/next", content: null);
        Assert.Equal(HttpStatusCode.Unauthorized, unauthorizedCall.StatusCode);

        var invalidLogin = await client.PostAsJsonAsync(
            "/staff/login",
            new StaffLoginRequest("test-staff", "incorrect"));
        Assert.Equal(HttpStatusCode.Unauthorized, invalidLogin.StatusCode);

        await LoginAsStaffAsync(client);
        var authorized = await client.GetAsync("/staff/queues/1");
        Assert.Equal(HttpStatusCode.OK, authorized.StatusCode);

        var logout = await client.PostAsync("/staff/logout", content: null);
        Assert.Equal(HttpStatusCode.NoContent, logout.StatusCode);
        var afterLogout = await client.GetAsync("/staff/queues/1");
        Assert.Equal(HttpStatusCode.Unauthorized, afterLogout.StatusCode);
    }

    [Fact]
    public void Appointment_access_tokens_are_bound_to_their_appointment()
    {
        var tokens = new AppointmentAccessTokenService(new EphemeralDataProtectionProvider());
        var appointmentId = Guid.NewGuid();
        var token = tokens.Create(appointmentId);

        Assert.True(tokens.IsValid(appointmentId, token));
        Assert.False(tokens.IsValid(Guid.NewGuid(), token));
        Assert.False(tokens.IsValid(appointmentId, $"{token}tampered"));
    }

    [Fact]
    public async Task SignalR_appointment_group_rejects_invalid_access_tokens()
    {
        var accessTokens = new AppointmentAccessTokenService(new EphemeralDataProtectionProvider());
        var hub = new QueueHub(accessTokens);

        await Assert.ThrowsAsync<HubException>(() =>
            hub.WatchAppointment(Guid.NewGuid(), "invalid-access-token"));
    }

    [Fact]
    public async Task Readiness_reports_broker_failure_while_liveness_stays_healthy()
    {
        using var factory = new ClinicApiFactory();
        using var client = factory.CreateClient();

        var live = await client.GetAsync("/health/live");
        Assert.Equal(HttpStatusCode.OK, live.StatusCode);

        var readiness = await client.GetAsync("/health/ready");
        Assert.Equal(HttpStatusCode.ServiceUnavailable, readiness.StatusCode);
        using var body = JsonDocument.Parse(await readiness.Content.ReadAsStringAsync());
        Assert.Equal("unhealthy", body.RootElement.GetProperty("status").GetString());
        Assert.Equal("connected", body.RootElement.GetProperty("database").GetString());
        Assert.Equal("unavailable", body.RootElement.GetProperty("rabbitMq").GetString());
    }

    [Fact]
    public async Task Readiness_warns_when_number_requests_and_outbox_messages_are_stale()
    {
        using var factory = new ClinicApiFactory();
        using var client = factory.CreateClient();
        factory.Services.GetRequiredService<TestRabbitMqHealthProbe>().IsAvailable = true;
        var date = DateOnly.FromDateTime(DateTime.Today.AddDays(1));
        var slots = await client.GetFromJsonAsync<List<SlotResponse>>(
            $"/doctors/1/slots?date={date:yyyy-MM-dd}");
        Assert.NotNull(slots);
        var response = await client.PostAsJsonAsync("/appointments", new CreateAppointmentRequest(
            "Bệnh nhân chờ cấp số",
            "0900000000",
            slots[0].Id));
        var created = await response.Content.ReadFromJsonAsync<AppointmentCreatedResponse>();
        Assert.NotNull(created);

        var oldTimestamp = DateTime.UtcNow.AddMinutes(-5);
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ClinicDbContext>();
            var appointment = await db.Appointments.SingleAsync(
                item => item.Id == created.Appointment.Id);
            appointment.CreatedAt = oldTimestamp;
            var outboxMessage = await db.OutboxMessages.SingleAsync(
                item => item.RoutingKey == RabbitMqTopology.NumberRequestRoutingKey);
            outboxMessage.CreatedAt = oldTimestamp;
            await db.SaveChangesAsync();
        }

        var readiness = await client.GetAsync("/health");
        Assert.Equal(HttpStatusCode.OK, readiness.StatusCode);
        using var body = JsonDocument.Parse(await readiness.Content.ReadAsStringAsync());
        var report = body.RootElement;
        Assert.Equal("degraded", report.GetProperty("status").GetString());
        Assert.Equal(1, report.GetProperty("pendingNumberAppointments").GetInt32());
        Assert.Equal(1, report.GetProperty("unpublishedOutboxMessages").GetInt32());
        Assert.Equal(2, report.GetProperty("warnings").GetArrayLength());
    }

    [RabbitMqFact]
    public async Task RabbitMq_worker_assigns_a_queue_number_to_a_pending_appointment()
    {
        using var factory = new ClinicApiFactory(enableHostedServices: true);
        using var client = factory.CreateClient();
        var date = DateOnly.FromDateTime(DateTime.Today.AddDays(1));
        var slots = await client.GetFromJsonAsync<List<SlotResponse>>(
            $"/doctors/1/slots?date={date:yyyy-MM-dd}");
        Assert.NotNull(slots);
        var response = await client.PostAsJsonAsync("/appointments", new CreateAppointmentRequest(
            $"RabbitMQ test {Guid.NewGuid():N}",
            "0900000000",
            slots[0].Id));
        var created = await response.Content.ReadFromJsonAsync<AppointmentCreatedResponse>();
        Assert.NotNull(created);

        AppointmentResponse? appointment = null;
        var deadline = DateTime.UtcNow.AddSeconds(20);
        while (DateTime.UtcNow < deadline)
        {
            using var lookup = await GetAppointmentAsync(
                client,
                created.Appointment.Id,
                created.AccessToken);
            if (lookup.IsSuccessStatusCode)
            {
                appointment = await lookup.Content.ReadFromJsonAsync<AppointmentResponse>();
                if (appointment?.Status == AppointmentStatuses.Waiting)
                {
                    break;
                }
            }

            await Task.Delay(TimeSpan.FromMilliseconds(250));
        }

        Assert.NotNull(appointment);
        Assert.Equal(AppointmentStatuses.Waiting, appointment.Status);
        Assert.NotNull(appointment.QueueNumber);
        Assert.True(appointment.QueueNumber > 0);
    }

    private static async Task LoginAsStaffAsync(HttpClient client)
    {
        var response = await client.PostAsJsonAsync(
            "/staff/login",
            new StaffLoginRequest("test-staff", "test-password"));
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
    }

    private static async Task<AppointmentResponse> CreateAppointmentAsync(
        HttpClient client,
        int slotId,
        string patientName)
    {
        var response = await client.PostAsJsonAsync("/appointments", new CreateAppointmentRequest(
            patientName,
            "0900000000",
            slotId));
        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        var created = await response.Content.ReadFromJsonAsync<AppointmentCreatedResponse>();
        Assert.NotNull(created);
        return created.Appointment;
    }

    private static async Task<HttpResponseMessage> GetAppointmentAsync(
        HttpClient client,
        Guid appointmentId,
        string accessToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, $"/appointments/{appointmentId}");
        request.Headers.Add("X-Appointment-Access-Token", accessToken);
        return await client.SendAsync(request);
    }

    private static async Task<HttpResponseMessage> DeleteAppointmentAsync(
        HttpClient client,
        Guid appointmentId,
        string accessToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Delete, $"/appointments/{appointmentId}");
        request.Headers.Add("X-Appointment-Access-Token", accessToken);
        return await client.SendAsync(request);
    }
}
