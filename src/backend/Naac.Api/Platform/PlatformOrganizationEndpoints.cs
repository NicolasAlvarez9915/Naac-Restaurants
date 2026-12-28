using System.Data;
using System.Security.Claims;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Naac.Api.Authorization;
using Naac.Persistence;
using Naac.Persistence.Entities;
using Naac.Persistence.Tenancy;

namespace Naac.Api.Platform;

public static class PlatformOrganizationEndpoints
{
    private const string OrganizationsManage = "organizations.manage";
    private const string RolesManage = "roles.manage";

    public static IEndpointRouteBuilder MapPlatformOrganizationEndpoints(
        this IEndpointRouteBuilder endpoints)
    {
        var routes = endpoints.MapGroup("/api/platform/organizations").RequireAuthorization();
        routes.MapGet("", ListOrganizationsAsync);
        // The middleware treats an {organizationId} route value as tenant context.
        routes.MapGet("/{id:guid}", GetOrganizationAsync);

        var writes = routes.AddEndpointFilter(MapDatabaseConflictAsync);
        writes.MapPost("", CreateOrganizationAsync);
        writes.MapPut("/{id:guid}/settings", UpdateSettingsAsync);
        writes.MapPut("/{id:guid}/status", ChangeStatusAsync);
        return endpoints;
    }

    private static async ValueTask<object?> MapDatabaseConflictAsync(
        EndpointFilterInvocationContext context,
        EndpointFilterDelegate next)
    {
        try
        {
            return await next(context);
        }
        catch (DbUpdateConcurrencyException)
        {
            return Results.Conflict(new
            {
                error = "La organización cambió durante la operación. Actualiza los datos e inténtalo nuevamente."
            });
        }
        catch (Exception exception) when (
            exception.GetBaseException() is SqlException { Number: 1205 or 2601 or 2627 })
        {
            return Results.Conflict(new
            {
                error = "La organización cambió durante la operación. Actualiza los datos e inténtalo nuevamente."
            });
        }
    }

    private static async Task<IResult> ListOrganizationsAsync(
        HttpContext context,
        NaacDbContext db,
        PermissionResolver permissionResolver,
        CancellationToken cancellationToken)
    {
        if (!await HasOrganizationsPermissionAsync(
                context.User, permissionResolver, cancellationToken))
        {
            return Results.Forbid();
        }

        var organizations = await db.Organizations
            .AsNoTracking()
            .OrderBy(organization => organization.LegalName)
            .ThenBy(organization => organization.OrganizationId)
            .Select(organization => new PlatformOrganizationSummaryResponse(
                organization.OrganizationId,
                organization.LegalName,
                organization.CommercialName,
                organization.Status.ToString(),
                organization.TimeZoneId,
                organization.CreatedAtUtc,
                organization.UpdatedAtUtc))
            .ToListAsync(cancellationToken);

        return Results.Ok(organizations);
    }

    private static async Task<IResult> GetOrganizationAsync(
        Guid id,
        HttpContext context,
        NaacDbContext db,
        PermissionResolver permissionResolver,
        CancellationToken cancellationToken)
    {
        if (!await HasOrganizationsPermissionAsync(
                context.User, permissionResolver, cancellationToken))
        {
            return Results.Forbid();
        }

        var organization = await db.Organizations
            .AsNoTracking()
            .SingleOrDefaultAsync(
                item => item.OrganizationId == id,
                cancellationToken);
        return organization is null
            ? Results.NotFound()
            : Results.Ok(ToResponse(organization));
    }

