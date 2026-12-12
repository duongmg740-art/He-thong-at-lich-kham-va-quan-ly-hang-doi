using System.Net;
using System.Net.Http.Json;
using ClinicQueue.Api.Contracts;
using ClinicQueue.Api.Data;
using ClinicQueue.Api.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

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
        var appointment = await response.Content.ReadFromJsonAsync<AppointmentResponse>();
        Assert.NotNull(appointment);
        Assert.Equal(AppointmentStatuses.PendingNumber, appointment.Status);

        var lookup = await client.GetAsync($"/appointments/{appointment.Id}");
        Assert.Equal(HttpStatusCode.OK, lookup.StatusCode);

        var bookedSlots = await client.GetFromJsonAsync<List<SlotResponse>>(
            $"/doctors/1/slots?date={date:yyyy-MM-dd}");
        Assert.NotNull(bookedSlots);
        Assert.Equal(originalAvailableCount - 1, bookedSlots[0].AvailableCount);

        var cancellation = await client.DeleteAsync($"/appointments/{appointment.Id}");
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

        var appointments = new List<Guid>();
        for (var index = 0; index < slot.Capacity; index++)
        {
            var response = await client.PostAsJsonAsync("/appointments", new CreateAppointmentRequest(
                $"Bệnh nhân {index}",
                "0900000000",
                slot.Id));
            Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
            var appointment = await response.Content.ReadFromJsonAsync<AppointmentResponse>();
            Assert.NotNull(appointment);
            appointments.Add(appointment.Id);
        }

        var overflow = await client.PostAsJsonAsync("/appointments", new CreateAppointmentRequest(
            "Vượt sức chứa",
            "0900000000",
            slot.Id));

        Assert.Equal(HttpStatusCode.Conflict, overflow.StatusCode);
        foreach (var appointmentId in appointments)
        {
            await client.DeleteAsync($"/appointments/{appointmentId}");
        }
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
        var appointment = await booking.Content.ReadFromJsonAsync<AppointmentResponse>();
        Assert.NotNull(appointment);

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

        var response = await client.PostAsync(
            $"/queues/1/complete?date={date:yyyy-MM-dd}",
            content: null);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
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
        var appointment = await booking.Content.ReadFromJsonAsync<AppointmentResponse>();
        Assert.NotNull(appointment);

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ClinicDbContext>();
            var entity = await db.Appointments.SingleAsync(item => item.Id == appointment.Id);
            entity.Status = AppointmentStatuses.Waiting;
            entity.QueueNumber = 1;
            await db.SaveChangesAsync();
        }

        var queue = await client.GetFromJsonAsync<StaffQueueResponse>(
            $"/staff/queues/1?date={date:yyyy-MM-dd}");

        Assert.NotNull(queue);
        var waiting = Assert.Single(queue.Waiting);
        Assert.Equal(appointment.Id, waiting.AppointmentId);
        Assert.Equal("Bệnh nhân chờ khám", waiting.PatientName);
        Assert.Equal("0900000000", waiting.Phone);
    }
}
