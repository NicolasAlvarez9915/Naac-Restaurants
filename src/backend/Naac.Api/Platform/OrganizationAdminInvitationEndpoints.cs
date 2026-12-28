using System.ComponentModel.DataAnnotations;
using System.Data;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Naac.Api.Authorization;
using Naac.Persistence;
using Naac.Persistence.Entities;
using Naac.Persistence.Services;
using Naac.Persistence.Tenancy;

namespace Naac.Api.Platform;

public static class OrganizationAdminInvitationEndpoints
{
    private const string OrganizationsManage = "organizations.manage";
    private const string PlatformAdminTemplateCode = "platform-admin";
    private const string InvitationSubjectType = nameof(OrganizationAdminInvitation);
    private const string OrganizationSubjectType = nameof(Organization);
    private const string RolesManage = "roles.manage";
    private static readonly TimeSpan InvitationLifetime = TimeSpan.FromHours(48);

    public static IEndpointRouteBuilder MapOrganizationAdminInvitationEndpoints(
        this IEndpointRouteBuilder endpoints)
    {
        var administration = endpoints
            .MapGroup("/api/platform/organizations/{id:guid}/owner-invitations")
            .RequireAuthorization();
        administration.MapGet("", ListInvitationsAsync);

        var administrationWrites = administration.AddEndpointFilter(MapDatabaseConflictAsync);
        administrationWrites.MapPost("", CreateInvitationAsync);
        administrationWrites.MapDelete("/{invitationId:guid}", RevokeInvitationAsync);

        var acceptance = endpoints.MapGroup("/api/auth/organization-owner-invitations");
        acceptance.MapGet("/{token}", GetInvitationAsync);
        acceptance.AddEndpointFilter(MapDatabaseConflictAsync)
            .MapPost("/{token}/accept", AcceptInvitationAsync);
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
            return Results.Conflict(new { error = "La invitación cambió durante la operación." });
        }
        catch (Exception exception) when (
            exception.GetBaseException() is SqlException { Number: 1205 or 2601 or 2627 })
        {
            return Results.Conflict(new { error = "La invitación cambió durante la operación." });
        }
    }

    private static async Task<IResult> ListInvitationsAsync(
        Guid id,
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

        if (!await db.Organizations.AsNoTracking()
                .AnyAsync(item => item.OrganizationId == id, cancellationToken))
        {
            return Results.NotFound();
        }

        tenantContext.SetValidatedOrganization(id);
        var now = DateTime.UtcNow;
        var invitations = await db.OrganizationAdminInvitations
            .AsNoTracking()
            .Where(item => item.OrganizationId == id)
            .OrderByDescending(item => item.CreatedAtUtc)
            .Select(item => new OrganizationAdminInvitationListResponse(
                item.OrganizationAdminInvitationId,
                item.Email,
                item.DisplayName,
                item.CreatedAtUtc,
                item.ExpiresAtUtc,
                item.AcceptedAtUtc,
                item.RevokedAtUtc))
            .ToListAsync(cancellationToken);

        return Results.Ok(invitations.Select(invitation => invitation with
        {
            Status = InvitationStatus(
                invitation.AcceptedAtUtc,
                invitation.RevokedAtUtc,
                invitation.ExpiresAtUtc,
                now)
        }));
    }

    private static async Task<IResult> CreateInvitationAsync(
        Guid id,
        OrganizationAdminInvitationRequest request,
        HttpContext context,
        NaacDbContext db,
        PermissionResolver permissionResolver,
        ILookupNormalizer normalizer,
        IConfiguration configuration,
        TenantContext tenantContext,
        CancellationToken cancellationToken)
    {
        if (!await HasOrganizationsPermissionAsync(
                context.User, permissionResolver, cancellationToken))
        {
            return Results.Forbid();
        }

        if (!TryNormalizeInvitation(request, normalizer, out var normalized, out var error))
        {
            return Results.BadRequest(new { error });
        }

        var actorUserId = GetActorUserId(context.User);
        if (actorUserId is null)
        {
            return Results.Unauthorized();
        }
        if (!TryGetAngularOrigin(configuration, out var angularOrigin))
        {
            throw new InvalidOperationException(
                "Configure Cors:AngularOrigin with the trusted Angular origin.");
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
            .SingleAsync(item => item.OrganizationId == id, cancellationToken);
        if (organization.Status != OrganizationStatus.PendingSetup)
        {
            return Results.Conflict(new
            {
                error = "Solo se puede invitar al administrador inicial de una organización PendingSetup."
            });
        }
        if (await HasActiveOrganizationAdministratorAsync(db, id, cancellationToken))
        {
            return Results.Conflict(new
            {
                error = "La organización ya tiene un administrador organizacional activo."
            });
        }

        var actorNormalizedEmail = await db.Users
            .Where(user => user.Id == actorUserId.Value)
            .Select(user => user.NormalizedEmail)
            .SingleOrDefaultAsync(cancellationToken);
        if (actorNormalizedEmail is null)
        {
            return Results.Unauthorized();
        }
        if (string.Equals(
                actorNormalizedEmail,
                normalized!.NormalizedEmail,
                StringComparison.Ordinal))
        {
            return Results.Conflict(new { error = "No puedes invitarte a ti mismo." });
        }

        var existingUser = await db.Users
            .SingleOrDefaultAsync(
                user => user.NormalizedEmail == normalized.NormalizedEmail,
                cancellationToken);
        if (existingUser is not null
            && (existingUser.Status != NaacUserStatus.Active
                || await HasPlatformAdminRoleAsync(db, existingUser.Id, cancellationToken)))
        {
            return Results.Conflict(new
            {
                error = "La identidad invitada no puede ser administradora de esta organización."
            });
        }

        var now = DateTime.UtcNow;
        var unresolved = await db.OrganizationAdminInvitations
            .Where(invitation => invitation.OrganizationId == id
                && invitation.AcceptedAtUtc == null
                && invitation.RevokedAtUtc == null)
            .SingleOrDefaultAsync(cancellationToken);
        if (unresolved is not null && unresolved.ExpiresAtUtc > now)
        {
            return Results.Conflict(new
            {
                error = "Ya existe una invitación vigente para esta organización."
            });
        }

        if (unresolved is not null)
        {
            unresolved.RevokedAtUtc = now;
            AddAuditEvents(
                db,
                actorUserId.Value,
                id,
                unresolved.OrganizationAdminInvitationId,
                "platform.organization-admin-invitation.renewed",
                "organization.owner-invitation.renewed",
                new { normalizedEmail = unresolved.NormalizedEmail },
                now);
            await db.SaveChangesAsync(cancellationToken);
        }

        var tokenBytes = RandomNumberGenerator.GetBytes(32);
        var token = WebEncoders.Base64UrlEncode(tokenBytes);
        var invitation = new OrganizationAdminInvitation
        {
            OrganizationId = id,
            OrganizationAdminInvitationId = Guid.NewGuid(),
            Email = normalized.Email,
            NormalizedEmail = normalized.NormalizedEmail,
            DisplayName = normalized.DisplayName,
            TokenHash = SHA256.HashData(tokenBytes),
            CreatedByUserId = actorUserId.Value,
            CreatedAtUtc = now,
            ExpiresAtUtc = now.Add(InvitationLifetime)
        };
        db.OrganizationAdminInvitations.Add(invitation);
        db.OrganizationAdminInvitationTokenLookups.Add(
            new OrganizationAdminInvitationTokenLookup
            {
                TokenHash = invitation.TokenHash,
                OrganizationId = id,
                OrganizationAdminInvitationId = invitation.OrganizationAdminInvitationId
            });
        AddAuditEvents(
            db,
            actorUserId.Value,
            id,
            invitation.OrganizationAdminInvitationId,
            "platform.organization-admin-invitation.created",
            "organization.owner-invitation.created",
            new { normalizedEmail = invitation.NormalizedEmail },
            now);

        await db.SaveChangesAsync(cancellationToken);
        await CommitAsync(transaction, cancellationToken);

        var acceptanceUrl = $"{angularOrigin}/platform/accept-organization-owner-invitation?token="
            + Uri.EscapeDataString(token);
        return Results.Created(
            $"/api/platform/organizations/{id}/owner-invitations/{invitation.OrganizationAdminInvitationId}",
            new OrganizationAdminInvitationCreatedResponse(
                invitation.OrganizationAdminInvitationId,
                invitation.Email,
                invitation.DisplayName,
                invitation.CreatedAtUtc,
                invitation.ExpiresAtUtc,
                unresolved is null ? "Created" : "Renewed",
                acceptanceUrl));
    }

    private static async Task<IResult> RevokeInvitationAsync(
        Guid id,
        Guid invitationId,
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
        var invitation = await db.OrganizationAdminInvitations
            .SingleOrDefaultAsync(
                item => item.OrganizationId == id
                    && item.OrganizationAdminInvitationId == invitationId,
                cancellationToken);
        var now = DateTime.UtcNow;
        if (invitation is null)
        {
            return Results.NotFound();
        }
        if (invitation.AcceptedAtUtc is not null
            || invitation.RevokedAtUtc is not null
            || invitation.ExpiresAtUtc <= now)
        {
            return Results.Conflict(new { error = "La invitación ya no está pendiente." });
        }

        invitation.RevokedAtUtc = now;
        AddAuditEvents(
            db,
            actorUserId.Value,
            id,
            invitation.OrganizationAdminInvitationId,
            "platform.organization-admin-invitation.revoked",
            "organization.owner-invitation.revoked",
            new { normalizedEmail = invitation.NormalizedEmail },
            now);
        await db.SaveChangesAsync(cancellationToken);
        await CommitAsync(transaction, cancellationToken);
        return Results.NoContent();
    }

    private static async Task<IResult> GetInvitationAsync(
        string token,
        NaacDbContext db,
        TenantContext tenantContext,
        CancellationToken cancellationToken)
    {
        if (!TryHashToken(token, out var tokenHash))
        {
            return Results.NotFound();
        }

        var lookup = await db.OrganizationAdminInvitationTokenLookups
            .AsNoTracking()
            .SingleOrDefaultAsync(item => item.TokenHash == tokenHash, cancellationToken);
        if (lookup is null)
        {
            return Results.NotFound();
        }

        SetInvitationTenant(tenantContext, lookup.OrganizationId);
        var invitation = await db.OrganizationAdminInvitations
            .AsNoTracking()
            .SingleOrDefaultAsync(item =>
                item.OrganizationId == lookup.OrganizationId
                && item.OrganizationAdminInvitationId == lookup.OrganizationAdminInvitationId
                && item.TokenHash == tokenHash,
                cancellationToken);
        if (invitation is null)
        {
            return Results.NotFound();
        }

        var organizationIsPending = await db.Organizations
            .AsNoTracking()
            .AnyAsync(item => item.OrganizationId == lookup.OrganizationId
                && item.Status == OrganizationStatus.PendingSetup,
                cancellationToken);
        return Results.Ok(new OrganizationAdminInvitationDetailsResponse(
            invitation.Email,
            invitation.DisplayName,
            organizationIsPending && IsPending(invitation, DateTime.UtcNow)));
    }

    private static async Task<IResult> AcceptInvitationAsync(
        string token,
        OrganizationAdminInvitationAcceptRequest request,
        HttpContext context,
        NaacDbContext db,
        UserManager<NaacUser> userManager,
        SignInManager<NaacUser> signInManager,
        ILookupNormalizer normalizer,
        RbacRoleService roleService,
        TenantContext tenantContext,
        CancellationToken cancellationToken)
    {
        if (!TryHashToken(token, out var tokenHash))
        {
            return InvalidOrResolvedInvitation();
        }

        var lookup = await db.OrganizationAdminInvitationTokenLookups
            .AsNoTracking()
            .SingleOrDefaultAsync(item => item.TokenHash == tokenHash, cancellationToken);
        if (lookup is null)
        {
            return InvalidOrResolvedInvitation();
        }

        SetInvitationTenant(tenantContext, lookup.OrganizationId);
        await using var transaction = await BeginSerializableTransactionAsync(
            db, cancellationToken);

        var invitation = await db.OrganizationAdminInvitations
            .SingleOrDefaultAsync(item =>
                item.OrganizationId == lookup.OrganizationId
                && item.OrganizationAdminInvitationId == lookup.OrganizationAdminInvitationId
                && item.TokenHash == tokenHash,
                cancellationToken);
        var now = DateTime.UtcNow;
        if (invitation is null || !IsPending(invitation, now))
        {
            return InvalidOrResolvedInvitation();
        }

        var organization = await db.Organizations
            .SingleOrDefaultAsync(
                item => item.OrganizationId == invitation.OrganizationId,
                cancellationToken);
        if (organization is null || organization.Status != OrganizationStatus.PendingSetup)
        {
            return InvalidOrResolvedInvitation();
        }
        if (await HasActiveOrganizationAdministratorAsync(
                db, organization.OrganizationId, cancellationToken))
        {
            return Results.Conflict(new
            {
                error = "La organización ya tiene un administrador organizacional activo."
            });
        }

        var existingUser = await db.Users
            .SingleOrDefaultAsync(
                item => item.NormalizedEmail == invitation.NormalizedEmail,
                cancellationToken);
        var sessionUser = await userManager.GetUserAsync(context.User);
        NaacUser user;
        var createdNewUser = existingUser is null;
        if (existingUser is not null)
        {
            if (sessionUser is null
                || sessionUser.Status != NaacUserStatus.Active
                || normalizer.NormalizeEmail(sessionUser.Email) != invitation.NormalizedEmail
                || sessionUser.Id != existingUser.Id)
            {
                return Results.Forbid();
            }

            if (existingUser.Status != NaacUserStatus.Active)
            {
                return Results.Conflict(new { error = "La identidad invitada no está activa." });
            }

            user = existingUser;
        }
        else
        {
            if (context.User.Identity?.IsAuthenticated == true)
            {
                return Results.Forbid();
            }
            if (string.IsNullOrEmpty(request.Password))
            {
                return Results.BadRequest(new
                {
                    error = "La contraseña es obligatoria para una cuenta nueva."
                });
            }

            user = new NaacUser
            {
                Id = Guid.NewGuid(),
                UserName = invitation.Email,
                Email = invitation.Email,
                DisplayName = invitation.DisplayName,
                Status = NaacUserStatus.Active,
                EmailConfirmed = false,
                LockoutEnabled = true,
                CreatedAtUtc = now,
                UpdatedAtUtc = now
            };
            var createResult = await userManager.CreateAsync(user, request.Password);
            if (!createResult.Succeeded)
            {
                if (createResult.Errors.Any(error =>
                        error.Code is "DuplicateEmail" or "DuplicateUserName"))
                {
                    return Results.Conflict(new { error = "La cuenta ya existe." });
                }

                return Results.BadRequest(new
                {
                    error = string.Join("; ", createResult.Errors.Select(error => error.Description))
                });
            }

            tenantContext.SetUser(user.Id);
            tenantContext.SetValidatedOrganizationFromInvitationToken(
                organization.OrganizationId);
        }

        if (await HasPlatformAdminRoleAsync(db, user.Id, cancellationToken))
        {
            return Results.Conflict(new
            {
                error = "Una identidad administradora de plataforma no puede ser administradora organizacional invitada."
            });
        }

        var membership = await db.OrganizationMemberships
            .SingleOrDefaultAsync(
                item => item.OrganizationId == organization.OrganizationId
                    && item.UserId == user.Id,
                cancellationToken);
        if (membership is not null
            && membership.Status != OrganizationMembershipStatus.Active)
        {
            return Results.Conflict(new
            {
                error = "La membresía existente no está activa; no se puede reactivar desde esta invitación."
            });
        }
        if (membership is null)
        {
            membership = new OrganizationMembership
            {
                MembershipId = Guid.NewGuid(),
                OrganizationId = organization.OrganizationId,
                UserId = user.Id,
                Status = OrganizationMembershipStatus.Active,
                CreatedAtUtc = now,
                UpdatedAtUtc = now
            };
            db.OrganizationMemberships.Add(membership);
        }

        organization.Status = OrganizationStatus.Active;
        organization.UpdatedAtUtc = now;
        await db.SaveChangesAsync(cancellationToken);

        try
        {
            await roleService.BootstrapOrganizationAdminWithinTransactionAsync(
                organization.OrganizationId,
                user.Id,
                invitation.CreatedByUserId,
                cancellationToken);
        }
        catch (RbacDomainException exception)
        {
            return ToRbacFailureResult(exception);
        }

        invitation.AcceptedAtUtc = now;
        invitation.AcceptedByUserId = user.Id;
        AddAuditEvents(
            db,
            user.Id,
            organization.OrganizationId,
            invitation.OrganizationAdminInvitationId,
            "platform.organization-admin-invitation.accepted",
            "organization.owner-invitation.accepted",
            new { normalizedEmail = invitation.NormalizedEmail },
            now);
        await db.SaveChangesAsync(cancellationToken);
        await CommitAsync(transaction, cancellationToken);

        if (createdNewUser)
        {
            await signInManager.SignInAsync(user, isPersistent: false);
        }

        return Results.NoContent();
    }

    private static IResult ToRbacFailureResult(RbacDomainException exception) =>
        exception.Failure switch
        {
            RbacDomainFailure.InvalidInput =>
                Results.BadRequest(new { error = exception.Message }),
            RbacDomainFailure.NotFound => Results.NotFound(),
            RbacDomainFailure.Conflict =>
                Results.Conflict(new { error = exception.Message }),
            _ => throw new InvalidOperationException("Fallo RBAC no reconocido.")
        };

    private static IResult InvalidOrResolvedInvitation() =>
        Results.Conflict(new { error = "La invitación no es válida o ya fue resuelta." });

    private static bool IsPending(OrganizationAdminInvitation invitation, DateTime now) =>
        invitation.AcceptedAtUtc is null
        && invitation.RevokedAtUtc is null
        && invitation.ExpiresAtUtc > now;

    private static void SetInvitationTenant(TenantContext tenantContext, Guid organizationId)
    {
        if (tenantContext.UserId is null)
        {
            tenantContext.SetValidatedOrganizationFromInvitationToken(organizationId);
        }
        else
        {
            tenantContext.SetValidatedOrganization(organizationId);
        }
    }

    private static bool TryNormalizeInvitation(
        OrganizationAdminInvitationRequest request,
        ILookupNormalizer normalizer,
        out NormalizedInvitation? normalized,
        out string? error)
    {
        var email = request.Email?.Trim();
        var displayName = request.DisplayName?.Trim();
        var normalizedEmail = email is null ? null : normalizer.NormalizeEmail(email);
        if (string.IsNullOrWhiteSpace(email)
            || email.Length > 256
            || !new EmailAddressAttribute().IsValid(email)
            || string.IsNullOrWhiteSpace(normalizedEmail)
            || normalizedEmail.Length > 256)
        {
            normalized = null;
            error = "Indica un correo electrónico válido de hasta 256 caracteres.";
            return false;
        }
        if (string.IsNullOrWhiteSpace(displayName) || displayName.Length > 120)
        {
            normalized = null;
            error = "Indica un nombre visible de hasta 120 caracteres.";
            return false;
        }

        normalized = new NormalizedInvitation(email, normalizedEmail, displayName);
        error = null;
        return true;
    }

    private static bool TryHashToken(string token, out byte[] tokenHash)
    {
        tokenHash = [];
        try
        {
            var tokenBytes = WebEncoders.Base64UrlDecode(token);
            if (tokenBytes.Length != 32)
            {
                return false;
            }

            tokenHash = SHA256.HashData(tokenBytes);
            return true;
        }
        catch (FormatException)
        {
            return false;
        }
    }

    private static bool TryGetAngularOrigin(
        IConfiguration configuration,
        out string angularOrigin)
    {
        var configuredOrigin = configuration["Cors:AngularOrigin"];
        if (Uri.TryCreate(configuredOrigin, UriKind.Absolute, out var uri)
            && (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp)
            && string.IsNullOrEmpty(uri.UserInfo)
            && uri.AbsolutePath == "/"
            && string.IsNullOrEmpty(uri.Query)
            && string.IsNullOrEmpty(uri.Fragment))
        {
            angularOrigin = uri.GetLeftPart(UriPartial.Authority).TrimEnd('/');
            return true;
        }

        angularOrigin = string.Empty;
        return false;
    }

    private static Task<bool> HasOrganizationsPermissionAsync(
        ClaimsPrincipal principal,
        PermissionResolver permissionResolver,
        CancellationToken cancellationToken) =>
        permissionResolver.HasPlatformPermissionAsync(
            principal,
            OrganizationsManage,
            cancellationToken);

    private static Guid? GetActorUserId(ClaimsPrincipal principal) =>
        Guid.TryParse(principal.FindFirst(ClaimTypes.NameIdentifier)?.Value, out var userId)
            ? userId
            : null;

    private static Task<bool> HasPlatformAdminRoleAsync(
        NaacDbContext db,
        Guid userId,
        CancellationToken cancellationToken) =>
        db.UserPlatformRoleTemplateAssignments
            .AsNoTracking()
            .AnyAsync(assignment =>
                assignment.UserId == userId
                && assignment.RoleTemplate.Code == PlatformAdminTemplateCode,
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

    private static void AddAuditEvents(
        NaacDbContext db,
        Guid actorUserId,
        Guid organizationId,
        Guid invitationId,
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
            SubjectType = InvitationSubjectType,
            SubjectId = invitationId,
            OccurredAtUtc = occurredAtUtc,
            DetailsJson = detailsJson
        });
        db.OrganizationAuditEvents.Add(new OrganizationAuditEvent
        {
            AuditEventId = Guid.NewGuid(),
            OrganizationId = organizationId,
            ActorUserId = actorUserId,
            ActionCode = organizationAction,
            SubjectType = InvitationSubjectType,
            SubjectId = invitationId,
            OccurredAtUtc = occurredAtUtc,
            DetailsJson = detailsJson
        });
    }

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

    private static string InvitationStatus(
        DateTime? acceptedAtUtc,
        DateTime? revokedAtUtc,
        DateTime expiresAtUtc,
        DateTime now) =>
        acceptedAtUtc is not null
            ? "Accepted"
            : revokedAtUtc is not null
                ? "Revoked"
                : expiresAtUtc <= now
                    ? "Expired"
                    : "Pending";

    private sealed record NormalizedInvitation(
        string Email,
        string NormalizedEmail,
        string DisplayName);
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record OrganizationAdminInvitationRequest(string? Email, string? DisplayName);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record OrganizationAdminInvitationAcceptRequest(string? Password);

public sealed record OrganizationAdminInvitationListResponse(
    Guid InvitationId,
    string Email,
    string DisplayName,
    DateTime CreatedAtUtc,
    DateTime ExpiresAtUtc,
    DateTime? AcceptedAtUtc,
    DateTime? RevokedAtUtc,
    string Status = "");

public sealed record OrganizationAdminInvitationCreatedResponse(
    Guid InvitationId,
    string Email,
    string DisplayName,
    DateTime CreatedAtUtc,
    DateTime ExpiresAtUtc,
    string Status,
    string AcceptanceUrl);

public sealed record OrganizationAdminInvitationDetailsResponse(
    string Email,
    string DisplayName,
    bool IsValid);
