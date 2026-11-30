using System.Text.Json;
using ClinicQueue.Api.Contracts;
using ClinicQueue.Api.Realtime;
using Microsoft.AspNetCore.SignalR;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;

namespace ClinicQueue.Api.Services;

public sealed class QueueNotificationWorker(
    RabbitMqConnectionProvider rabbit,
    IHubContext<QueueHub> hub,
    ILogger<QueueNotificationWorker> logger) : BackgroundService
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
                RabbitMqTopology.DeclareNotificationTopology(channel);
                channel.BasicQos(0, prefetchCount: 1, global: false);

                var consumer = new AsyncEventingBasicConsumer(channel);
                consumer.Received += async (_, delivery) =>
                {
                    try
                    {
                        var message = JsonSerializer.Deserialize<QueueUpdatedMessage>(delivery.Body.Span, JsonOptions);
                        if (message is null)
                        {
                            logger.LogError("Discarding an empty queue-update message {MessageId}.", delivery.BasicProperties.MessageId);
                            channel.BasicNack(delivery.DeliveryTag, multiple: false, requeue: false);
                            return;
                        }

                        await hub.Clients
                            .Group(QueueGroups.ForDoctor(message.DoctorId, message.QueueDate))
                            .SendAsync("QueueUpdated", new
                            {
                                message.DoctorId,
                                message.QueueDate,
                                message.QueueNumber,
                                message.CurrentServingNumber,
                                message.WaitingCount,
                                message.Status
                            }, stoppingToken);
                        await hub.Clients
                            .Group(QueueGroups.ForAppointment(message.AppointmentId))
                            .SendAsync("QueueUpdated", message, stoppingToken);
                        channel.BasicAck(delivery.DeliveryTag, multiple: false);
                    }
                    catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                    {
                        channel.BasicNack(delivery.DeliveryTag, multiple: false, requeue: true);
                    }
                    catch (Exception exception)
                    {
                        logger.LogError(exception, "Could not deliver a queue update through SignalR.");
                        channel.BasicNack(delivery.DeliveryTag, multiple: false, requeue: true);
                        await Task.Delay(TimeSpan.FromSeconds(1), stoppingToken);
                    }
                };

                channel.BasicConsume(RabbitMqTopology.NotificationQueue, autoAck: false, consumer);
                await Task.Delay(Timeout.InfiniteTimeSpan, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception exception)
            {
                logger.LogError(exception, "SignalR notification worker could not connect to RabbitMQ; retrying shortly.");
                await Task.Delay(TimeSpan.FromSeconds(3), stoppingToken);
            }
        }
    }
}
