using ClinicQueue.Api.Services;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;

namespace ClinicQueue.Api.Tests;

public sealed class RabbitMqHealthProbeTests
{
    [Fact]
    public async Task IsAvailable_returns_false_when_the_broker_connection_is_refused()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["RabbitMq:HostName"] = "127.0.0.1",
                ["RabbitMq:Port"] = "1",
                ["RabbitMq:UserName"] = "test",
                ["RabbitMq:Password"] = "test"
            })
            .Build();
        var connections = new RabbitMqConnectionProvider(configuration);
        var probe = new RabbitMqHealthProbe(
            connections,
            NullLogger<RabbitMqHealthProbe>.Instance);

        var available = await probe.IsAvailableAsync(CancellationToken.None);

        Assert.False(available);
    }
}
