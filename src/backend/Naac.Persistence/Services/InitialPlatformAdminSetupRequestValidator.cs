using System.ComponentModel.DataAnnotations;

namespace Naac.Persistence.Services;

public sealed record InitialPlatformAdminSetupRequest(
    string? Email,
    string? DisplayName,
    string? Password);

public sealed record ValidatedInitialPlatformAdminSetupRequest(
    string Email,
    string DisplayName,
    string Password);

public static class InitialPlatformAdminSetupRequestValidator
{
    public static ValidatedInitialPlatformAdminSetupRequest Validate(
        InitialPlatformAdminSetupRequest request)
    {
        var email = request.Email?.Trim() ?? string.Empty;
        var displayName = request.DisplayName?.Trim() ?? string.Empty;

        if (email.Length is 0 or > 256 || !new EmailAddressAttribute().IsValid(email))
            throw new ArgumentException("El correo no tiene un formato válido.");
        if (displayName.Length is 0 or > 120)
            throw new ArgumentException("El nombre visible debe tener entre 1 y 120 caracteres.");
        if (string.IsNullOrEmpty(request.Password))
            throw new ArgumentException("La contraseña es obligatoria.");

        return new ValidatedInitialPlatformAdminSetupRequest(
            email,
            displayName,
            request.Password);
    }
}
