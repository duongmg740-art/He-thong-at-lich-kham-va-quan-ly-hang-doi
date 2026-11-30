using ClinicQueue.Api;
using ClinicQueue.Api.Data;
using ClinicQueue.Api.Realtime;
using ClinicQueue.Api.Services;
using Microsoft.EntityFrameworkCore;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddDbContext<ClinicDbContext>(options =>
    options.UseSqlite(builder.Configuration.GetConnectionString("Clinic")));
builder.Services.AddSignalR();
builder.Services.AddSingleton<RabbitMqConnectionProvider>();
builder.Services.AddHostedService<OutboxPublisherService>();
builder.Services.AddHostedService<QueueNumberWorker>();
builder.Services.AddHostedService<QueueNotificationWorker>();

var app = builder.Build();

await using (var scope = app.Services.CreateAsyncScope())
{
    var db = scope.ServiceProvider.GetRequiredService<ClinicDbContext>();
    await DatabaseSeeder.SeedAsync(db, CancellationToken.None);
}

app.UseDefaultFiles();
app.UseStaticFiles();
app.MapClinicApi();
app.MapHub<QueueHub>("/hubs/queue");

app.Run();

public partial class Program { }
