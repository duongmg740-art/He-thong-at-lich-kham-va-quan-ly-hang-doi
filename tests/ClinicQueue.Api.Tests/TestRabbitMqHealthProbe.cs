using ClinicQueue.Api.Services;

namespace ClinicQueue.Api.Tests;

public sealed class TestRabbitMqHealthProbe : IRabbitMqHealthProbe
{
    public bool IsAvailable { get; set; }

    public Task<bool> IsAvailableAsync(CancellationToken cancellationToken) =>
        Task.FromResult(IsAvailable);
}
