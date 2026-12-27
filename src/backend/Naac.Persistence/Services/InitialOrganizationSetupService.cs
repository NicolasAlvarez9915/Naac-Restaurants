using System.Data;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Naac.Persistence.Entities;
using Naac.Persistence.Tenancy;

namespace Naac.Persistence.Services;

public sealed record InitialOrganizationSetupResult(NaacUser User, Guid OrganizationId);

public sealed class InitialOrganizationSetupConflictException(string message) : Exception(message);

public sealed class InitialOrganizationSetupService(
    NaacDbContext dbContext,
    UserManager<NaacUser> userManager,
    RbacRoleService rbacRoleService,
    TenantContext tenantContext)
{
    private const string ApplicationLockResource = "Naac.InitialOrganizationSetup";

    public async Task<bool> IsRequiredAsync(CancellationToken cancellationToken = default) =>
        !await dbContext.Users.AsNoTracking().AnyAsync(cancellationToken)
        && !await dbContext.Organizations.AsNoTracking().AnyAsync(cancellationToken);

    public async Task<InitialOrganizationSetupResult> ProvisionAsync(
        InitialOrganizationSetupRequest request,
        CancellationToken cancellationToken = default)
    {
        var userId = Guid.NewGuid();
        var organizationId = Guid.NewGuid();
        tenantContext.SetUser(userId);
        tenantContext.SetValidatedOrganization(organizationId);

        await using var transaction = await dbContext.Database.BeginTransactionAsync(
            IsolationLevel.Serializable,
            cancellationToken);
        await AcquireApplicationLockAsync(transaction, cancellationToken);
        if (!await IsRequiredAsync(cancellationToken))
        {
            throw new InitialOrganizationSetupConflictException(
                "La configuración inicial ya fue completada.");
        }
        if (!dbContext.Database.IsRelational())
        {
            throw new InvalidOperationException(
                "La configuración inicial requiere una base de datos relacional.");
        }

        var normalized = InitialOrganizationSetupRequestValidator.Validate(request);
        var now = DateTime.UtcNow;
        var user = new NaacUser
        {
            Id = userId,
            UserName = normalized.Email,
            Email = normalized.Email,
            DisplayName = normalized.DisplayName,
            Status = NaacUserStatus.Active,
            LockoutEnabled = true,
            CreatedAtUtc = now,
            UpdatedAtUtc = now
        };
        var identityResult = await userManager.CreateAsync(user, normalized.Password);
        if (!identityResult.Succeeded)
        {
            var errorCodes = string.Join(", ", identityResult.Errors.Select(error => error.Code));
            throw new InitialOrganizationSetupIdentityException(
                $"Identity rechazó los datos de la cuenta ({errorCodes}).");
        }

        var organization = new Organization
        {
            OrganizationId = organizationId,
            LegalName = normalized.LegalName,
            CommercialName = normalized.CommercialName,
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
        await rbacRoleService.BootstrapOrganizationAdminWithinTransactionAsync(
            organization.OrganizationId,
            user.Id,
            cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        return new InitialOrganizationSetupResult(user, organization.OrganizationId);
    }

    private async Task AcquireApplicationLockAsync(
        IDbContextTransaction transaction,
        CancellationToken cancellationToken)
    {
        if (!string.Equals(
            dbContext.Database.ProviderName,
            "Microsoft.EntityFrameworkCore.SqlServer",
            StringComparison.Ordinal))
        {
            return;
        }

        var connection = dbContext.Database.GetDbConnection();
        await using var command = connection.CreateCommand();
        command.Transaction = transaction.GetDbTransaction();
        command.CommandText = """
            DECLARE @result int;
            EXEC @result = sys.sp_getapplock
                @Resource = @resource,
                @LockMode = 'Exclusive',
                @LockOwner = 'Transaction',
                @LockTimeout = 10000;
            SELECT @result;
            """;
        var resource = command.CreateParameter();
        resource.ParameterName = "@resource";
        resource.DbType = DbType.String;
        resource.Size = 255;
        resource.Value = ApplicationLockResource;
        command.Parameters.Add(resource);

        var result = Convert.ToInt32(await command.ExecuteScalarAsync(cancellationToken));
        if (result < 0)
        {
            throw new InitialOrganizationSetupConflictException(
                "No se pudo obtener el bloqueo para la configuración inicial.");
        }
    }
}

public sealed class InitialOrganizationSetupIdentityException(string message) : Exception(message);
