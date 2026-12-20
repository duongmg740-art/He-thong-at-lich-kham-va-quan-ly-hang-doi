using System.Text.Json;
using ClinicQueue.Api.Contracts;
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
                        await using var scope = scopeFactory.CreateAsyncScope();
                        var assignment = scope.ServiceProvider
                            .GetRequiredService<QueueNumberAssignmentService>();
                        await assignment.AssignAsync(request.AppointmentId, stoppingToken);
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

    private static async Task WaitForShutdownAsync(CancellationToken cancellationToken)
    {
        await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
    }
}
