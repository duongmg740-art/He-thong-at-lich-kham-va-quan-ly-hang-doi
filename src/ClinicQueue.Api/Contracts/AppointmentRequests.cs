namespace ClinicQueue.Api.Contracts;

public sealed record CreateAppointmentRequest(
    string PatientName,
    string Phone,
    int SlotId);