    private static async Task<IResult> CreateOrganizationAsync(
        PlatformOrganizationRequest request,
        HttpContext context,
        NaacDbContext db,
        PermissionResolver permissionResolver,
        TenantContext tenantContext,
        CancellationToken cancellationToken)
    {
        if (!await HasOrganizationsPermissionAsync(
                context.User, permissionResolver, cancellationToken))
        {
            return Results.Forbid();
        }

        if (!TryNormalize(request, out var normalized, out var validationError))
        {
            return Results.BadRequest(new { error = validationError });
        }

        var actorUserId = GetActorUserId(context.User);
        if (actorUserId is null)
        {
            return Results.Unauthorized();
        }

        var now = DateTime.UtcNow;
        var organization = new Organization
        {
            OrganizationId = Guid.NewGuid(),
            LegalName = normalized!.LegalName,
            CommercialName = normalized.CommercialName,
            TaxIdentifier = normalized.TaxIdentifier,
            TimeZoneId = normalized.TimeZoneId,
            Status = OrganizationStatus.PendingSetup,
            CreatedAtUtc = now,
            UpdatedAtUtc = now
        };

        tenantContext.SetValidatedOrganization(organization.OrganizationId);
        await using var transaction = await BeginSerializableTransactionAsync(
            db, cancellationToken);
        db.Organizations.Add(organization);
        AddAuditEvents(
            db,
            actorUserId.Value,
            organization,
            "platform.organization.created",
            "organization.created",
            new
            {
                legalName = organization.LegalName,
                commercialName = organization.CommercialName,
                timeZoneId = organization.TimeZoneId,
                status = organization.Status.ToString()
            },
            now);

        await db.SaveChangesAsync(cancellationToken);
        await CommitAsync(transaction, cancellationToken);
        return Results.Created(
            $"/api/platform/organizations/{organization.OrganizationId}",
            ToResponse(organization));
    }

    private static async Task<IResult> UpdateSettingsAsync(
        Guid id,
        PlatformOrganizationRequest request,
        HttpContext context,
        NaacDbContext db,
        PermissionResolver permissionResolver,
        TenantContext tenantContext,
        CancellationToken cancellationToken)
    {
        if (!await HasOrganizationsPermissionAsync(
                context.User, permissionResolver, cancellationToken))
        {
            return Results.Forbid();
        }

        if (!TryNormalize(request, out var normalized, out var validationError))
        {
            return Results.BadRequest(new { error = validationError });
        }

        var actorUserId = GetActorUserId(context.User);
        if (actorUserId is null)
        {
            return Results.Unauthorized();
        }

        if (!await db.Organizations.AsNoTracking()
                .AnyAsync(item => item.OrganizationId == id, cancellationToken))
        {
            return Results.NotFound();
        }

        tenantContext.SetValidatedOrganization(id);
        await using var transaction = await BeginSerializableTransactionAsync(
            db, cancellationToken);
        var organization = await db.Organizations
            .SingleOrDefaultAsync(item => item.OrganizationId == id, cancellationToken);
        if (organization is null)
        {
            return Results.NotFound();
        }
        if (organization.Status == OrganizationStatus.Closed)
        {
            return OrganizationConflict("No se pueden editar organizaciones cerradas.");
        }

        var before = SettingsSnapshot(organization);
        var taxIdentifierChanged = organization.TaxIdentifier != normalized!.TaxIdentifier;
        organization.LegalName = normalized.LegalName;
        organization.CommercialName = normalized.CommercialName;
        organization.TaxIdentifier = normalized.TaxIdentifier;
        organization.TimeZoneId = normalized.TimeZoneId;
        organization.UpdatedAtUtc = DateTime.UtcNow;

        AddAuditEvents(
            db,
            actorUserId.Value,
            organization,
            "platform.organization.settings.updated",
            "organization.settings.updated",
            new
            {
                before,
                after = SettingsSnapshot(organization),
                taxIdentifierChanged
            },
            organization.UpdatedAtUtc);

        await db.SaveChangesAsync(cancellationToken);
        await CommitAsync(transaction, cancellationToken);
        return Results.Ok(ToResponse(organization));
    }

