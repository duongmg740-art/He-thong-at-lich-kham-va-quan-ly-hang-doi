using System.Security.Cryptography;
using Microsoft.AspNetCore.DataProtection;

namespace ClinicQueue.Api.Services;

public sealed class AppointmentAccessTokenService
{
    private readonly IDataProtector _protector;

    public AppointmentAccessTokenService(IDataProtectionProvider provider)
    {
        _protector = provider.CreateProtector("ClinicQueue.AppointmentAccess.v1");
    }

    public string Create(Guid appointmentId) => _protector.Protect(appointmentId.ToString("N"));

    public bool IsValid(Guid appointmentId, string? token)
    {
        if (string.IsNullOrWhiteSpace(token))
        {
            return false;
        }

        try
        {
            return Guid.TryParseExact(_protector.Unprotect(token), "N", out var protectedId) &&
                protectedId == appointmentId;
        }
        catch (CryptographicException)
        {
            return false;
        }
    }
}
