using System.Net;
using System.Net.Http.Json;
using ClinicQueue.Api.Contracts;
using ClinicQueue.Api.Models;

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
}
