using RabbitMQ.Client;
using RabbitMQ.Client.Exceptions;

namespace ClinicQueue.Api.Services;

public interface IRabbitMqHealthProbe
{
    Task<bool> IsAvailableAsync(CancellationToken cancellationToken);
}

public sealed class RabbitMqHealthProbe(
    RabbitMqConnectionProvider connections,
    ILogger<RabbitMqHealthProbe> logger) : IRabbitMqHealthProbe
{
    public Task<bool> IsAvailableAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        try
        {
            using var connection = connections.CreateConnection();
            using var channel = connection.CreateModel();
            return Task.FromResult(connection.IsOpen && channel.IsOpen);
        }
        catch (BrokerUnreachableException exception)
        {
            logger.LogWarning(exception, "RabbitMQ readiness check could not connect to the broker.");
            return Task.FromResult(false);
        }
        catch (TimeoutException exception)
        {
            logger.LogWarning(exception, "RabbitMQ readiness check timed out.");
            return Task.FromResult(false);
        }
    }
}
