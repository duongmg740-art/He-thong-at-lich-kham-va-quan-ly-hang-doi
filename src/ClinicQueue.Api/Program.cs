using ClinicQueue.Api;
using ClinicQueue.Api.Data;
using ClinicQueue.Api.Realtime;
using ClinicQueue.Api.Services;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using System.Threading.RateLimiting;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddDbContext<ClinicDbContext>(options =>
    options.UseSqlite(builder.Configuration.GetConnectionString("Clinic")));
builder.Services.AddDataProtection().SetApplicationName("ClinicQueue");
builder.Services.AddSingleton<AppointmentAccessTokenService>();
builder.Services.AddOptions<StaffAuthOptions>()
    .BindConfiguration("StaffAuth")
    .Validate(options =>
        !string.IsNullOrWhiteSpace(options.Username) &&
        options.Username.Length <= 128 &&
        !string.IsNullOrWhiteSpace(options.Password) &&
        options.Password.Length >= 12 &&
        options.Password.Length <= 256,
        "Configure StaffAuth:Username and a password of 12 to 256 characters before starting the application.")
    .ValidateOnStart();
builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
    .AddCookie(options =>
    {
        options.Cookie.Name = ".ClinicQueue.Staff";
        options.Cookie.HttpOnly = true;
        options.Cookie.SameSite = SameSiteMode.Strict;
        options.Cookie.SecurePolicy = builder.Environment.IsDevelopment()
            ? CookieSecurePolicy.SameAsRequest
            : CookieSecurePolicy.Always;
        options.ExpireTimeSpan = TimeSpan.FromHours(8);
        options.SlidingExpiration = true;
        options.Events.OnRedirectToLogin = context =>
        {
            context.Response.StatusCode = StatusCodes.Status401Unauthorized;
            return Task.CompletedTask;
        };
        options.Events.OnRedirectToAccessDenied = context =>
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            return Task.CompletedTask;
        };
    });
builder.Services.AddAuthorization(options =>
    options.AddPolicy("Staff", policy => policy.RequireAuthenticatedUser().RequireRole("Staff")));
builder.Services.AddRateLimiter(options =>
    options.AddPolicy("staff-login", context =>
        RateLimitPartition.GetFixedWindowLimiter(
            context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
            _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = 5,
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0,
                AutoReplenishment = true
            })));
builder.Services.AddSignalR();
builder.Services.AddSingleton<RabbitMqConnectionProvider>();
builder.Services.AddSingleton<IRabbitMqHealthProbe, RabbitMqHealthProbe>();
builder.Services.AddScoped<QueueNumberAssignmentService>();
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
app.UseRateLimiter();
app.UseAuthentication();
app.UseAuthorization();
app.MapClinicApi();
app.MapHub<QueueHub>("/hubs/queue");

app.Run();

public partial class Program { }
