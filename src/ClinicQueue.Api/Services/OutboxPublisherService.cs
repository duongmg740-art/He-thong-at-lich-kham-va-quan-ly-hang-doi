using System.Text;
using ClinicQueue.Api.Data;
using Microsoft.EntityFrameworkCore;
using RabbitMQ.Client;

namespace ClinicQueue.Api.Services;

public sealed class OutboxPublisherService(
    IServiceScopeFactory scopeFactory,
    RabbitMqConnectionProvider rabbit,
    ILogger<OutboxPublisherService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                using var connection = rabbit.CreateConnection();
                using var channel = connection.CreateModel();
                RabbitMqTopology.DeclareNumberingTopology(channel);
                RabbitMqTopology.DeclareNotificationTopology(channel);
                channel.ConfirmSelect();

                while (!stoppingToken.IsCancellationRequested)
                {
                    await using var scope = scopeFactory.CreateAsyncScope();
                    var db = scope.ServiceProvider.GetRequiredService<ClinicDbContext>();
                    var messages = await db.OutboxMessages
                        .Where(message => message.PublishedAt == null)
                        .OrderBy(message => message.CreatedAt)
                        .Take(20)
                        .ToListAsync(stoppingToken);

                    if (messages.Count == 0)
                    {
                        await Task.Delay(TimeSpan.FromSeconds(1), stoppingToken);
                        continue;
                    }

                    foreach (var message in messages)
                    {
                        var properties = channel.CreateBasicProperties();
                        properties.Persistent = true;
                        properties.MessageId = message.Id.ToString();
                        properties.ContentType = "application/json";
                        channel.BasicPublish(
                            RabbitMqTopology.EventsExchange,
                            message.RoutingKey,
                            mandatory: true,
                            basicProperties: properties,
                            body: Encoding.UTF8.GetBytes(message.Payload));
                    }

                    channel.WaitForConfirmsOrDie(TimeSpan.FromSeconds(5));
                    var publishedAt = DateTime.UtcNow;
                    foreach (var message in messages)
                    {
                        message.PublishedAt = publishedAt;
                    }

                    await db.SaveChangesAsync(stoppingToken);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception exception)
            {
                logger.LogError(exception, "RabbitMQ outbox publisher failed; retrying shortly.");
                await Task.Delay(TimeSpan.FromSeconds(3), stoppingToken);
            }
        }
    }
}
