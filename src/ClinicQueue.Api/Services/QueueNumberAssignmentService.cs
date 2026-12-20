using ClinicQueue.Api.Contracts;
using ClinicQueue.Api.Data;
using ClinicQueue.Api.Models;
using Microsoft.EntityFrameworkCore;

namespace ClinicQueue.Api.Services;

public sealed class QueueNumberAssignmentService(ClinicDbContext db)
{
    public async Task AssignAsync(Guid appointmentId, CancellationToken cancellationToken)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);

        var appointment = await db.Appointments
            .Include(item => item.Slot)
            .FirstOrDefaultAsync(item => item.Id == appointmentId, cancellationToken);

        if (appointment is null || appointment.Status != AppointmentStatuses.PendingNumber)
        {
            return;
        }

        var queueDate = appointment.Slot.StartsAt.Date;
        var currentMaxNumber = await db.Appointments
            .Where(item =>
                item.DoctorId == appointment.DoctorId &&
                item.Slot.StartsAt >= queueDate &&
                item.Slot.StartsAt < queueDate.AddDays(1) &&
                item.QueueNumber != null)
            .MaxAsync(item => item.QueueNumber, cancellationToken);
        var nextNumber = (currentMaxNumber ?? 0) + 1;

        appointment.QueueNumber = nextNumber;
        appointment.Status = AppointmentStatuses.Waiting;
        await db.SaveChangesAsync(cancellationToken);

        var queue = await db.DoctorQueues
            .AsNoTracking()
            .FirstOrDefaultAsync(item =>
                item.DoctorId == appointment.DoctorId && item.QueueDate == queueDate, cancellationToken);
        var waitingCount = await db.Appointments.CountAsync(item =>
            item.DoctorId == appointment.DoctorId &&
            item.Slot.StartsAt >= queueDate &&
            item.Slot.StartsAt < queueDate.AddDays(1) &&
            item.Status == AppointmentStatuses.Waiting, cancellationToken);

        db.OutboxMessages.Add(QueueEventFactory.Create(
            new QueueUpdatedMessage(
                appointment.Id,
                appointment.DoctorId,
                queueDate,
                appointment.QueueNumber,
                queue?.CurrentServingNumber ?? 0,
                waitingCount,
                appointment.Status)));
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }
}
