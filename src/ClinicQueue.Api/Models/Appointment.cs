namespace ClinicQueue.Api.Models;

public static class AppointmentStatuses
{
    public const string PendingNumber = "PendingNumber";
    public const string Waiting = "Waiting";
    public const string Serving = "Serving";
    public const string Completed = "Completed";
    public const string Cancelled = "Cancelled";
}

public sealed class Appointment
{
    public Guid Id { get; set; }
    public required string PatientName { get; set; }
    public required string Phone { get; set; }
    public int DoctorId { get; set; }
    public required Doctor Doctor { get; set; }
    public int SlotId { get; set; }
    public required AppointmentSlot Slot { get; set; }
    public required string Status { get; set; }
    public int? QueueNumber { get; set; }
    public DateTime CreatedAt { get; set; }
}
