namespace ClinicQueue.Api.Contracts;

public sealed record DoctorResponse(
    int Id,
    string Name,
    string Specialty,
    string Room,
    string Description);

public sealed record SlotResponse(
    int Id,
    DateTime StartsAt,
    int Capacity,
    int BookedCount,
    int AvailableCount);

public sealed record AppointmentResponse(
    Guid Id,
    string PatientName,
    string Phone,
    int DoctorId,
    string DoctorName,
    string Specialty,
    string Room,
    DateTime StartsAt,
    int? QueueNumber,
    string Status,
    DateTime CreatedAt);

public sealed record AppointmentCreatedResponse(
    AppointmentResponse Appointment,
    string AccessToken);

public sealed record QueueItemResponse(
    int? QueueNumber,
    DateTime StartsAt,
    string Status);

public sealed record QueueResponse(
    int DoctorId,
    string DoctorName,
    DateTime Date,
    int CurrentServingNumber,
    int WaitingCount,
    IReadOnlyList<QueueItemResponse> Waiting);

public sealed record StaffQueueAppointmentResponse(
    Guid AppointmentId,
    int? QueueNumber,
    string PatientName,
    string Phone,
    DateTime StartsAt,
    string Status);

public sealed record StaffQueueResponse(
    int DoctorId,
    string DoctorName,
    DateTime Date,
    int CurrentServingNumber,
    StaffQueueAppointmentResponse? Serving,
    IReadOnlyList<StaffQueueAppointmentResponse> Waiting);
