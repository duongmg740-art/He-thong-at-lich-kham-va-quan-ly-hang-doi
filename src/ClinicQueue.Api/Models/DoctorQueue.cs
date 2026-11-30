namespace ClinicQueue.Api.Models;

public sealed class DoctorQueue
{
    public int DoctorId { get; set; }
    public DateTime QueueDate { get; set; }
    public int CurrentServingNumber { get; set; }
}
