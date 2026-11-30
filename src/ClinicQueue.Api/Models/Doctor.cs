namespace ClinicQueue.Api.Models;

public sealed class Doctor
{
    public int Id { get; set; }
    public required string Name { get; set; }
    public required string Specialty { get; set; }
    public required string Room { get; set; }
    public required string Description { get; set; }
    public List<AppointmentSlot> Slots { get; set; } = [];
}
