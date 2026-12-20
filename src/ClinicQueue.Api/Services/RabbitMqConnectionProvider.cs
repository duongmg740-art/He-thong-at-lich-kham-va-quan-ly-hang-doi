using RabbitMQ.Client;

namespace ClinicQueue.Api.Services;

public sealed class RabbitMqConnectionProvider
{
    private readonly ConnectionFactory _factory;

    public RabbitMqConnectionProvider(IConfiguration configuration)
    {
        var settings = configuration.GetSection("RabbitMq");
        _factory = new ConnectionFactory
        {
            HostName = settings["HostName"] ?? "localhost",
            Port = settings.GetValue("Port", 5672),
            UserName = settings["UserName"] ?? "guest",
            Password = settings["Password"] ?? "guest",
            RequestedConnectionTimeout = TimeSpan.FromSeconds(5),
            DispatchConsumersAsync = true,
            AutomaticRecoveryEnabled = true,
            NetworkRecoveryInterval = TimeSpan.FromSeconds(5)
        };
    }

    public IConnection CreateConnection() => _factory.CreateConnection("clinic-queue-api");
}
