using ClinicQueue.Api.Services;
using Microsoft.AspNetCore.SignalR;

namespace ClinicQueue.Api.Realtime;

public sealed class QueueHub(AppointmentAccessTokenService accessTokens) : Hub
{
    public Task JoinDoctorQueue(int doctorId, DateTime date)
    {
        var group = QueueGroups.ForDoctor(doctorId, date);
        return Groups.AddToGroupAsync(Context.ConnectionId, group);
    }

    public Task WatchAppointment(Guid appointmentId, string accessToken)
    {
        if (!accessTokens.IsValid(appointmentId, accessToken))
        {
            throw new HubException("Mã truy cập lịch hẹn không hợp lệ.");
        }

        return Groups.AddToGroupAsync(Context.ConnectionId, QueueGroups.ForAppointment(appointmentId));
    }
}

public static class QueueGroups
{
    public static string ForDoctor(int doctorId, DateTime date) => $"doctor-{doctorId}-{date:yyyyMMdd}";
    public static string ForAppointment(Guid appointmentId) => $"appointment-{appointmentId:N}";
}
