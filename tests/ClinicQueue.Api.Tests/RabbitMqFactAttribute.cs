namespace ClinicQueue.Api.Tests;

public sealed class RabbitMqFactAttribute : FactAttribute
{
    public RabbitMqFactAttribute()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("RABBITMQ_TEST_HOST")))
        {
            Skip = "Set RABBITMQ_TEST_HOST to run RabbitMQ integration tests.";
        }
    }
}