    private static async Task<IResult> ChangeStatusAsync(
        Guid id,
        PlatformOrganizationStatusRequest request,
        HttpContext context,
        NaacDbContext db,
        PermissionResolver permissionResolver,
        TenantContext tenantContext,
        CancellationToken cancellationToken)
    {
        if (!await HasOrganizationsPermissionAsync(
                context.User, permissionResolver, cancellationToken))
        {
            return Results.Forbid();
        }

        if (!TryParseRequestedStatus(request.Status, out var requestedStatus))
        {
            return Results.BadRequest(new
            {
                error = "El estado debe ser PendingSetup, Active, Suspended o Closed."
            });
        }

        var actorUserId = GetActorUserId(context.User);
        if (actorUserId is null)
        {
            return Results.Unauthorized();
        }

        if (!await db.Organizations.AsNoTracking()
                .AnyAsync(item => item.OrganizationId == id, cancellationToken))
        {
            return Results.NotFound();
        }

        tenantContext.SetValidatedOrganization(id);
        await using var transaction = await BeginSerializableTransactionAsync(
            db, cancellationToken);
        var organization = await db.Organizations
            .SingleOrDefaultAsync(item => item.OrganizationId == id, cancellationToken);
        if (organization is null)
        {
            return Results.NotFound();
        }

        if (organization.Status == requestedStatus)
        {
            await CommitAsync(transaction, cancellationToken);
            return Results.Ok(ToResponse(organization));
        }

        if (organization.Status == OrganizationStatus.Closed
            || requestedStatus == OrganizationStatus.Closed)
        {
            return OrganizationConflict("El estado Closed es terminal y no se puede asignar desde esta operación.");
        }

        var canTransition = organization.Status switch
        {
            OrganizationStatus.PendingSetup =>
                requestedStatus == OrganizationStatus.Active,
            OrganizationStatus.Active =>
                requestedStatus == OrganizationStatus.Suspended,
            OrganizationStatus.Suspended =>
                requestedStatus == OrganizationStatus.Active,
            _ => false
        };
        if (!canTransition)
        {
            return OrganizationConflict(
                $"No se permite cambiar el estado de {organization.Status} a {requestedStatus}.");
        }

        if (requestedStatus == OrganizationStatus.Active
            && !await HasActiveOrganizationAdministratorAsync(
                db, id, cancellationToken))
        {
            return OrganizationConflict(
                "La organización necesita un administrador activo con permiso organizacional roles.manage para activarse.");
        }

        var previousStatus = organization.Status;
        var now = DateTime.UtcNow;
        organization.Status = requestedStatus;
        organization.UpdatedAtUtc = now;
        AddAuditEvents(
            db,
            actorUserId.Value,
            organization,
            "platform.organization.status.changed",
            "organization.status.changed",
            new
            {
                previousStatus = previousStatus.ToString(),
                newStatus = requestedStatus.ToString()
            },
            now);

        await db.SaveChangesAsync(cancellationToken);
        await CommitAsync(transaction, cancellationToken);
        return Results.Ok(ToResponse(organization));
    }

    private static Task<bool> HasOrganizationsPermissionAsync(
        ClaimsPrincipal principal,
        PermissionResolver permissionResolver,
        CancellationToken cancellationToken) =>
        permissionResolver.HasPlatformPermissionAsync(
            principal,
            OrganizationsManage,
            cancellationToken);

    private static Task<bool> HasActiveOrganizationAdministratorAsync(
        NaacDbContext db,
        Guid organizationId,
        CancellationToken cancellationToken) =>
        db.OrganizationMemberships
            .AsNoTracking()
            .Where(membership =>
                membership.OrganizationId == organizationId
                && membership.Status == OrganizationMembershipStatus.Active
                && membership.User.Status == NaacUserStatus.Active)
            .AnyAsync(membership => membership.RoleAssignments.Any(assignment =>
                assignment.OrganizationId == organizationId
                && assignment.ScopeType == MembershipRoleScopeType.Organization
                && assignment.Role.OrganizationId == organizationId
                && (assignment.Role.AllowedScopeMask
                    & (byte)MembershipRoleScopeType.Organization)
                    == (byte)MembershipRoleScopeType.Organization
                && assignment.Role.Permissions.Any(permission =>
                    permission.PermissionKey == RolesManage)),
                cancellationToken);

    private static bool TryNormalize(
        PlatformOrganizationRequest request,
        out NormalizedOrganization? normalized,
        out string? error)
    {
        var legalName = Clean(request.LegalName);
        var commercialName = Clean(request.CommercialName);
        var taxIdentifier = Clean(request.TaxIdentifier)?.ToUpperInvariant();
        var timeZoneId = Clean(request.TimeZoneId);

        if (legalName is null || legalName.Length > 200)
        {
            normalized = null;
            error = "La razón social es obligatoria y admite hasta 200 caracteres.";
            return false;
        }
        if (commercialName?.Length > 200)
        {
            normalized = null;
            error = "El nombre comercial admite hasta 200 caracteres.";
            return false;
        }
        if (taxIdentifier?.Length > 32)
        {
            normalized = null;
            error = "La identificación admite hasta 32 caracteres.";
            return false;
        }
        if (timeZoneId is null
            || timeZoneId.Length > 64
            || !IsIanaTimeZone(timeZoneId))
        {
            normalized = null;
            error = "Indica una zona horaria IANA válida de hasta 64 caracteres.";
            return false;
        }

        normalized = new NormalizedOrganization(
            legalName,
            commercialName,
            taxIdentifier,
            timeZoneId);
        error = null;
        return true;
    }

