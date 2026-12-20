using ClinicQueue.Api.Data;
using ClinicQueue.Api.Services;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;

namespace ClinicQueue.Api.Tests;

public sealed class ClinicApiFactory : WebApplicationFactory<Program>
{
    private readonly bool _enableHostedServices;
    private readonly string _databasePath = Path.Combine(
        Path.GetTempPath(),
        $"clinic-queue-tests-{Guid.NewGuid():N}.db");

    public ClinicApiFactory(bool enableHostedServices = false)
    {
        _enableHostedServices = enableHostedServices;
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.ConfigureAppConfiguration((_, configuration) =>
        {
            var settings = new Dictionary<string, string?>
            {
                ["StaffAuth:Username"] = "test-staff",
                ["StaffAuth:Password"] = "test-password",
                ["Health:PendingNumberWarningAfterSeconds"] = "120"
            };
            AddIfConfigured(settings, "RabbitMq:HostName", "RABBITMQ_TEST_HOST");
            AddIfConfigured(settings, "RabbitMq:UserName", "RABBITMQ_TEST_USERNAME");
            AddIfConfigured(settings, "RabbitMq:Password", "RABBITMQ_TEST_PASSWORD");
            configuration.AddInMemoryCollection(settings);
        });
        builder.ConfigureServices(services =>
        {
            services.RemoveAll<ClinicDbContext>();
            services.RemoveAll<DbContextOptions<ClinicDbContext>>();
            services.AddDbContext<ClinicDbContext>(options =>
                options.UseSqlite($"Data Source={_databasePath};Pooling=False"));
            services.RemoveAll<IRabbitMqHealthProbe>();
            services.AddSingleton<TestRabbitMqHealthProbe>();
            services.AddSingleton<IRabbitMqHealthProbe>(provider =>
                provider.GetRequiredService<TestRabbitMqHealthProbe>());
            if (!_enableHostedServices)
            {
                services.RemoveAll<IHostedService>();
            }
        });
    }

    private static void AddIfConfigured(
        IDictionary<string, string?> settings,
        string configurationKey,
        string environmentVariable)
    {
        var value = Environment.GetEnvironmentVariable(environmentVariable);
        if (!string.IsNullOrWhiteSpace(value))
        {
            settings[configurationKey] = value;
        }
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (disposing)
        {
            foreach (var path in new[] { _databasePath, $"{_databasePath}-shm", $"{_databasePath}-wal" })
            {
                if (File.Exists(path))
                {
                    File.Delete(path);
                }
            }
        }
    }
}
