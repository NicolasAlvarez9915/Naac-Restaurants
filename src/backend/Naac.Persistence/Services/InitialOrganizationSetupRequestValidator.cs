using System.ComponentModel.DataAnnotations;

namespace Naac.Persistence.Services;

public sealed record InitialOrganizationSetupRequest(
    string? Email,
    string? DisplayName,
    string? Password,
    string? LegalName,
    string? CommercialName);

public sealed record ValidatedInitialOrganizationSetupRequest(
    string Email,
    string DisplayName,
    string Password,
    string LegalName,
    string? CommercialName);

public static class InitialOrganizationSetupRequestValidator
{
    public static ValidatedInitialOrganizationSetupRequest Validate(
        InitialOrganizationSetupRequest request)
    {
        var email = request.Email?.Trim() ?? string.Empty;
        var displayName = request.DisplayName?.Trim() ?? string.Empty;
        var legalName = request.LegalName?.Trim() ?? string.Empty;
        var commercialName = string.IsNullOrWhiteSpace(request.CommercialName)
            ? null
            : request.CommercialName.Trim();

        if (email.Length is 0 or > 256 || !new EmailAddressAttribute().IsValid(email))
            throw new ArgumentException("El correo no tiene un formato válido.");
        if (displayName.Length is 0 or > 120)
            throw new ArgumentException("El nombre visible debe tener entre 1 y 120 caracteres.");
        if (legalName.Length is 0 or > 200)
            throw new ArgumentException("El nombre legal debe tener entre 1 y 200 caracteres.");
        if (commercialName is { Length: > 200 })
            throw new ArgumentException("El nombre comercial no puede superar 200 caracteres.");
        if (string.IsNullOrEmpty(request.Password))
            throw new ArgumentException("La contraseña es obligatoria.");

        return new ValidatedInitialOrganizationSetupRequest(
            email,
            displayName,
            request.Password,
            legalName,
            commercialName);
    }
}