    private static bool IsIanaTimeZone(string timeZoneId) =>
        TimeZoneInfo.TryFindSystemTimeZoneById(timeZoneId, out var timeZone)
        && (timeZone.HasIanaId || timeZoneId == "UTC");

    private static bool TryParseRequestedStatus(
        string? value,
        out OrganizationStatus status)
    {
        var statusName = value?.Trim();
        if (Enum.TryParse(statusName, ignoreCase: true, out status)
            && string.Equals(statusName, status.ToString(), StringComparison.OrdinalIgnoreCase)
            && Enum.IsDefined(status))
        {
            return true;
        }

        status = default;
        return false;
    }

    private static string? Clean(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static object SettingsSnapshot(Organization organization) => new
    {
        legalName = organization.LegalName,
        commercialName = organization.CommercialName,
        timeZoneId = organization.TimeZoneId
    };

    private static void AddAuditEvents(
        NaacDbContext db,
        Guid actorUserId,
        Organization organization,
        string platformAction,
        string organizationAction,
        object details,
        DateTime occurredAtUtc)
    {
        var detailsJson = JsonSerializer.Serialize(details);
        db.PlatformAuditEvents.Add(new PlatformAuditEvent
        {
            AuditEventId = Guid.NewGuid(),
            ActorUserId = actorUserId,
            ActionCode = platformAction,
            SubjectType = nameof(Organization),
            SubjectId = organization.OrganizationId,
            OccurredAtUtc = occurredAtUtc,
            DetailsJson = detailsJson
        });
        db.OrganizationAuditEvents.Add(new OrganizationAuditEvent
        {
            AuditEventId = Guid.NewGuid(),
            OrganizationId = organization.OrganizationId,
            ActorUserId = actorUserId,
            ActionCode = organizationAction,
            SubjectType = nameof(Organization),
            SubjectId = organization.OrganizationId,
            OccurredAtUtc = occurredAtUtc,
            DetailsJson = detailsJson
        });
    }

    private static Guid? GetActorUserId(ClaimsPrincipal principal) =>
        Guid.TryParse(principal.FindFirst(ClaimTypes.NameIdentifier)?.Value, out var userId)
            ? userId
            : null;

    private static async Task<IDbContextTransaction?> BeginSerializableTransactionAsync(
        NaacDbContext db,
        CancellationToken cancellationToken) =>
        db.Database.IsRelational()
            ? await db.Database.BeginTransactionAsync(
                IsolationLevel.Serializable,
                cancellationToken)
            : null;

    private static async Task CommitAsync(
        IDbContextTransaction? transaction,
        CancellationToken cancellationToken)
    {
        if (transaction is not null)
        {
            await transaction.CommitAsync(cancellationToken);
        }
    }

    private static IResult OrganizationConflict(string message) =>
        Results.Conflict(new { error = message });

    private static PlatformOrganizationResponse ToResponse(Organization organization) =>
        new(
            organization.OrganizationId,
            organization.LegalName,
            organization.CommercialName,
            organization.TaxIdentifier,
            organization.TimeZoneId,
            organization.Status.ToString(),
            organization.CreatedAtUtc,
            organization.UpdatedAtUtc);

    private sealed record NormalizedOrganization(
        string LegalName,
        string? CommercialName,
        string? TaxIdentifier,
        string TimeZoneId);
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record PlatformOrganizationRequest(
    string? LegalName,
    string? CommercialName,
    string? TaxIdentifier,
    string? TimeZoneId);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record PlatformOrganizationStatusRequest(string? Status);

public sealed record PlatformOrganizationSummaryResponse(
    Guid OrganizationId,
    string LegalName,
    string? CommercialName,
    string Status,
    string TimeZoneId,
    DateTime CreatedAtUtc,
    DateTime UpdatedAtUtc);

public sealed record PlatformOrganizationResponse(
    Guid OrganizationId,
    string LegalName,
    string? CommercialName,
    string? TaxIdentifier,
    string TimeZoneId,
    string Status,
    DateTime CreatedAtUtc,
    DateTime UpdatedAtUtc);
