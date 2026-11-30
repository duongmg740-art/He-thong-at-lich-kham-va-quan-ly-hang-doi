using System.Text.Json;
using ClinicQueue.Api.Contracts;
using ClinicQueue.Api.Data;
using ClinicQueue.Api.Models;
using Microsoft.EntityFrameworkCore;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;

namespace ClinicQueue.Api.Services;

public sealed class QueueNumberWorker(
    IServiceScopeFactory scopeFactory,
    RabbitMqConnectionProvider rabbit,
    ILogger<QueueNumberWorker> logger) : BackgroundService
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                using var connection = rabbit.CreateConnection();
                using var channel = connection.CreateModel();
                RabbitMqTopology.DeclareNumberingTopology(channel);
                channel.BasicQos(0, prefetchCount: 1, global: false);

                var consumer = new AsyncEventingBasicConsumer(channel);
                consumer.Received += async (_, delivery) =>
                {
                    if (!TryReadRequest(delivery.Body.Span, out var request))
                    {
                        logger.LogError("Discarding invalid appointment-numbering message {MessageId}.", delivery.BasicProperties.MessageId);
                        channel.BasicNack(delivery.DeliveryTag, multiple: false, requeue: false);
                        return;
                    }

                    try
                    {
                        await AssignNumberAsync(request, stoppingToken);
                        channel.BasicAck(delivery.DeliveryTag, multiple: false);
                    }
                    catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                    {
                        channel.BasicNack(delivery.DeliveryTag, multiple: false, requeue: true);
                    }
                    catch (Exception exception)
                    {
                        logger.LogError(exception, "Could not assign a queue number for appointment {AppointmentId}.", request.AppointmentId);
                        channel.BasicNack(delivery.DeliveryTag, multiple: false, requeue: true);
                        await Task.Delay(TimeSpan.FromSeconds(1), stoppingToken);
                    }
                };

                channel.BasicConsume(RabbitMqTopology.NumberingQueue, autoAck: false, consumer);
                await WaitForShutdownAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception exception)
            {
                logger.LogError(exception, "Queue-number worker could not connect to RabbitMQ; retrying shortly.");
                await Task.Delay(TimeSpan.FromSeconds(3), stoppingToken);
            }
        }
    }

    private static bool TryReadRequest(ReadOnlySpan<byte> body, out NumberRequestMessage request)
    {
        try
        {
            request = JsonSerializer.Deserialize<NumberRequestMessage>(body, JsonOptions)!;
            return request is not null && request.AppointmentId != Guid.Empty;
        }
        catch (JsonException)
        {
            request = null!;
            return false;
        }
    }

    private async Task AssignNumberAsync(NumberRequestMessage request, CancellationToken cancellationToken)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ClinicDbContext>();
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);

        var appointment = await db.Appointments
            .Include(item => item.Slot)
            .FirstOrDefaultAsync(item => item.Id == request.AppointmentId, cancellationToken);

        if (appointment is null || appointment.Status != AppointmentStatuses.PendingNumber)
        {
            return;
        }

        var queueDate = appointment.Slot.StartsAt.Date;
        var nextNumber = await db.Appointments
            .Where(item =>
                item.DoctorId == appointment.DoctorId &&
                item.Slot.StartsAt >= queueDate &&
                item.Slot.StartsAt < queueDate.AddDays(1) &&
                item.QueueNumber != null)
            .Select(item => item.QueueNumber ?? 0)
            .DefaultIfEmpty(0)
            .MaxAsync(cancellationToken) + 1;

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

    private static async Task WaitForShutdownAsync(CancellationToken cancellationToken)
    {
        await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
    }
}
