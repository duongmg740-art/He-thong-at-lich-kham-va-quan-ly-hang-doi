namespace ClinicQueue.Api.Models;

public sealed class AppointmentSlot
{
    public int Id { get; set; }
    public int DoctorId { get; set; }
    public required Doctor Doctor { get; set; }
    public DateTime StartsAt { get; set; }
    public int Capacity { get; set; }
    public int BookedCount { get; set; }
}
