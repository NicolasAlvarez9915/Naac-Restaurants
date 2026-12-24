using System.ComponentModel.DataAnnotations;
using System.Data;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Naac.Persistence;
using Naac.Persistence.Entities;
using Naac.Persistence.Services;
using Naac.Persistence.Tenancy;

namespace Naac.Bootstrapper;

public sealed record BootstrapRequest(
    string Email,
    string DisplayName,
    string LegalName,
    string? CommercialName,
    string Password);

public sealed record BootstrapResult(string Email, string OrganizationName);

public sealed record OrganizationAdminBootstrapPreview(
    string Email,
    Guid UserId,
    Guid OrganizationId,
    string OrganizationName);

public sealed class BootstrapProvisioner(
    NaacDbContext dbContext,
    UserManager<NaacUser> userManager,
    RbacRoleService rbacRoleService,
    TenantContext tenantContext)
{
    public async Task ValidateDatabaseAsync(CancellationToken cancellationToken = default)
    {
        await ValidateDatabaseSchemaAsync(cancellationToken);
        await EnsureDatabaseIsEmptyAsync(cancellationToken);
    }

    public async Task ValidateDatabaseSchemaAsync(CancellationToken cancellationToken = default)
    {
        if (!await dbContext.Database.CanConnectAsync(cancellationToken))
        {
            throw new BootstrapperException(
                "No fue posible conectar con la base de datos de destino. No se realizaron cambios.");
        }

        var migrations = dbContext.Database.GetMigrations();
        if (!migrations.Any())
        {
            throw new BootstrapperException(
                "El proyecto no contiene migraciones; no se puede validar el esquema de destino.");
        }

        var pendingMigrations = await dbContext.Database.GetPendingMigrationsAsync(cancellationToken);
        if (pendingMigrations.Any())
        {
            throw new BootstrapperException(
                "La base de datos tiene migraciones pendientes. Ejecute el migrador por separado antes del bootstrap.");
        }
    }

    public async Task<OrganizationAdminBootstrapPreview> PreviewOrganizationAdminBootstrapAsync(
        string email,
        Guid organizationId,
        CancellationToken cancellationToken = default)
    {
        var normalizedEmail = email.Trim();
        if (normalizedEmail.Length is 0 or > 256 || !new EmailAddressAttribute().IsValid(normalizedEmail))
        {
            throw new BootstrapperException("El correo indicado no tiene un formato válido.");
        }

        var organization = await dbContext.Organizations
            .AsNoTracking()
            .SingleOrDefaultAsync(
                item => item.OrganizationId == organizationId,
                cancellationToken)
            ?? throw new BootstrapperException("La organización indicada no existe. No se realizaron cambios.");

        if (organization.Status != OrganizationStatus.Active)
        {
            throw new BootstrapperException("La organización no está activa. No se realizaron cambios.");
        }

        var user = await userManager.FindByEmailAsync(normalizedEmail);
        if (user is null || user.Status != NaacUserStatus.Active)
        {
            throw new BootstrapperException("El usuario no existe o no está activo. No se realizaron cambios.");
        }

        tenantContext.SetUser(user.Id);
        var membership = await dbContext.OrganizationMemberships
            .AsNoTracking()
            .SingleOrDefaultAsync(
                item => item.OrganizationId == organizationId && item.UserId == user.Id,
                cancellationToken);
        if (membership is null || membership.Status != OrganizationMembershipStatus.Active)
        {
            throw new BootstrapperException(
                "El usuario no tiene una membresía activa en la organización. No se realizaron cambios.");
        }

        tenantContext.SetValidatedOrganization(organizationId);

        if (await dbContext.MembershipRoleAssignments
            .AsNoTracking()
            .AnyAsync(item => item.OrganizationId == organizationId, cancellationToken))
        {
            throw new BootstrapperException(
                "La organización ya tiene asignaciones de roles. No se realizaron cambios.");
        }

        if (await dbContext.OrganizationRoles
            .AsNoTracking()
            .AnyAsync(
                item => item.OrganizationId == organizationId && item.Code == "organization-admin",
                cancellationToken))
        {
            throw new BootstrapperException(
                "La organización ya tiene un clon de organization-admin. No se realizaron cambios.");
        }

        return new OrganizationAdminBootstrapPreview(
            user.Email!,
            user.Id,
            organization.OrganizationId,
            organization.LegalName);
    }

    public async Task<OrganizationRole> BootstrapOrganizationAdminAsync(
        string email,
        Guid organizationId,
        CancellationToken cancellationToken = default)
    {
        if (!dbContext.Database.IsRelational())
        {
            throw new BootstrapperException(
                "El bootstrap requiere un proveedor relacional compatible con transacciones.");
        }

        var preview = await PreviewOrganizationAdminBootstrapAsync(
            email,
            organizationId,
            cancellationToken);

        try
        {
            return await rbacRoleService.BootstrapOrganizationAdminAsync(
                preview.OrganizationId,
                preview.UserId,
                cancellationToken);
        }
        catch (RbacDomainException exception)
        {
            throw new BootstrapperException(
                $"{exception.Message} No se realizaron cambios.");
        }
    }

    public async Task<BootstrapResult> ProvisionAsync(
        BootstrapRequest request,
        CancellationToken cancellationToken = default)
    {
        var normalizedRequest = ValidateRequest(request);
        if (!dbContext.Database.IsRelational())
        {
            throw new BootstrapperException(
                "El bootstrap requiere un proveedor relacional compatible con transacciones.");
        }

        // The connection stays open for the whole transaction, so its context must be ready first.
        var userId = Guid.NewGuid();
        var organizationId = Guid.NewGuid();
        tenantContext.SetUser(userId);
        tenantContext.SetValidatedOrganization(organizationId);
        await using var transaction = await dbContext.Database.BeginTransactionAsync(
            IsolationLevel.Serializable,
            cancellationToken);

        await EnsureDatabaseIsEmptyAsync(cancellationToken);

        var now = DateTime.UtcNow;
        var user = new NaacUser
        {
            Id = userId,
            UserName = normalizedRequest.Email,
            Email = normalizedRequest.Email,
            DisplayName = normalizedRequest.DisplayName,
            Status = NaacUserStatus.Active,
            LockoutEnabled = true,
            CreatedAtUtc = now,
            UpdatedAtUtc = now
        };

        var identityResult = await userManager.CreateAsync(user, normalizedRequest.Password);
        if (!identityResult.Succeeded)
        {
            var errorCodes = string.Join(", ", identityResult.Errors.Select(error => error.Code));
            throw new BootstrapperException(
                $"Identity rechazó los datos de la cuenta ({errorCodes}). No se realizaron cambios.");
        }

        var organization = new Organization
        {
            OrganizationId = organizationId,
            LegalName = normalizedRequest.LegalName,
            CommercialName = normalizedRequest.CommercialName,
            Status = OrganizationStatus.Active,
            CreatedAtUtc = now,
            UpdatedAtUtc = now
        };
        var membership = new OrganizationMembership
        {
            MembershipId = Guid.NewGuid(),
            UserId = user.Id,
            OrganizationId = organization.OrganizationId,
            Status = OrganizationMembershipStatus.Active,
            CreatedAtUtc = now,
            UpdatedAtUtc = now
        };

        dbContext.Organizations.Add(organization);
        dbContext.OrganizationMemberships.Add(membership);
        await dbContext.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        return new BootstrapResult(user.Email!, organization.LegalName);
    }

    private async Task EnsureDatabaseIsEmptyAsync(CancellationToken cancellationToken)
    {
        if (await dbContext.Users.AnyAsync(cancellationToken)
            || await dbContext.Organizations.AnyAsync(cancellationToken))
        {
            throw new BootstrapperException(
                "El bootstrap solo se permite cuando no existen usuarios ni organizaciones. No se realizaron cambios.");
        }
    }

    private static BootstrapRequest ValidateRequest(BootstrapRequest request)
    {
        var email = request.Email.Trim();
        var displayName = request.DisplayName.Trim();
        var legalName = request.LegalName.Trim();
        var commercialName = string.IsNullOrWhiteSpace(request.CommercialName)
            ? null
            : request.CommercialName.Trim();

        if (email.Length is 0 or > 256 || !new EmailAddressAttribute().IsValid(email))
        {
            throw new BootstrapperException("El correo no tiene un formato válido.");
        }

        if (displayName.Length is 0 or > 120)
        {
            throw new BootstrapperException("El nombre visible debe tener entre 1 y 120 caracteres.");
        }

        if (legalName.Length is 0 or > 200)
        {
            throw new BootstrapperException("El nombre legal debe tener entre 1 y 200 caracteres.");
        }

        if (commercialName is { Length: > 200 })
        {
            throw new BootstrapperException("El nombre comercial no puede superar 200 caracteres.");
        }

        if (string.IsNullOrEmpty(request.Password))
        {
            throw new BootstrapperException("La contraseña es obligatoria.");
        }

        return request with
        {
            Email = email,
            DisplayName = displayName,
            LegalName = legalName,
            CommercialName = commercialName
        };
    }
}
