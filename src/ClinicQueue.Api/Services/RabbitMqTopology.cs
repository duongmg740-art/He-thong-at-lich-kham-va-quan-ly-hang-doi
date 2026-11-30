using RabbitMQ.Client;

namespace ClinicQueue.Api.Services;

public static class RabbitMqTopology
{
    public const string EventsExchange = "clinic.events";
    public const string DeadLetterExchange = "clinic.dead";
    public const string NumberingQueue = "appointment.numbering";
    public const string NumberingDeadQueue = "appointment.numbering.dead";
    public const string NotificationQueue = "queue.notifications";
    public const string NumberRequestRoutingKey = "appointment.number.requested";
    public const string QueueUpdateRoutingKey = "queue.updated";

    public static void DeclareEventsExchange(IModel channel)
    {
        channel.ExchangeDeclare(EventsExchange, ExchangeType.Topic, durable: true);
    }

    public static void DeclareNumberingTopology(IModel channel)
    {
        DeclareEventsExchange(channel);
        channel.ExchangeDeclare(DeadLetterExchange, ExchangeType.Direct, durable: true);
        channel.QueueDeclare(NumberingDeadQueue, durable: true, exclusive: false, autoDelete: false);
        channel.QueueBind(NumberingDeadQueue, DeadLetterExchange, NumberingDeadQueue);
        channel.QueueDeclare(
            NumberingQueue,
            durable: true,
            exclusive: false,
            autoDelete: false,
            arguments: new Dictionary<string, object>
            {
                ["x-dead-letter-exchange"] = DeadLetterExchange,
                ["x-dead-letter-routing-key"] = NumberingDeadQueue
            });
        channel.QueueBind(NumberingQueue, EventsExchange, NumberRequestRoutingKey);
    }

    public static void DeclareNotificationTopology(IModel channel)
    {
        DeclareEventsExchange(channel);
        channel.QueueDeclare(NotificationQueue, durable: true, exclusive: false, autoDelete: false);
        channel.QueueBind(NotificationQueue, EventsExchange, QueueUpdateRoutingKey);
    }
}
