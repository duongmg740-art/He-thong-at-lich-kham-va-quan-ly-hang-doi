using System.Text.Json;
using ClinicQueue.Api.Contracts;
using ClinicQueue.Api.Models;

namespace ClinicQueue.Api.Services;

public static class QueueEventFactory
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public static OutboxMessage Create(QueueUpdatedMessage message) => new()
    {
        Id = Guid.NewGuid(),
        RoutingKey = RabbitMqTopology.QueueUpdateRoutingKey,
        Payload = JsonSerializer.Serialize(message, JsonOptions),
        CreatedAt = DateTime.UtcNow
    };
}
