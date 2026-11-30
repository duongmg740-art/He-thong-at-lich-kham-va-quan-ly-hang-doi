namespace ClinicQueue.Api.Models;

public sealed class OutboxMessage
{
    public Guid Id { get; set; }
    public required string RoutingKey { get; set; }
    public required string Payload { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime? PublishedAt { get; set; }
}
