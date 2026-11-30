namespace ClinicQueue.Api.Contracts;

public sealed record NumberRequestMessage(Guid AppointmentId);

public sealed record QueueUpdatedMessage(
    Guid AppointmentId,
    int DoctorId,
    DateTime QueueDate,
    int? QueueNumber,
    int CurrentServingNumber,
    int WaitingCount,
    string Status);
