using ClinicQueue.Api.Models;
using Microsoft.EntityFrameworkCore;

namespace ClinicQueue.Api.Data;

public sealed class ClinicDbContext(DbContextOptions<ClinicDbContext> options) : DbContext(options)
{
    public DbSet<Doctor> Doctors => Set<Doctor>();
    public DbSet<AppointmentSlot> AppointmentSlots => Set<AppointmentSlot>();
    public DbSet<Appointment> Appointments => Set<Appointment>();
    public DbSet<DoctorQueue> DoctorQueues => Set<DoctorQueue>();
    public DbSet<OutboxMessage> OutboxMessages => Set<OutboxMessage>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Doctor>(entity =>
        {
            entity.Property(doctor => doctor.Name).HasMaxLength(120).IsRequired();
            entity.Property(doctor => doctor.Specialty).HasMaxLength(120).IsRequired();
            entity.Property(doctor => doctor.Room).HasMaxLength(40).IsRequired();
            entity.Property(doctor => doctor.Description).HasMaxLength(400).IsRequired();
        });

        modelBuilder.Entity<AppointmentSlot>(entity =>
        {
            entity.HasIndex(slot => new { slot.DoctorId, slot.StartsAt }).IsUnique();
            entity.HasOne(slot => slot.Doctor)
                .WithMany(doctor => doctor.Slots)
                .HasForeignKey(slot => slot.DoctorId);
        });

        modelBuilder.Entity<Appointment>(entity =>
        {
            entity.HasIndex(appointment => new
            {
                appointment.DoctorId,
                appointment.SlotId,
                appointment.QueueNumber
            }).IsUnique();
            entity.Property(appointment => appointment.PatientName).HasMaxLength(120).IsRequired();
            entity.Property(appointment => appointment.Phone).HasMaxLength(30).IsRequired();
            entity.Property(appointment => appointment.Status).HasMaxLength(24).IsRequired();
            entity.HasOne(appointment => appointment.Doctor).WithMany().HasForeignKey(appointment => appointment.DoctorId);
            entity.HasOne(appointment => appointment.Slot).WithMany().HasForeignKey(appointment => appointment.SlotId);
        });

        modelBuilder.Entity<DoctorQueue>()
            .HasKey(queue => new { queue.DoctorId, queue.QueueDate });

        modelBuilder.Entity<OutboxMessage>(entity =>
        {
            entity.HasIndex(message => new { message.PublishedAt, message.CreatedAt });
            entity.Property(message => message.RoutingKey).HasMaxLength(80).IsRequired();
            entity.Property(message => message.Payload).IsRequired();
        });
    }
}
